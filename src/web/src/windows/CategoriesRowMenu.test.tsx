import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../api/api';
import type { CategoryOrderRequest } from '../api/types';

// The Categories window's row menu and drag to reorder (owner, 21 December 2026; mockups/assets/windows.js): each row keeps its
// grip, its name (a press renames it), ↑, ↓ and ⋯; everything else is in the row menu. The whole app runs against the
// invented server, fresh for each test.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../api/fixtures');
const { reportBudgetGone } = await import('../api/budgetGone');
const { App } = await import('../App');

const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);
const win = () => within(screen.getByRole('dialog', { name: 'Categories' }));
const must = <T,>(x: T | null | undefined): T => { expect(x).toBeTruthy(); return x as T; };
/** The row of a category or line item, by its name. */
const rowEl = (name: string) => must([...document.querySelectorAll<HTMLElement>('.win li.mrow')].find((li) => li.querySelector('.mname')?.textContent === name));
const headEl = (name: string) => must(win().getByRole('group', { name: `Group ${name}` }).querySelector<HTMLElement>('.mrow.head'));
const gripOf = (row: HTMLElement) => must(row.querySelector<HTMLElement>(':scope > .grip'));
const more = (name: string) => win().getByRole('button', { name: `More for ${name}` });
const menu = () => screen.queryByRole('menu');
const menuWords = () => within(must(menu())).getAllByRole('menuitem').map((b) => b.firstElementChild?.textContent);
const namesIn = (groupName: string) => [...win().getByRole('group', { name: `Group ${groupName}` }).querySelectorAll(':scope > ul > li.mcat > ul > li.mrow:not(.child) > .mname')]
  .map((x) => x.textContent);
const groupNames = () => [...document.querySelectorAll('.win .mgroup > .mrow.head > .mname')].map((x) => x.textContent);

function open(url: string) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[url]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
  return qc;
}
async function categories() {
  open(`/b/${FIXTURE_BUDGET_ID}/budget`);
  fireEvent.click(await screen.findByRole('button', { name: 'Household: budget menu' }));
  fireEvent.click(screen.getByRole('button', { name: 'Categories' }));
  await win().findByRole('group', { name: 'Group Bills' });
}
/** Opens the row menu of `name` from its ⋯ and chooses `item`. */
function choose(name: string, item: string) {
  fireEvent.click(more(name));
  fireEvent.click(within(must(menu())).getByRole('menuitem', { name: item }));
}

// jsdom has no layout: every row (.mrow) is 30 px tall, one under another from y = 100, and any other box spans the rows inside it.
const ROW = 30;
function layOut() {
  vi.spyOn(Element.prototype, 'getBoundingClientRect').mockImplementation(function (this: Element) {
    const rect = (top: number, bottom: number) => ({ top, bottom, left: 0, right: 600, width: 600, height: bottom - top, x: 0, y: top, toJSON: () => ({}) }) as DOMRect;
    if (this.classList.contains('winbody')) return rect(0, 100000);
    const rows = [...document.querySelectorAll('.win .mrow')];
    const at = (el: Element) => 100 + rows.indexOf(el) * ROW;
    if (rows.includes(this)) return rect(at(this), at(this) + ROW);
    const inside = rows.filter((r) => this.contains(r));
    if (!inside.length) return rect(0, 0);
    return rect(at(inside[0] as Element), at(inside[inside.length - 1] as Element) + ROW);
  });
}
const topOf = (el: Element) => el.getBoundingClientRect().top;
// jsdom has no PointerEvent, so pointer events are sent as mouse events of the pointer types.
// A move carries the button held (`buttons: 1`) unless `buttons` says otherwise; `pointerId` is 1 unless given.
function pointer(target: EventTarget, type: string, clientY: number, { pointerId = 1, buttons = type === 'pointermove' ? 1 : 0 } = {}) {
  const e = new MouseEvent(type, { bubbles: true, cancelable: true, clientX: 60, clientY, button: 0, buttons });
  Object.defineProperty(e, 'pointerId', { value: pointerId });
  return fireEvent(target as Element, e);
}
/** Presses `row`'s grip, moves past the 4 px that start a drag, then to `y`. */
function pickUp(row: HTMLElement, y: number) {
  const from = topOf(row) + 10;
  pointer(gripOf(row), 'pointerdown', from);
  pointer(document, 'pointermove', from + 8);
  pointer(document, 'pointermove', y);
}
function dragTo(row: HTMLElement, y: number) {
  pickUp(row, y);
  pointer(document, 'pointerup', y);
}

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true, viewer: 'admin', onBudgetNotFound: reportBudgetGone }); });
afterEach(() => { cleanup(); localStorage.clear(); vi.restoreAllMocks(); });

describe('a row of the Categories window', () => {
  it('shows its grip, its name as a Rename button, ↑, ↓ and ⋯, and nothing else', async () => {
    await categories();
    const fuel = rowEl('Fuel');
    const buttons = within(must(fuel.querySelector<HTMLElement>('.acts'))).getAllByRole('button');
    expect(buttons.map((b) => b.getAttribute('aria-label'))).toEqual(['Move Fuel up', 'Move Fuel down', 'More for Fuel']);
    expect(within(fuel).getByRole('button', { name: 'Rename Fuel' }).textContent).toBe('Fuel');
    expect(more('Fuel').getAttribute('aria-haspopup')).toBe('menu');
    // The grip is for the mouse and touch only (owner, 21 December 2026): never a keyboard stop, hidden from screen readers.
    const grip = gripOf(fuel);
    // No control at all: not a button, no tab stop, nothing a screen reader reads.
    for (const g of [grip, gripOf(headEl('Living'))]) {
      expect(g.tagName).toBe('SPAN');
      expect(g.hasAttribute('tabindex')).toBe(false);
      expect(g.getAttribute('role')).toBe('presentation');
      expect(g.getAttribute('aria-hidden')).toBe('true');
    }
  });

  it('a hidden row keeps Show beside ⋯', async () => {
    await home().hideCategory('2026-12', 'holiday');
    await categories();
    const buttons = within(must(rowEl('Holiday').querySelector<HTMLElement>('.acts'))).getAllByRole('button');
    expect(buttons.map((b) => b.getAttribute('aria-label'))).toEqual(['Show Holiday', 'Move Holiday up', 'Move Holiday down', 'More for Holiday']);
  });

  it('the grip takes no key: Space and Enter on it start nothing', async () => {
    layOut();
    await categories();
    const grip = gripOf(rowEl('Fuel'));
    expect(fireEvent.keyDown(grip, { key: ' ' })).toBe(true);
    fireEvent.keyDown(grip, { key: 'ArrowUp' });
    fireEvent.keyDown(grip, { key: 'Enter' });
    expect(document.querySelector('.cw-dropline')).toBeNull();
    expect(document.body.classList.contains('cw-dragging')).toBe(false);
  });
});

describe('the row menu', () => {
  it('⋯ opens it under the button, the first choice focused; Escape closes it with the focus back on ⋯ and the window open', async () => {
    await categories();
    fireEvent.click(more('Fuel'));
    expect(screen.getByRole('menu', { name: 'Actions for Fuel' })).toBeTruthy();
    expect(menuWords()).toEqual(['Rename', 'Add a line item', 'Hide', 'Move to…', 'Merge into…', 'Delete…']);
    expect(more('Fuel').getAttribute('aria-expanded')).toBe('true');
    expect(document.activeElement?.textContent).toMatch(/^Rename/);
    fireEvent.keyDown(document.activeElement as Element, { key: 'Escape' });
    expect(menu()).toBeNull();
    expect(document.activeElement).toBe(more('Fuel'));
    expect(screen.getByRole('dialog', { name: 'Categories' })).toBeTruthy();
  });

  it('a category taking line items offers Add a line item; one holding them offers no Merge into…; a line item offers neither Add', async () => {
    await categories();
    fireEvent.click(more('Utilities'));
    expect(menuWords()).toEqual(['Rename', 'Add a line item', 'Hide', 'Move to…', 'Delete…']);
    fireEvent.keyDown(document.activeElement as Element, { key: 'Escape' });
    fireEvent.click(more('Electricity'));
    expect(menuWords()).toEqual(['Rename', 'Hide', 'Move to…', 'Merge into…', 'Delete…']);
  });

  it('a payment category offers neither Add a line item nor Merge into…', async () => {
    await categories();
    fireEvent.click(more('Credit card payment'));
    expect(menuWords()).toEqual(['Rename', 'Hide', 'Move to…', 'Delete…']);
  });

  it('Rename opens the box in place of the name', async () => {
    await categories();
    choose('Fuel', 'Rename');
    expect(document.activeElement).toBe(win().getByLabelText('New name for Fuel'));
  });

  it('Add a line item opens its box; Cancel gives the focus back to ⋯', async () => {
    await categories();
    choose('Council rates', 'Add a line item');
    const box = win().getByLabelText('New line item in Council rates');
    expect(document.activeElement).toBe(box);
    fireEvent.click(within(must(box.closest('form'))).getByRole('button', { name: 'Cancel' }));
    expect(document.activeElement).toBe(more('Council rates'));
  });

  it('Hide asks in the row as before; Cancel gives the focus back to ⋯', async () => {
    const hide = vi.spyOn(home(), 'hideCategory');
    await categories();
    choose('Fuel', 'Hide');
    const cancel = await within(rowEl('Fuel')).findByRole('button', { name: 'Cancel' });
    expect(within(rowEl('Fuel')).getByRole('button', { name: 'Return to Unallocated, then hide' })).toBeTruthy();
    fireEvent.click(cancel);
    await waitFor(() => expect(document.activeElement).toBe(more('Fuel')));
    expect(hide).not.toHaveBeenCalled();
  });

  it('Show on a hidden row shows it again', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    await home().hideCategory('2026-12', 'holiday');
    await categories();
    fireEvent.click(more('Holiday'));
    expect(menuWords()).toEqual(['Rename', 'Add a line item', 'Show', 'Move to…', 'Merge into…', 'Delete…']);
    fireEvent.click(screen.getByRole('menuitem', { name: 'Show' }));
    await waitFor(() => expect(update).toHaveBeenCalledWith('holiday', { isHidden: false }));
    // Show leaves the row once it is shown: the focus is on the row's ⋯, before and after the refresh.
    await waitFor(() => expect(within(rowEl('Holiday')).queryByRole('button', { name: 'Show Holiday' })).toBeNull());
    expect(document.activeElement).toBe(more('Holiday'));
  });

  it('the row’s own Show puts the focus on its ⋯, which stays once the row is shown', async () => {
    await home().hideCategory('2026-12', 'holiday');
    await categories();
    fireEvent.click(win().getByRole('button', { name: 'Show Holiday' }));
    await waitFor(() => expect(within(rowEl('Holiday')).queryByRole('button', { name: 'Show Holiday' })).toBeNull());
    expect(document.activeElement).toBe(more('Holiday'));
  });

  it('⋯ pressed while its menu is open closes it; a later press of ⋯ opens it again', async () => {
    await categories();
    fireEvent.click(more('Fuel'));
    expect(menu()).toBeTruthy();
    // The press closes the menu (its mousedown) and its click opens nothing.
    fireEvent.pointerDown(more('Fuel'));
    fireEvent.mouseDown(more('Fuel'));
    expect(menu()).toBeNull();
    fireEvent.click(more('Fuel'), { detail: 1 });
    expect(menu()).toBeNull();
    // A press that ends without a click (released elsewhere) is forgotten: the next click opens the menu.
    fireEvent.click(more('Fuel'));
    expect(menu()).toBeTruthy();
    fireEvent.pointerDown(more('Fuel'));
    fireEvent.mouseDown(document.body);
    expect(menu()).toBeNull();
    pointer(document, 'pointerup', 10);
    await act(() => new Promise((r) => { setTimeout(r, 0); }));
    fireEvent.click(more('Fuel'), { detail: 1 });
    expect(menu()).toBeTruthy();
  });

  it('Move to… opens the list under ⋯; Escape gives ⋯ the focus back', async () => {
    await categories();
    choose('Fuel', 'Move to…');
    const q = screen.getByRole('combobox', { name: 'Move Fuel to' });
    expect(document.activeElement).toBe(q);
    expect(more('Fuel').getAttribute('aria-expanded')).toBe('false');
    fireEvent.keyDown(q, { key: 'Escape' });
    expect(document.activeElement).toBe(more('Fuel'));
  });

  it('Merge into… opens its picker; Escape gives ⋯ the focus back', async () => {
    await categories();
    choose('Fuel', 'Merge into…');
    const q = screen.getByRole('combobox', { name: 'Merge Fuel into' });
    expect(document.activeElement).toBe(q);
    fireEvent.keyDown(q, { key: 'Escape' });
    expect(document.activeElement).toBe(more('Fuel'));
  });

  it('Delete… asks in the row; Cancel puts the row back with the focus on ⋯ and deletes nothing', async () => {
    const remove = vi.spyOn(home(), 'deleteCategory');
    await categories();
    choose('Fuel', 'Delete…');
    expect(within(rowEl('Fuel')).getByRole('alert').textContent).toBe('Delete Fuel?');
    expect(document.activeElement).toBe(within(rowEl('Fuel')).getByRole('button', { name: 'Cancel' }));
    fireEvent.click(within(rowEl('Fuel')).getByRole('button', { name: 'Cancel' }));
    expect(document.activeElement).toBe(more('Fuel'));
    expect(remove).not.toHaveBeenCalled();
  });

  it('a choice’s letter chooses it; a held letter chooses nothing', async () => {
    await categories();
    fireEvent.click(more('Fuel'));
    fireEvent.keyDown(document.activeElement as Element, { key: 'm', repeat: true });
    expect(screen.queryByRole('combobox', { name: 'Move Fuel to' })).toBeNull();
    fireEvent.keyDown(document.activeElement as Element, { key: 'm' });
    expect(screen.getByRole('combobox', { name: 'Move Fuel to' })).toBeTruthy();
    expect(menu()).toBeNull();
  });

  it('a right-click on a row opens its menu at the pointer; in the rename box the browser keeps its own', async () => {
    await categories();
    expect(fireEvent.contextMenu(must(rowEl('Fuel').querySelector('.mname')), { clientX: 200, clientY: 300 })).toBe(false);
    expect(screen.getByRole('menu', { name: 'Actions for Fuel' })).toBeTruthy();
    fireEvent.keyDown(document.activeElement as Element, { key: 'Escape' });
    fireEvent.click(win().getByRole('button', { name: 'Rename Fuel' }));
    expect(fireEvent.contextMenu(win().getByLabelText('New name for Fuel'))).toBe(true);
    expect(menu()).toBeNull();
  });

  it('the Menu key or Shift+F10 on any of a row’s controls opens its menu under ⋯', async () => {
    await categories();
    const up = win().getByRole('button', { name: 'Move Fuel up' });
    act(() => up.focus());
    expect(fireEvent.keyDown(up, { key: 'ContextMenu' })).toBe(false);
    expect(screen.getByRole('menu', { name: 'Actions for Fuel' })).toBeTruthy();
    fireEvent.keyDown(document.activeElement as Element, { key: 'Escape' });
    expect(document.activeElement).toBe(more('Fuel'));
    fireEvent.keyDown(win().getByRole('button', { name: 'Rename Fuel' }), { key: 'F10', shiftKey: true });
    expect(screen.getByRole('menu', { name: 'Actions for Fuel' })).toBeTruthy();
  });

  it('a group’s menu has Rename, and Delete… only while it holds no category and is not a payment group', async () => {
    const remove = vi.spyOn(home(), 'deleteCategoryGroup');
    await home().createCategoryGroup({ name: 'Spare shelf' });
    await categories();
    fireEvent.click(more('group Living'));
    expect(screen.getByRole('menu', { name: 'Actions for group Living' })).toBeTruthy();
    expect(menuWords()).toEqual(['Rename']);
    fireEvent.keyDown(document.activeElement as Element, { key: 'Escape' });
    fireEvent.click(more('group Loans and cards'));
    expect(menuWords()).toEqual(['Rename']);
    fireEvent.keyDown(document.activeElement as Element, { key: 'Escape' });

    choose('group Spare shelf', 'Delete…');
    expect(within(headEl('Spare shelf')).getByRole('alert').textContent).toBe('Delete Spare shelf?');
    fireEvent.click(within(headEl('Spare shelf')).getByRole('button', { name: 'Cancel' }));
    expect(document.activeElement).toBe(more('group Spare shelf'));
    expect(remove).not.toHaveBeenCalled();

    choose('group Spare shelf', 'Rename');
    expect(document.activeElement).toBe(win().getByLabelText('New name for Spare shelf'));
  });
});

describe('drag to reorder', () => {
  const LIVING = ['groceries', 'fuel', 'eating', 'household', 'cleaner'];

  it('a drop within its own group is one order write with from, and the row lands where it was dropped', async () => {
    layOut();
    const order = vi.spyOn(home(), 'orderCategories');
    const update = vi.spyOn(home(), 'updateCategory');
    await categories();
    pickUp(rowEl('Fuel'), topOf(rowEl('Groceries')) + 2);
    // Nothing on the page moves: the row is dimmed where it is and a line shows where it lands.
    expect(rowEl('Fuel').classList.contains('dragsrc')).toBe(true);
    expect(document.body.classList.contains('cw-dragging')).toBe(true);
    const line = must(document.querySelector<HTMLElement>('.cw-dropline'));
    expect(line.hidden).toBe(false);
    expect(line.textContent).toBe('');
    expect(namesIn('Living')).toEqual(['Groceries', 'Fuel', 'Eating out', 'Household', 'Cleaner']);
    pointer(document, 'pointerup', topOf(rowEl('Groceries')) + 2);

    await waitFor(() => expect(order).toHaveBeenCalledTimes(1));
    expect(order.mock.calls[0]?.[0]).toEqual({ groupId: 'living', parentId: null, ids: ['fuel', 'groceries', 'eating', 'household', 'cleaner'], from: LIVING } satisfies CategoryOrderRequest);
    await waitFor(() => expect(namesIn('Living')).toEqual(['Fuel', 'Groceries', 'Eating out', 'Household', 'Cleaner']));
    expect(update).not.toHaveBeenCalled();
    expect(document.querySelector('.cw-dropline')).toBeNull();
    expect(document.body.classList.contains('cw-dragging')).toBe(false);
    expect(await screen.findByText('Fuel moved')).toBeTruthy();
  });

  it('a drop on its own place sends nothing', async () => {
    layOut();
    const order = vi.spyOn(home(), 'orderCategories');
    await categories();
    dragTo(rowEl('Fuel'), topOf(rowEl('Fuel')) + 2);
    expect(order).not.toHaveBeenCalled();
  });

  it('a press on the grip that does not move sends nothing and starts nothing', async () => {
    layOut();
    const order = vi.spyOn(home(), 'orderCategories');
    await categories();
    const y = topOf(rowEl('Fuel')) + 10;
    pointer(gripOf(rowEl('Fuel')), 'pointerdown', y);
    pointer(document, 'pointermove', y + 2);
    pointer(document, 'pointerup', y + 2);
    expect(document.querySelector('.cw-dropline')).toBeNull();
    expect(order).not.toHaveBeenCalled();
  });

  it('a drop in another group is the move, landing last there, and the line says so', async () => {
    layOut();
    const order = vi.spyOn(home(), 'orderCategories');
    const update = vi.spyOn(home(), 'updateCategory');
    await categories();
    // Over the top of Later's rows: another list offers only its end.
    pickUp(rowEl('Fuel'), topOf(rowEl('Holiday')) + 2);
    expect(must(document.querySelector('.cw-dropline')).textContent).toBe('Last in Later');
    pointer(document, 'pointerup', topOf(rowEl('Holiday')) + 2);

    await waitFor(() => expect(update).toHaveBeenCalledWith('fuel', { groupId: 'later', parentId: null }));
    await waitFor(() => expect(namesIn('Later')).toEqual(['Holiday', 'Rainy day', 'Christmas and gifts', 'Monthly buffer', 'Fuel']));
    expect(namesIn('Living')).toEqual(['Groceries', 'Eating out', 'Household', 'Cleaner']);
    expect(order).not.toHaveBeenCalled();
    expect(await screen.findByText('Fuel moved to Later')).toBeTruthy();
  });

  // Payment groups keep only payment categories (owner, 21 December 2026), judged from each group's systemKind.
  it('an ordinary category is never dropped into a payment group: over it, the line offers no place there', async () => {
    layOut();
    const update = vi.spyOn(home(), 'updateCategory');
    await categories();
    pickUp(rowEl('Fuel'), topOf(rowEl('Credit card payment')) + 2);
    expect(document.querySelector('.cw-dropline')?.textContent ?? '').not.toBe('Last in Loans and cards');
    pointer(document, 'pointerup', topOf(rowEl('Credit card payment')) + 2);
    await waitFor(() => expect(document.body.classList.contains('cw-dragging')).toBe(false));
    expect(update).not.toHaveBeenCalledWith('fuel', expect.objectContaining({ groupId: 'debt' }));
    expect(namesIn('Loans and cards')).toEqual(['Home loan repayment', 'Credit card payment']);
  });

  it('a payment category is never dropped into another group: it stays among its own', async () => {
    layOut();
    const update = vi.spyOn(home(), 'updateCategory');
    await categories();
    pickUp(rowEl('Credit card payment'), topOf(rowEl('Holiday')) + 2);
    expect(document.querySelector('.cw-dropline')?.textContent ?? '').not.toBe('Last in Later');
    pointer(document, 'pointerup', topOf(rowEl('Holiday')) + 2);
    await waitFor(() => expect(document.body.classList.contains('cw-dragging')).toBe(false));
    expect(update).not.toHaveBeenCalled();
    expect(namesIn('Loans and cards')).toContain('Credit card payment');
  });

  it('a group moves among the groups in one write', async () => {
    layOut();
    const order = vi.spyOn(home(), 'orderCategoryGroups');
    await categories();
    dragTo(headEl('Later'), topOf(headEl('Bills')) + 2);
    await waitFor(() => expect(order).toHaveBeenCalledTimes(1));
    expect(order.mock.calls[0]).toEqual([['later', 'bills', 'living', 'debt'], ['bills', 'living', 'debt', 'later']]);
    await waitFor(() => expect(groupNames()).toEqual(['Later', 'Bills', 'Living', 'Loans and cards']));
  });

  it('a line item moves among its own line items, and into another category’s that has some', async () => {
    const pets = await home().createCategory({ groupId: 'later', name: 'Pets' });
    await home().createCategory({ groupId: 'later', parentId: pets.id, name: 'Pet food' });
    layOut();
    const order = vi.spyOn(home(), 'orderCategories');
    const update = vi.spyOn(home(), 'updateCategory');
    await categories();

    dragTo(rowEl('Water'), topOf(rowEl('Electricity')) + 2);
    await waitFor(() => expect(order).toHaveBeenCalledTimes(1));
    expect(order.mock.calls[0]?.[0]).toEqual({ groupId: 'bills', parentId: 'utilities', ids: ['water', 'power', 'gas', 'internet'], from: ['power', 'gas', 'water', 'internet'] });
    await waitFor(() => expect(within(rowEl('Water')).queryByRole('button', { name: 'Move Water up' })?.getAttribute('aria-disabled')).toBe('true'));
    // The grips hold until the categories are read again.
    await waitFor(() => expect(gripOf(rowEl('Gas')).getAttribute('aria-disabled')).toBeNull());

    pickUp(rowEl('Gas'), topOf(rowEl('Pet food')) + 2);
    expect(must(document.querySelector('.cw-dropline')).textContent).toBe('Last under Pets');
    pointer(document, 'pointerup', topOf(rowEl('Pet food')) + 2);
    await waitFor(() => expect(update).toHaveBeenCalledWith('gas', { groupId: 'later', parentId: pets.id }));
    await waitFor(() => expect(rowEl('Gas').closest('li.mcat')?.querySelector(':scope > ul > li.mrow:not(.child) .mname')?.textContent).toBe('Pets'));
    expect(order).toHaveBeenCalledTimes(1);
  });

  it('a line item never lands among categories: dropped among them it goes to the nearest list of line items', async () => {
    layOut();
    const update = vi.spyOn(home(), 'updateCategory');
    const order = vi.spyOn(home(), 'orderCategories');
    await categories();
    // Over Living's categories: only Utilities holds line items, so the line stays at its own list.
    dragTo(rowEl('Gas'), topOf(rowEl('Fuel')) + 2);
    expect(update).not.toHaveBeenCalled();
    await waitFor(() => expect(order).toHaveBeenCalledTimes(1));
    expect(order.mock.calls[0]?.[0]).toEqual(expect.objectContaining({ groupId: 'bills', parentId: 'utilities', ids: ['power', 'water', 'internet', 'gas'] }));
  });

  it('a refused order shows the server’s words under the row and moves nothing', async () => {
    layOut();
    await categories();
    // Another tab moves Eating out above Fuel; the window still shows the old order.
    await home().orderCategories({ groupId: 'living', parentId: null, ids: ['groceries', 'eating', 'fuel', 'household', 'cleaner'], from: LIVING });
    dragTo(rowEl('Fuel'), topOf(rowEl('Groceries')) + 2);
    expect((await within(rowEl('Fuel')).findByRole('alert')).textContent).toBe('Something changed while this order was saving. Try again.');
    await waitFor(() => expect(namesIn('Living')).toEqual(['Groceries', 'Eating out', 'Fuel', 'Household', 'Cleaner']));
  });

  it('Escape mid-drag puts it back: nothing is sent and the window stays open', async () => {
    layOut();
    const order = vi.spyOn(home(), 'orderCategories');
    const update = vi.spyOn(home(), 'updateCategory');
    await categories();
    pickUp(rowEl('Fuel'), topOf(rowEl('Holiday')) + 2);
    expect(fireEvent.keyDown(document.activeElement ?? document.body, { key: 'Escape' })).toBe(false);
    expect(document.querySelector('.cw-dropline')).toBeNull();
    expect(rowEl('Fuel').classList.contains('dragsrc')).toBe(false);
    expect(document.body.classList.contains('cw-dragging')).toBe(false);
    pointer(document, 'pointerup', topOf(rowEl('Holiday')) + 2);
    expect(order).not.toHaveBeenCalled();
    expect(update).not.toHaveBeenCalled();
    expect(screen.getByRole('dialog', { name: 'Categories' })).toBeTruthy();
  });

  it('while an order is on its way the grips and arrows hold: a second drop or press sends nothing', async () => {
    layOut();
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const real = home().orderCategories;
    const order = vi.spyOn(home(), 'orderCategories').mockImplementation(async (body) => { await held; return real(body); });
    const update = vi.spyOn(home(), 'updateCategory');
    await categories();
    try {
      dragTo(rowEl('Fuel'), topOf(rowEl('Groceries')) + 2);
      await waitFor(() => expect(order).toHaveBeenCalledTimes(1));
      expect(gripOf(rowEl('Household')).getAttribute('aria-disabled')).toBe('true');
      expect(win().getByRole('button', { name: 'Move Household up' }).getAttribute('aria-disabled')).toBe('true');
      // A grip held: nothing is picked up, so no line shows while the pointer moves.
      pickUp(rowEl('Household'), topOf(rowEl('Groceries')) + 2);
      expect(document.querySelector('.cw-dropline')).toBeNull();
      expect(document.body.classList.contains('cw-dragging')).toBe(false);
      pointer(document, 'pointerup', topOf(rowEl('Groceries')) + 2);
      dragTo(rowEl('Holiday'), topOf(rowEl('Fuel')) + 2);
      fireEvent.click(win().getByRole('button', { name: 'Move Household up' }));
    } finally {
      release();
    }
    await waitFor(() => expect(gripOf(rowEl('Household')).getAttribute('aria-disabled')).toBeNull());
    expect(order).toHaveBeenCalledTimes(1);
    expect(update).not.toHaveBeenCalled();
  });

  it('a drop in another list keeps the focus that was in the row: it goes to the row’s ⋯ there', async () => {
    layOut();
    await categories();
    act(() => more('Fuel').focus());
    dragTo(rowEl('Fuel'), topOf(rowEl('Holiday')) + 2);
    await waitFor(() => expect(namesIn('Later')).toContain('Fuel'));
    await waitFor(() => expect(document.activeElement).toBe(more('Fuel')));
  });

  for (const [how, end] of [
    ['another pointer’s release', () => pointer(document, 'pointerup', 0, { pointerId: 2 })],
    ['a move with no button held', () => pointer(document, 'pointermove', 0, { buttons: 0 })],
    ['the window losing the focus', () => fireEvent.blur(window)],
    ['a lost pointer capture', () => fireEvent(gripOf(rowEl('Fuel')), new Event('lostpointercapture'))],
  ] as const) {
    it(`a drag follows only its own pointer, and ends with nothing sent on ${how}`, async () => {
      layOut();
      const order = vi.spyOn(home(), 'orderCategories');
      await categories();
      const y = topOf(rowEl('Groceries')) + 2;
      pickUp(rowEl('Fuel'), y);
      expect(document.querySelector('.cw-dropline')).toBeTruthy();
      act(() => { end(); });
      if (how === 'another pointer’s release') {
        // Another finger's release is not this drag's: it goes on, and its own release drops it.
        expect(document.querySelector('.cw-dropline')).toBeTruthy();
        expect(order).not.toHaveBeenCalled();
        pointer(document, 'pointerup', y);
        await waitFor(() => expect(order).toHaveBeenCalledTimes(1));
        return;
      }
      expect(document.querySelector('.cw-dropline')).toBeNull();
      expect(document.body.classList.contains('cw-dragging')).toBe(false);
      // A release that comes later, anywhere, sends nothing, and keys are the window's again: Escape closes it.
      pointer(document, 'pointerup', y);
      fireEvent.keyDown(more('Fuel'), { key: 'Escape' });
      await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Categories' })).toBeNull());
      expect(order).not.toHaveBeenCalled();
    });
  }

  it('a press on a grip while a menu is open closes the menu and starts no drag', async () => {
    layOut();
    await categories();
    fireEvent.click(more('Fuel'));
    pickUp(rowEl('Household'), topOf(rowEl('Groceries')) + 2);
    expect(menu()).toBeNull();
    expect(document.querySelector('.cw-dropline')).toBeNull();
  });
});
