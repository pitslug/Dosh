import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import { registerViewKey } from '../../budgets/paths';

/**
 * Under `table-layout: fixed` (above phone width) the header decides the columns, and a row whose cells and colspans
 * add up to more than the header's adds a column that takes width from the others. jsdom applies no stylesheet, so
 * the view settings' hiding rules are applied here as the CSS states them: with notes hidden the fifth cell of every
 * row and of the header is not drawn (`.reg table.no-note td:nth-child(6)`); with the running total hidden its column
 * stays, with no width, so it still counts.
 */
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

function open(view: { showNote: boolean; showRun: boolean }) {
  localStorage.setItem(registerViewKey(FIXTURE_BUDGET_ID, 'everyday'), JSON.stringify(view));
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); });

const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } });

/** Columns a row takes as drawn: its cells' colspans, leaving out the sixth cell when notes are hidden. */
const columnsOf = (row: HTMLTableRowElement, showNote: boolean) =>
  [...row.cells].reduce((n, cell, i) => n + (!showNote && i === 5 ? 0 : cell.colSpan), 0);

function expectEveryRowFits(showNote: boolean) {
  const header = document.querySelector('.reg thead tr') as HTMLTableRowElement;
  const width = columnsOf(header, showNote);
  // The link icon's column (SPEC 4.19): right after the tick box's, unlabelled, with no handle.
  expect(header.cells[1]?.className).toBe('mk');
  expect(header.cells[1]?.textContent).toBe('');
  const rows = [...document.querySelectorAll<HTMLTableRowElement>('.reg tbody tr')];
  expect(rows.length).toBeGreaterThan(0);
  for (const row of rows) {
    expect(columnsOf(row, showNote), `${row.className}: ${row.textContent}`).toBe(width);
    // Every row has a cell of its own under the icon's column, or its first cell spans it (a row with a Note cell keeps it the sixth).
    expect((row.cells[0]?.colSpan ?? 0) >= 2 || row.cells[1]?.className === 'mk', `${row.className}: ${row.textContent}`).toBe(true);
  }
}

describe('a money cell in the register', () => {
  it('carries its whole figure as a title, since a narrow column cuts it short with an ellipsis', async () => {
    open({ showNote: true, showRun: true });
    await screen.findByRole('button', { name: /^Edit Starting balance/ });
    const cells = [...document.querySelectorAll<HTMLTableCellElement>('.reg tbody td.num')].filter((td) => td.textContent);
    expect(cells.length).toBeGreaterThan(3);
    for (const td of cells) expect(td.title, td.textContent ?? '').toBe(td.textContent);
  });
});

describe('every register row has as many columns as the header', () => {
  for (const view of [{ showNote: false, showRun: true }, { showNote: true, showRun: false }, { showNote: false, showRun: false }, { showNote: true, showRun: true }]) {
    const name = `notes ${view.showNote ? 'shown' : 'hidden'}, running total ${view.showRun ? 'shown' : 'hidden'}`;

    it(`${name}: idle rows, a split's lines and the unlock prompt`, async () => {
      open(view);
      fireEvent.click(await screen.findByRole('button', { name: /^Edit Starting balance/ }));
      await screen.findByRole('button', { name: 'Unlock and edit' });
      expectEveryRowFits(view.showNote);
      // A split's lines carry their category in full in the Category column (owner, 2 December 2026); the Payee cell is empty.
      await waitFor(() => expect(document.querySelector('td[title="Living: Household"]')).toBeTruthy());
      const lines = [...document.querySelectorAll<HTMLTableRowElement>('.reg tbody tr.split')];
      expect(lines.map((l) => l.cells[4]?.textContent)).toEqual(['Living: Groceries', 'Living: Household']);
      for (const l of lines) {
        expect(l.cells[3]?.textContent).toBe('');
        expect(l.cells[4]?.title).toBe(l.cells[4]?.textContent);
      }
    });

    it(`${name}: a stored split being edited, its boxes under the row's own columns`, async () => {
      open(view);
      const parent = (await screen.findByRole('checkbox', { name: /^Select Harvest Lane Grocer, −\$257\.40/ })).closest('tr') as HTMLElement;
      act(() => { fireEvent.click(parent); fireEvent.click(parent); });
      await waitFor(() => expect(screen.getAllByRole('combobox', { name: /^Category, line \d+$/ })).toHaveLength(2));
      expectEveryRowFits(view.showNote);
      const column = (name: string) => (screen.getByRole(name.startsWith('Category') ? 'combobox' : 'textbox', { name }).closest('td') as HTMLTableCellElement).cellIndex;
      expect(['Category, line 1', 'Note, line 1', 'Amount out, line 1', 'Amount in, line 2'].map(column)).toEqual([4, 5, 6, 7]);
      expect((screen.getByRole('combobox', { name: /^Category, Harvest Lane Grocer/ }).closest('td') as HTMLTableCellElement).cellIndex).toBe(4);
      expect((screen.getByRole('button', { name: 'Add line' }).closest('td') as HTMLTableCellElement).cellIndex).toBe(4);
    });

    it(`${name}: the add row, a new split's lines and its closing row`, async () => {
      open(view);
      fireEvent.click(await screen.findByRole('button', { name: 'Add transaction' }));
      const category = await screen.findByRole('combobox', { name: /^Category, new transaction/ });
      expectEveryRowFits(view.showNote);
      type(category, 'Split');
      await waitFor(() => expect(screen.getAllByRole('combobox', { name: /^Category, line \d+$/ })).toHaveLength(2));
      expectEveryRowFits(view.showNote);
    });
  }
});

describe('every All accounts row has as many columns as the header', () => {
  function openAll() {
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={qc}>
        <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/accounts/all`]}>
          <App />
        </MemoryRouter>
      </QueryClientProvider>,
    );
  }
  const rowOf = async (name: RegExp) => (await screen.findAllByRole('checkbox', { name }))[0]?.closest('tr') as HTMLTableRowElement;

  it('idle rows, a split’s lines, the unlock prompt and a reconciled row open on its category', async () => {
    openAll();
    await rowOf(/^Select Bayside Aquatic Centre/);
    const header = document.querySelector('.reg table.allacc thead tr') as HTMLTableRowElement;
    expect(header.cells).toHaveLength(10);
    expectEveryRowFits(true);
    const start = await rowOf(/^Select Starting balance/);
    act(() => { fireEvent.click(start.cells[3] as HTMLElement); fireEvent.click(start.cells[3] as HTMLElement); });
    await screen.findByRole('button', { name: 'Unlock and edit' });
    expectEveryRowFits(true);
    const grocer = await rowOf(/^Select Harvest Lane Grocer, −\$184\.20/);
    act(() => { fireEvent.click(grocer.cells[4] as HTMLElement); fireEvent.click(grocer.cells[4] as HTMLElement); });
    fireEvent.click(await screen.findByRole('button', { name: 'Change category' }));
    await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ });
    expectEveryRowFits(true);
  });

  it('the add row with its Account box, a new split’s lines and its closing row', async () => {
    openAll();
    fireEvent.click(await screen.findByRole('button', { name: 'Add transaction' }));
    const category = await screen.findByRole('combobox', { name: /^Category, new transaction/ });
    expect((screen.getByRole('combobox', { name: /^Account, new transaction/ }).closest('td') as HTMLTableCellElement).cellIndex).toBe(3);
    expectEveryRowFits(true);
    type(category, 'Split');
    await waitFor(() => expect(screen.getAllByRole('combobox', { name: /^Category, line \d+$/ })).toHaveLength(2));
    expectEveryRowFits(true);
    expect((screen.getByRole('combobox', { name: 'Category, line 1' }).closest('td') as HTMLTableCellElement).cellIndex).toBe(5);
  });
});
