import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import { budgetViewKey } from '../../budgets/paths';

// The budget page's row menu (owner, 2 December 2026; mockups/budget.html): the register's row menu in look and keys, on
// a List or Runway row or a Board tile. The whole app runs against the invented server, fresh for each test.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { reportBudgetGone } = await import('../../api/budgetGone');
const { App } = await import('../../App');

function open(layout: 'list' | 'runway' | 'board' = 'list') {
  localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify({ scale: 'month', mode: 'now', layout }));
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget?month=2026-12`]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
}
const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);
const categories = () => screen.findByRole('region', { name: /^(Categories|Runway)$/ });
/** The List or Runway row of a category, found by its name cell. */
async function rowOf(name: string): Promise<HTMLElement> {
  const region = await categories();
  const cell = await within(region).findByText(name, { selector: 'td.name, td.name *' });
  return must(cell.closest('tr'));
}
const menu = () => screen.getByRole('menu');
const items = () => within(menu()).getAllByRole('menuitem');
const item = (label: string) => within(menu()).getByRole('menuitem', { name: new RegExp(`^${label}`) });
const toast = () => document.getElementById('toast')?.textContent;

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true, onBudgetNotFound: reportBudgetGone }); });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('the budget row menu', () => {
  it('opens on a right-click on a row, at the pointer, selecting the row, with Set Needs, Move money, Rename, Hide, then Edit categories', async () => {
    open();
    const row = await rowOf('Groceries');
    const ev = fireEvent.contextMenu(row, { clientX: 300, clientY: 200 });
    expect(ev).toBe(false); // the browser's own menu does not open
    expect(menu().getAttribute('aria-label')).toBe('Actions for Groceries');
    expect(items().map((b) => b.querySelector('span')?.textContent)).toEqual(['Set Needs', 'Move money', 'Rename', 'Hide', 'Edit categories']);
    expect(items().map((b) => b.getAttribute('aria-keyshortcuts'))).toEqual(['N', 'M', 'R', 'H', 'E']);
    expect(within(menu()).getAllByRole('separator')).toHaveLength(1);
    expect(within(menu()).queryByRole('menuitem', { name: /Delete/ })).toBeNull();
    expect(document.activeElement).toBe(item('Set Needs'));
    expect((await rowOf('Groceries')).getAttribute('aria-selected')).toBe('true');
  });

  it('opens from the keyboard with the Menu key or Shift+F10 on a row, and Escape closes it with the focus back on the row', async () => {
    open();
    for (const key of [{ key: 'ContextMenu' }, { key: 'F10', shiftKey: true }]) {
      const row = await rowOf('Fuel');
      row.focus();
      fireEvent.keyDown(row, key);
      expect(menu().getAttribute('aria-label')).toBe('Actions for Fuel');
      fireEvent.keyDown(document.activeElement as Element, { key: 'Escape' });
      expect(screen.queryByRole('menu')).toBeNull();
      expect(document.activeElement).toBe(await rowOf('Fuel'));
    }
  });

  it('moves round with the arrows, Home and End', async () => {
    open();
    fireEvent.contextMenu(await rowOf('Fuel'), { clientX: 10, clientY: 10 });
    fireEvent.keyDown(document.activeElement as Element, { key: 'ArrowDown' });
    expect(document.activeElement).toBe(item('Move money'));
    fireEvent.keyDown(document.activeElement as Element, { key: 'End' });
    expect(document.activeElement).toBe(item('Edit categories'));
    fireEvent.keyDown(document.activeElement as Element, { key: 'ArrowDown' });
    expect(document.activeElement).toBe(item('Set Needs'));
  });

  it('opens on a Runway row and on a Board tile too', async () => {
    open('runway');
    fireEvent.contextMenu(await rowOf('Fuel'), { clientX: 10, clientY: 10 });
    expect(menu().getAttribute('aria-label')).toBe('Actions for Fuel');
    cleanup();
    open('board');
    const tile = must((await within(await categories()).findByText('Fuel')).closest('.tile'));
    fireEvent.contextMenu(tile, { clientX: 10, clientY: 10 });
    expect(menu().getAttribute('aria-label')).toBe('Actions for Fuel');
    fireEvent.keyDown(document.activeElement as Element, { key: 'Escape' });
    (tile as HTMLElement).focus();
    fireEvent.keyDown(tile, { key: 'ContextMenu' });
    expect(menu().getAttribute('aria-label')).toBe('Actions for Fuel');
  });

  it('Set Needs (N) opens the need window for the row', async () => {
    open();
    fireEvent.contextMenu(await rowOf('Fuel'), { clientX: 10, clientY: 10 });
    fireEvent.keyDown(document.activeElement as Element, { key: 'n' });
    expect(await screen.findByRole('dialog', { name: 'What Fuel needs' })).toBeTruthy();
    expect(screen.queryByRole('menu')).toBeNull();
  });

  it('Move money (M) opens the move box, and is Cover overspending on an overspent category', async () => {
    open();
    fireEvent.contextMenu(await rowOf('Fuel'), { clientX: 10, clientY: 10 });
    fireEvent.keyDown(document.activeElement as Element, { key: 'M' });
    const box = await screen.findByRole('dialog', { name: 'Move' });
    expect(within(box).getByText(/^Fuel,/)).toBeTruthy();
    fireEvent.keyDown(box, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Move' })).toBeNull());
    fireEvent.contextMenu(await rowOf('Eating out'), { clientX: 10, clientY: 10 });
    expect(item('Cover overspending')).toBeTruthy();
    fireEvent.click(item('Cover overspending'));
    expect(await screen.findByRole('dialog', { name: 'Cover' })).toBeTruthy();
  });

  it('says why Set Needs and Move money cannot act on a category holding line items, and Set Needs on a card’s payment category', async () => {
    open();
    fireEvent.contextMenu(await rowOf('Utilities'), { clientX: 10, clientY: 10 });
    expect(item('Set Needs').getAttribute('aria-disabled')).toBe('true');
    expect(item('Set Needs').getAttribute('title')).toBe('Utilities holds line items. Set Needed amounts on its line items instead.');
    expect(item('Move money').getAttribute('aria-disabled')).toBe('true');
    expect(item('Move money').getAttribute('title')).toBe('Utilities holds line items. Move money from one of its line items.');
    expect(item('Rename').getAttribute('aria-disabled')).toBeNull();
    // The first choice that can act has the focus.
    expect(document.activeElement).toBe(item('Rename'));
    fireEvent.click(item('Set Needs'));
    expect(screen.queryByRole('dialog')).toBeNull();
    await waitFor(() => expect(toast()).toBe('Utilities holds line items. Set Needed amounts on its line items instead.'));
    fireEvent.keyDown(document.activeElement as Element, { key: 'Escape' });
    fireEvent.contextMenu(await rowOf('Credit card payment'), { clientX: 10, clientY: 10 });
    expect(item('Set Needs').getAttribute('title')).toBe("Credit card payment is a card's payment category; it fills itself as you spend on the card, so it takes no Needed amount.");
    expect(item('Move money').getAttribute('aria-disabled')).toBeNull();
  });

  it('Hide (H) hides the category at once and says where to show it again', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    open();
    fireEvent.contextMenu(await rowOf('Fuel'), { clientX: 10, clientY: 10 });
    fireEvent.keyDown(document.activeElement as Element, { key: 'h' });
    await waitFor(() => expect(update).toHaveBeenCalledWith('fuel', { isHidden: true }));
    await waitFor(() => expect(toast()).toBe('Fuel hidden. Show it again in Categories.'));
    await waitFor(async () => expect(within(await categories()).queryByText('Fuel', { selector: 'td.name, td.name *' })).toBeNull());
  });

  it('Edit categories (E) opens the Categories window at the row, marked, and Done puts the focus back on the row', async () => {
    open();
    const row = await rowOf('Eating out');
    fireEvent.contextMenu(row, { clientX: 10, clientY: 10 });
    fireEvent.keyDown(document.activeElement as Element, { key: 'E' });
    const win = await screen.findByRole('dialog', { name: 'Categories' });
    const found = await waitFor(() => must(within(win).getByText('Eating out', { selector: '.mname' }).closest('li')));
    expect(found.classList.contains('found')).toBe(true);
    await waitFor(() => expect(document.activeElement).toBe(found));
    fireEvent.click(within(win).getByRole('button', { name: 'Done' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(document.activeElement).toBe(await rowOf('Eating out'));
  });

  it('a held key does nothing: a repeated letter, Enter or Space chooses nothing', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    open();
    fireEvent.contextMenu(await rowOf('Fuel'), { clientX: 10, clientY: 10 });
    for (const key of ['h', 'Enter', ' ', 'e']) fireEvent.keyDown(document.activeElement as Element, { key, repeat: true });
    expect(screen.getByRole('menu')).toBeTruthy();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(update).not.toHaveBeenCalled();
  });
});

describe('Rename from the row menu', () => {
  const box = () => screen.getByRole('textbox', { name: /^Name of / });
  async function startRename(name: string) {
    fireEvent.contextMenu(await rowOf(name), { clientX: 10, clientY: 10 });
    fireEvent.keyDown(document.activeElement as Element, { key: 'r' });
    return box();
  }

  it('puts a box in place of the name, with the name selected; Enter saves', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    open();
    const b = await startRename('Groceries') as HTMLInputElement;
    expect(b.getAttribute('aria-label')).toBe('Name of Groceries. Enter saves, Escape puts it back.');
    expect(b.closest('td')?.classList.contains('name')).toBe(true);
    expect(document.activeElement).toBe(b);
    expect([b.selectionStart, b.selectionEnd]).toEqual([0, 'Groceries'.length]);
    fireEvent.change(b, { target: { value: 'Food shop' } });
    fireEvent.keyDown(b, { key: 'Enter' });
    await waitFor(() => expect(update).toHaveBeenCalledWith('groceries', { name: 'Food shop' }));
    expect(await rowOf('Food shop')).toBeTruthy();
    expect(screen.queryByRole('textbox', { name: /^Name of / })).toBeNull();
    expect(document.activeElement).toBe(await rowOf('Food shop'));
  });

  it('saves on leaving the box, and Escape puts the name back, saving nothing', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    open();
    let b = await startRename('Fuel');
    fireEvent.change(b, { target: { value: 'Petrol' } });
    fireEvent.keyDown(b, { key: 'Escape' });
    expect(screen.queryByRole('textbox', { name: /^Name of / })).toBeNull();
    expect(update).not.toHaveBeenCalled();
    expect(document.activeElement).toBe(await rowOf('Fuel'));
    b = await startRename('Fuel');
    fireEvent.change(b, { target: { value: 'Petrol' } });
    fireEvent.blur(b);
    await waitFor(() => expect(update).toHaveBeenCalledWith('fuel', { name: 'Petrol' }));
    expect(await rowOf('Petrol')).toBeTruthy();
  });

  it('shows a refusal under the box in the server’s words; the box stays, marked, with what was typed', async () => {
    open();
    const b = await startRename('Groceries');
    fireEvent.change(b, { target: { value: 'Fuel' } });
    fireEvent.keyDown(b, { key: 'Enter' });
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toBe('There is already a category called Fuel (in Living). Names are used once.');
    expect(alert.classList.contains('renameerr')).toBe(true);
    expect(box().getAttribute('aria-invalid')).toBe('true');
    expect((box() as HTMLInputElement).value).toBe('Fuel');
    // The row keeps as many cells as the header has columns: nothing is added beside the box.
    const row = must(box().closest('tr'));
    const header = must(row.closest('table')?.querySelector('thead tr')) as HTMLTableRowElement;
    expect((row as HTMLTableRowElement).cells.length).toBe(header.cells.length);
    // Typing again takes the refusal away.
    fireEvent.change(box(), { target: { value: 'Food' } });
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('a held Enter saves once', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    open();
    const b = await startRename('Fuel');
    fireEvent.change(b, { target: { value: 'Petrol' } });
    fireEvent.keyDown(b, { key: 'Enter', repeat: true });
    // A repeat on its own sends nothing.
    expect(update).not.toHaveBeenCalled();
    fireEvent.keyDown(b, { key: 'Enter' });
    fireEvent.keyDown(b, { key: 'Enter', repeat: true });
    expect(await rowOf('Petrol')).toBeTruthy();
    expect(update).toHaveBeenCalledTimes(1);
  });

  for (const layout of ['list', 'runway', 'board'] as const) {
    it(`in the ${layout === 'list' ? 'List' : layout === 'runway' ? 'Runway' : 'Board'}, the focus goes back to the row after a save and after Escape`, async () => {
      open(layout);
      const target = async (name: string) => {
        const region = await categories();
        const el = layout === 'board'
          ? must((await within(region).findByText(name)).closest('.tile'))
          : await rowOf(name);
        return el as HTMLElement;
      };
      const begin = async (name: string) => {
        fireEvent.contextMenu(await target(name), { clientX: 10, clientY: 10 });
        fireEvent.keyDown(document.activeElement as Element, { key: 'r' });
        return box();
      };
      let b = await begin('Fuel');
      fireEvent.change(b, { target: { value: 'Petrol' } });
      fireEvent.keyDown(b, { key: 'Enter' });
      await waitFor(async () => expect(document.activeElement).toBe(await target('Petrol')));
      b = await begin('Petrol');
      fireEvent.keyDown(b, { key: 'Escape' });
      await waitFor(async () => expect(document.activeElement).toBe(await target('Petrol')));
      expect(document.activeElement?.tagName).toBe(layout === 'board' ? 'BUTTON' : 'TR');
    });
  }

  it('a rename opened on another row before the first is saved keeps the focus when the first lands', async () => {
    const h = home();
    const original = h.updateCategory.bind(h);
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    vi.spyOn(h, 'updateCategory').mockImplementation(async (id, body) => { await held; return original(id, body); });
    open();
    const first = await startRename('Fuel');
    fireEvent.change(first, { target: { value: 'Petrol' } });
    fireEvent.keyDown(first, { key: 'Enter' });
    const second = await startRename('Groceries');
    expect(document.activeElement).toBe(second);
    release();
    expect(await rowOf('Petrol')).toBeTruthy();
    await new Promise((r) => setTimeout(r, 100));
    expect(document.activeElement).toBe(box());
    expect(box().getAttribute('aria-label')).toBe('Name of Groceries. Enter saves, Escape puts it back.');
  });

  it('on a Board tile, the tile holds the box in place of its name', async () => {
    open('board');
    const tile = must((await within(await categories()).findByText('Fuel')).closest('.tile'));
    fireEvent.contextMenu(tile, { clientX: 10, clientY: 10 });
    fireEvent.keyDown(document.activeElement as Element, { key: 'r' });
    const b = box();
    expect(b.closest('.tile')?.tagName).toBe('DIV');
    fireEvent.change(b, { target: { value: 'Petrol' } });
    fireEvent.keyDown(b, { key: 'Enter' });
    expect(await within(await categories()).findByText('Petrol')).toBeTruthy();
  });
});

function must<T>(v: T | null | undefined): T {
  if (v === null || v === undefined) throw new Error('missing');
  return v;
}
