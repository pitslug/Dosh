import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import { budgetViewKey } from '../../budgets/paths';

// The whole app against the invented server, fresh for each test (SPEC 4.14, web client: the budget page).
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); });

function open(layout: 'list' | 'runway' | 'board') {
  localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify({ scale: 'month', mode: 'now', layout }));
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget?month=2026-12`]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}
const headline = () => screen.findByRole('region', { name: 'Headline figures' });
// Undo, Redo and the layouts sit in the header's second row (SPEC 4.30).
const bar = () => screen.findByRole('region', { name: 'Month and view' });
const undoButton = () => screen.getByRole('button', { name: 'Undo' });
const enabled = (b: HTMLElement) => b.getAttribute('aria-disabled') !== 'true';
const toastText = () => document.getElementById('toast')?.textContent ?? '';
const unallocated = () => document.querySelector('.unalloc b')?.textContent ?? '';
const groceriesCell = () => screen.getAllByRole('button', { name: /^Allocated for Groceries, / })[0] as HTMLElement;

describe('undo and redo on the budget page', () => {
  for (const layout of ['list', 'runway', 'board'] as const) {
    it(`sit in the header's second row before the layout switch, as icons keeping their names, in the ${layout} layout`, async () => {
      open(layout);
      const head = await bar();
      const undo = within(head).getByRole('button', { name: 'Undo' });
      const redo = within(head).getByRole('button', { name: 'Redo' });
      const layoutSwitch = within(head).getByRole('group', { name: 'Layout' });
      expect(undo.closest('.undo-pair')).toBe(redo.closest('.undo-pair'));
      expect(undo.compareDocumentPosition(layoutSwitch) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
      expect(undo.title).toBe('Nothing to undo');
      expect(undo.textContent).toBe('');
    });
  }

  it('push a typed allocation as "set to" in the month, and undo it back to the figures before', async () => {
    open('list');
    await headline();
    const before = { cell: (await waitFor(groceriesCell)).textContent, unallocated: unallocated() };
    fireEvent.click(groceriesCell());
    const box = await screen.findByRole('textbox', { name: /^Allocated for Groceries/ });
    await waitFor(() => expect(undoButton().title).toBe('Finish the amount first'));
    expect(enabled(undoButton())).toBe(false);
    fireEvent.change(box, { target: { value: '450' } });
    fireEvent.keyDown(box, { key: 'Enter' });
    await waitFor(() => expect(undoButton().title).toBe('Undo Groceries set to $450.00 in December (Ctrl+Z)'));
    await waitFor(() => expect(groceriesCell().textContent).toBe('$450.00'));

    fireEvent.keyDown(document.body, { key: 'z', ctrlKey: true });
    await waitFor(() => expect(toastText()).toBe('Undone: Groceries set to $450.00 in December'));
    await waitFor(() => expect(groceriesCell().textContent).toBe(before.cell));
    expect(unallocated()).toBe(before.unallocated);
    expect(screen.getByRole('button', { name: 'Redo' }).title).toBe('Redo Groceries set to $450.00 in December (Ctrl+Y)');
  });

  it('push Fund it as one step naming the count of categories, and undo it', async () => {
    open('board');
    const head = await headline();
    const before = unallocated();
    fireEvent.click(within(head).getByRole('button', { name: 'Fund it' }));
    // Unallocated covers only part of it, so the box asks; Enter takes From Unallocated.
    fireEvent.keyDown(within(await screen.findByRole('dialog', { name: /^Fund / })).getByRole('listbox'), { key: 'Enter' });
    await waitFor(() => expect(undoButton().title).toMatch(/^Undo funded \d+ categor(y|ies) in December \(Ctrl\+Z\)$/));
    await waitFor(() => expect(unallocated()).not.toBe(before));
    // Fund it's own toast is the last thing it does, after every refresh it waits for has landed (accounts and the
    // category panel's reads too, not only the month). Undo before it, and that late toast replaces the "Undone" one.
    await waitFor(() => expect(toastText()).toMatch(/^Allocated \$[\d,.]+ across \d+ categor(y|ies)/));
    fireEvent.click(undoButton());
    await waitFor(() => expect(toastText()).toMatch(/^Undone: funded \d+ categor(y|ies) in December$/));
    await waitFor(() => expect(unallocated()).toBe(before));
  });
});
