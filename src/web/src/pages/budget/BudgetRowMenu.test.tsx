import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import type { BudgetMonth } from '../../api/types';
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
const { ApiError } = await import('../../api/api');
const { findCategory } = await import('../../budget/logic');
const { centsToEntry, formatMoney } = await import('../../money');
const { today } = await import('../../clock');
const { toIsoMonth } = await import('../../dates');
const { keys } = await import('../../queries');
const { anyReturnSending } = await import('../../budget/hideSending');

function open(layout: 'list' | 'runway' | 'board' = 'list', month = '2026-12') {
  localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify({ scale: 'month', mode: 'now', layout }));
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget?month=${month}`]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
  return qc;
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

  it('Hide (H) hides a category whose month is zero at once, and says where to show it again', async () => {
    const spare = await home().createCategory({ groupId: 'living', name: 'Spare' });
    const update = vi.spyOn(home(), 'updateCategory');
    const move = vi.spyOn(home(), 'moveMoney');
    open();
    fireEvent.contextMenu(await rowOf('Spare'), { clientX: 10, clientY: 10 });
    fireEvent.keyDown(document.activeElement as Element, { key: 'h' });
    await waitFor(() => expect(update).toHaveBeenCalledWith(spare.id, { isHidden: true }));
    await waitFor(() => expect(toast()).toBe('Spare hidden. Show it again in Categories.'));
    await waitFor(async () => expect(within(await categories()).queryByText('Spare', { selector: 'td.name, td.name *' })).toBeNull());
    expect(move).not.toHaveBeenCalled();
    expect(screen.queryByRole('dialog')).toBeNull();
  });
});

// Owner, 3 December 2026: hiding a category that holds money asks to return its Available to Unallocated (an ordinary
// move, one undo step), then hides it; an overspent one is covered first; a hidden one still shows while its month is not zero.
describe('Hide on a category that holds money', () => {
  // Every Return a test sent has answered by its end: none is left on its way for the next.
  afterEach(async () => { await waitFor(() => expect(anyReturnSending()).toBe(false)); });
  const ask = () => screen.getByRole('dialog', { name: /^Hide / });
  // The month on screen is today's month, so the figures are read from the invented server for it, never written in.
  const thisMonth = () => toIsoMonth(today());
  const figure = async (id: string) => must(findCategory((await home().getBudget(thisMonth(), 'month', 'now')).groups, id)).figures.availableCents;
  async function hide(name: string) {
    fireEvent.contextMenu(await rowOf(name), { clientX: 10, clientY: 10 });
    fireEvent.keyDown(document.activeElement as Element, { key: 'h' });
    return ask();
  }

  it('asks first, in the server’s figure for the month on screen, and sends nothing until asked', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    const move = vi.spyOn(home(), 'moveMoney');
    open('list', thisMonth());
    const holds = await figure('fuel');
    expect(holds).toBeGreaterThan(0);
    const box = await hide('Fuel');
    expect(screen.getByRole('dialog', { name: 'Hide Fuel' })).toBe(box);
    expect(within(box).getByText(`Fuel holds ${formatMoney(holds)}. Return it to Unallocated and hide it?`)).toBeTruthy();
    expect(document.activeElement).toBe(within(box).getByRole('button', { name: 'Return and hide' }));
    expect(screen.queryByRole('menu')).toBeNull();
    expect(update).not.toHaveBeenCalled();
    expect(move).not.toHaveBeenCalled();
  });

  it('Return and hide moves exactly the Available to Unallocated in the month on screen, then hides; the row stays, marked hidden, offering Show', async () => {
    const holds = await figure('fuel');
    const update = vi.spyOn(home(), 'updateCategory');
    const move = vi.spyOn(home(), 'moveMoney');
    open('list', thisMonth());
    const box = await hide('Fuel');
    fireEvent.click(within(box).getByRole('button', { name: 'Return and hide' }), { detail: 1 });
    await waitFor(() => expect(update).toHaveBeenCalledWith('fuel', { isHidden: true }));
    expect(move).toHaveBeenCalledTimes(1);
    expect(move).toHaveBeenCalledWith(thisMonth(), { fromCategoryId: 'fuel', toCategoryId: null, amountCents: holds, expectReturnableCents: holds }, 'month', 'now');
    expect(move.mock.invocationCallOrder[0]).toBeLessThan(update.mock.invocationCallOrder[0] as number);
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    // The safety net: Fuel's month is not zero (it was spent from), so it still shows, marked hidden.
    const row = await waitFor(async () => {
      const r = await rowOf('Fuel');
      expect(r.querySelector('.tag.hid')?.textContent).toBe('hidden');
      return r;
    });
    await waitFor(() => expect(document.activeElement).toBe(row));
    fireEvent.contextMenu(row, { clientX: 10, clientY: 10 });
    expect(items().map((b) => b.querySelector('span')?.textContent)).toEqual(['Set Needs', 'Move money', 'Rename', 'Show', 'Edit categories']);
    fireEvent.click(item('Show'));
    await waitFor(() => expect(update).toHaveBeenCalledWith('fuel', { isHidden: false }));
    await waitFor(async () => expect((await rowOf('Fuel')).querySelector('.tag.hid')).toBeNull());
  });

  it('Cancel and Escape send nothing and put the focus back on the row', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    const move = vi.spyOn(home(), 'moveMoney');
    open('list', thisMonth());
    let box = await hide('Fuel');
    fireEvent.click(within(box).getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(await rowOf('Fuel'));
    box = await hide('Fuel');
    const esc = fireEvent.keyDown(within(box).getByRole('button', { name: 'Return and hide' }), { key: 'Escape' });
    expect(esc).toBe(false);
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(await rowOf('Fuel'));
    expect(update).not.toHaveBeenCalled();
    expect(move).not.toHaveBeenCalled();
  });

  it('the second click of a double click and a held Enter send nothing more', async () => {
    const move = vi.spyOn(home(), 'moveMoney');
    open('list', thisMonth());
    const box = await hide('Fuel');
    const go = within(box).getByRole('button', { name: 'Return and hide' });
    expect(fireEvent.keyDown(go, { key: 'Enter', repeat: true })).toBe(false);
    fireEvent.click(go, { detail: 2 });
    expect(move).not.toHaveBeenCalled();
    fireEvent.click(go, { detail: 1 });
    fireEvent.click(go, { detail: 1 });
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(move).toHaveBeenCalledTimes(1);
  });

  it('a refused move hides nothing, and the box shows the server’s words', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    vi.spyOn(home(), 'moveMoney').mockRejectedValue(new ApiError(409, 'Someone else changed this month. Try again.'));
    open('list', thisMonth());
    const box = await hide('Fuel');
    fireEvent.click(within(box).getByRole('button', { name: 'Return and hide' }), { detail: 1 });
    expect((await within(box).findByRole('alert')).textContent).toBe('Someone else changed this month. Try again.');
    expect(update).not.toHaveBeenCalled();
  });

  // A refusal's words belong to the question they answer: whatever drops that question drops them with it, so they never
  // show under another category's question.
  async function refusedInFuel() {
    vi.spyOn(home(), 'moveMoney').mockRejectedValueOnce(new ApiError(409, 'Someone else changed this month. Try again.'));
    const box = await hide('Fuel');
    fireEvent.click(within(box).getByRole('button', { name: 'Return and hide' }), { detail: 1 });
    expect((await within(box).findByRole('alert')).textContent).toBe('Someone else changed this month. Try again.');
  }
  const noWords = () => expect(within(ask()).queryByRole('alert')).toBeNull();

  it('a refusal’s words go with its question when another Hide replaces it', async () => {
    open('list', thisMonth());
    await refusedInFuel();
    await hide('Utilities');
    expect(within(ask()).getByRole('heading').textContent).toBe('Hide Utilities');
    noWords();
  });

  it('a refusal’s words go with its question when Show is chosen on another row', async () => {
    await home().updateCategory('household', { isHidden: true });
    const update = vi.spyOn(home(), 'updateCategory');
    open('list', thisMonth());
    await refusedInFuel();
    fireEvent.contextMenu(await rowOf('Household'), { clientX: 10, clientY: 10 });
    fireEvent.click(item('Show'));
    await waitFor(() => expect(update).toHaveBeenCalledWith('household', { isHidden: false }));
    await waitFor(async () => expect((await rowOf('Household')).querySelector('.tag.hid')).toBeNull());
    await hide('Utilities');
    noWords();
  });

  it('a refusal’s words go with its question when Cover overspending takes the question’s place', async () => {
    open('list', thisMonth());
    await refusedInFuel();
    await hide('Eating out');
    noWords();
    fireEvent.click(within(ask()).getByRole('button', { name: 'Cover overspending' }));
    const cover = await screen.findByRole('dialog', { name: 'Cover' });
    fireEvent.keyDown(cover, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Cover' })).toBeNull());
    await hide('Utilities');
    noWords();
  });

  it('a refusal’s words go with Cancel', async () => {
    open('list', thisMonth());
    await refusedInFuel();
    fireEvent.click(within(ask()).getByRole('button', { name: 'Cancel' }));
    await hide('Fuel');
    noWords();
  });

  it('Hide does nothing on a row whose Return is on its way, and a refusal for its dropped question is a toast, never words in another question', async () => {
    const h = home();
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const move = vi.spyOn(h, 'moveMoney').mockImplementationOnce(async () => { await held; throw new ApiError(409, 'Someone else changed this month. Try again.'); });
    open('list', thisMonth());
    try {
      const box = await hide('Fuel');
      fireEvent.click(within(box).getByRole('button', { name: 'Return and hide' }), { detail: 1 });
      await waitFor(() => expect(move).toHaveBeenCalledTimes(1));
      // Opening the row menu drops the question; Hide on Fuel then does nothing while its Return is on its way.
      fireEvent.contextMenu(await rowOf('Fuel'), { clientX: 10, clientY: 10 });
      fireEvent.keyDown(document.activeElement as Element, { key: 'h' });
      expect(screen.queryByRole('dialog', { name: /^Hide / })).toBeNull();
      await hide('Utilities');
    } finally {
      release();
    }
    await waitFor(() => expect(toast()).toBe('Someone else changed this month. Try again.'));
    noWords();
  });

  /** Holds Fuel's next move until `release`; then lets it through to the invented server. */
  function holdMove() {
    const h = home();
    const original = h.moveMoney.bind(h);
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const move = vi.spyOn(h, 'moveMoney').mockImplementationOnce(async (...args) => { await held; return original(...args); });
    return { move, release: () => release() };
  }

  it('a click elsewhere waits for a sent Return; the box reads busy until the row is hidden', async () => {
    const { release } = holdMove();
    const update = vi.spyOn(home(), 'updateCategory');
    open('list', thisMonth());
    const box = await hide('Fuel');
    const go = within(box).getByRole('button', { name: 'Return and hide' });
    fireEvent.click(go, { detail: 1 });
    try {
      await waitFor(() => expect(go.getAttribute('aria-disabled')).toBe('true'));
      fireEvent.mouseDown(document.body);
      expect(screen.getByRole('dialog', { name: 'Hide Fuel' })).toBe(box);
    } finally {
      release();
    }
    await waitFor(() => expect(update).toHaveBeenCalledWith('fuel', { isHidden: true }));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: /^Hide / })).toBeNull());
  });

  for (const how of ['Escape', 'Cancel'] as const) {
    it(`${how} closes the box while a sent Return is on its way, saying so; Undo stops waiting, and the Return still completes`, async () => {
      const { move, release } = holdMove();
      const update = vi.spyOn(home(), 'updateCategory');
      open('list', thisMonth());
      const box = await hide('Fuel');
      const go = within(box).getByRole('button', { name: 'Return and hide' });
      fireEvent.click(go, { detail: 1 });
      try {
        await waitFor(() => expect(move).toHaveBeenCalledTimes(1));
        await waitFor(() => expect(screen.getByRole('button', { name: 'Undo' }).title).toBe('Answer the question first'));
        if (how === 'Escape') expect(fireEvent.keyDown(go, { key: 'Escape' })).toBe(false);
        else fireEvent.click(within(box).getByRole('button', { name: 'Cancel' }));
        await waitFor(() => expect(screen.queryByRole('dialog', { name: /^Hide / })).toBeNull());
        expect(toast()).toBe('Return and hide is still on its way.');
        await waitFor(() => expect(screen.getByRole('button', { name: 'Undo' }).title).not.toBe('Answer the question first'));
        // Hide on that row does nothing while the Return is on its way.
        fireEvent.contextMenu(await rowOf('Fuel'), { clientX: 10, clientY: 10 });
        fireEvent.keyDown(document.activeElement as Element, { key: 'h' });
        expect(screen.queryByRole('dialog', { name: /^Hide / })).toBeNull();
      } finally {
        release();
      }
      await waitFor(() => expect(update).toHaveBeenCalledWith('fuel', { isHidden: true }));
      await waitFor(() => expect(toast()).toBe('Fuel hidden. Show it again in Categories.'));
      expect(move).toHaveBeenCalledTimes(1);
    });
  }

  it('a Return on its way from the Categories window stops Hide on that row of the budget page, and the other way round', async () => {
    const first = holdMove();
    open('list', thisMonth());
    // From the page: Return on Fuel, then the question is taken away by opening another row's menu (still on its way).
    const box = await hide('Fuel');
    fireEvent.click(within(box).getByRole('button', { name: 'Return and hide' }), { detail: 1 });
    try {
      await waitFor(() => expect(first.move).toHaveBeenCalledTimes(1));
      fireEvent.contextMenu(await rowOf('Groceries'), { clientX: 10, clientY: 10 });
      fireEvent.keyDown(document.activeElement as Element, { key: 'Escape' });
      await waitFor(() => expect(screen.queryByRole('dialog', { name: /^Hide / })).toBeNull());
      expect(toast()).not.toBe('Return and hide is still on its way.');
      // The Categories window: Hide on Fuel does nothing.
      fireEvent.click(await screen.findByRole('button', { name: 'Household: budget menu' }));
      fireEvent.click(screen.getByRole('button', { name: 'Categories' }));
      const win = await screen.findByRole('dialog', { name: 'Categories' });
      const read = vi.spyOn(home(), 'getBudget');
      const reads = read.mock.calls.length;
      fireEvent.click(await within(win).findByRole('button', { name: 'Hide Fuel' }));
      expect(read.mock.calls.length).toBe(reads);
      await waitFor(() => expect(toast()).toBe('Return and hide is still on its way.'));
      expect(within(win).queryByRole('button', { name: 'Return and hide' })).toBeNull();
      fireEvent.click(within(win).getByRole('button', { name: 'Done' }));
      await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Categories' })).toBeNull());
    } finally {
      first.release();
    }
    await waitFor(async () => expect((await rowOf('Fuel')).querySelector('.tag.hid')).toBeTruthy());
    // From the window: Return on Household, Done, then the page's Hide on Household does nothing.
    const second = holdMove();
    fireEvent.click(await screen.findByRole('button', { name: 'Household: budget menu' }));
    fireEvent.click(screen.getByRole('button', { name: 'Categories' }));
    const win = await screen.findByRole('dialog', { name: 'Categories' });
    fireEvent.click(await within(win).findByRole('button', { name: 'Hide Household' }));
    const goWin = await within(win).findByRole('button', { name: 'Return and hide' });
    fireEvent.click(goWin, { detail: 1 });
    try {
      // The window's Return is on its way (the spy is the page's earlier one, so its count includes that move).
      await waitFor(() => expect(goWin.getAttribute('aria-disabled')).toBe('true'));
      expect(second.move).toHaveBeenCalledTimes(2);
      fireEvent.click(within(win).getByRole('button', { name: 'Done' }));
      await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Categories' })).toBeNull());
      expect(toast()).not.toBe('Return and hide is still on its way.');
      fireEvent.contextMenu(await rowOf('Household'), { clientX: 10, clientY: 10 });
      fireEvent.keyDown(document.activeElement as Element, { key: 'h' });
      expect(screen.queryByRole('dialog', { name: /^Hide / })).toBeNull();
      await waitFor(() => expect(toast()).toBe('Return and hide is still on its way.'));
    } finally {
      second.release();
    }
    await waitFor(() => expect(toast()).toBe('Household hidden'));
  });

  it('a newer read that changes what the box offers never pulls the focus back from where the person put it', async () => {
    const { release } = holdMove();
    const qc = open('list', thisMonth());
    const box = await hide('Fuel');
    fireEvent.click(within(box).getByRole('button', { name: 'Return and hide' }), { detail: 1 });
    try {
      const groceries = await rowOf('Groceries');
      groceries.focus();
      expect(document.activeElement).toBe(groceries);
      // Elsewhere Fuel becomes overspent; the page reads the month again.
      const f = must(findCategory((await home().getBudget(thisMonth(), 'month', 'now')).groups, 'fuel')).figures;
      await home().setAllocation(thisMonth(), 'fuel', f.allocatedCents - f.availableCents - 1000);
      await act(async () => { await qc.invalidateQueries({ queryKey: keys.budgetAll(FIXTURE_BUDGET_ID) }); });
      expect(await within(ask()).findByRole('button', { name: 'Cover overspending' })).toBeTruthy();
      await waitFor(() => expect(qc.isFetching()).toBe(0));
      expect(document.activeElement).toBe(await rowOf('Groceries'));
    } finally {
      release();
    }
  });

  it('when a newer read turns the question overspent, the focus moves to what the box now offers', async () => {
    open('list', thisMonth());
    const box = await hide('Fuel');
    const f = must(findCategory((await home().getBudget(thisMonth(), 'month', 'now')).groups, 'fuel')).figures;
    await home().setAllocation(thisMonth(), 'fuel', f.allocatedCents - f.availableCents - 1000);
    fireEvent.click(within(box).getByRole('button', { name: 'Return and hide' }), { detail: 1 });
    const cover = await within(ask()).findByRole('button', { name: 'Cover overspending' });
    await waitFor(() => expect(document.activeElement).toBe(cover));
    expect(within(ask()).getByRole('alert').textContent).toBe('The money in Fuel has changed. Look again before returning it.');
  });

  it('a line item shown under a hidden category is marked hidden, and Show names and shows its category', async () => {
    await home().updateCategory('utilities', { isHidden: true });
    const update = vi.spyOn(home(), 'updateCategory');
    open('list', thisMonth());
    const elec = await rowOf('Electricity');
    expect(elec.querySelector('.tag.hid')?.textContent).toBe('hidden');
    fireEvent.contextMenu(elec, { clientX: 10, clientY: 10 });
    expect(within(menu()).queryByRole('menuitem', { name: /^Hide/ })).toBeNull();
    fireEvent.click(item('Show Utilities'));
    await waitFor(() => expect(update).toHaveBeenCalledWith('utilities', { isHidden: false }));
    await waitFor(async () => expect((await rowOf('Electricity')).querySelector('.tag.hid')).toBeNull());
  });

  it('a refused hide after the move leaves the money returned and shows the refusal', async () => {
    vi.spyOn(home(), 'updateCategory').mockRejectedValue(new ApiError(409, 'Fuel cannot be hidden just now.'));
    const move = vi.spyOn(home(), 'moveMoney');
    open('list', thisMonth());
    const box = await hide('Fuel');
    fireEvent.click(within(box).getByRole('button', { name: 'Return and hide' }), { detail: 1 });
    await waitFor(() => expect(toast()).toBe('Fuel cannot be hidden just now.'));
    expect(move).toHaveBeenCalledTimes(1);
    const after = await home().getBudget(thisMonth(), 'month', 'now');
    expect(findCategory(after.groups, 'fuel')?.figures.availableCents).toBe(0);
    expect(findCategory(after.groups, 'fuel')?.isHidden).toBe(false);
  });

  it('an overspent category is not hidden: Hide says to cover it first and offers the Cover box', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    const move = vi.spyOn(home(), 'moveMoney');
    open('list', thisMonth());
    const over = await figure('eating');
    expect(over).toBeLessThan(0);
    const box = await hide('Eating out');
    expect(within(box).getByText(`Eating out is overspent by ${formatMoney(-over)}. Cover it first.`)).toBeTruthy();
    expect(within(box).queryByRole('button', { name: 'Return and hide' })).toBeNull();
    fireEvent.click(within(box).getByRole('button', { name: 'Cover overspending' }));
    expect(await screen.findByRole('dialog', { name: 'Cover' })).toBeTruthy();
    expect(screen.queryByRole('dialog', { name: /^Hide / })).toBeNull();
    expect(update).not.toHaveBeenCalled();
    expect(move).not.toHaveBeenCalled();
  });

  it('a category holding line items is judged by them: while one holds money, hide each line item first', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    open('list', thisMonth());
    const box = await hide('Utilities');
    expect(within(box).getByText('Utilities has line items holding money. Hide each line item first.')).toBeTruthy();
    fireEvent.click(within(box).getByRole('button', { name: 'Cancel' }));
    expect(update).not.toHaveBeenCalled();
  });

  it('a payment category goes straight to the server, which answers as before, and nothing is moved', async () => {
    const move = vi.spyOn(home(), 'moveMoney');
    open('list', thisMonth());
    fireEvent.contextMenu(await rowOf('Credit card payment'), { clientX: 10, clientY: 10 });
    fireEvent.keyDown(document.activeElement as Element, { key: 'h' });
    await waitFor(() => expect(toast()).toBe('Credit card payment is the payment category of Credit card. Close the account to hide it.'));
    expect(move).not.toHaveBeenCalled();
  });

  it('Cover offers a hidden category the page shows as where the money comes from, and Move still never offers it as where money goes', async () => {
    await home().updateCategory('groceries', { isHidden: true });
    const move = vi.spyOn(home(), 'moveMoney');
    open('list', thisMonth());
    expect((await rowOf('Groceries')).querySelector('.tag.hid')).toBeTruthy();
    fireEvent.contextMenu(await rowOf('Eating out'), { clientX: 10, clientY: 10 });
    fireEvent.click(item('Cover overspending'));
    const cover = await screen.findByRole('dialog', { name: 'Cover' });
    fireEvent.click(within(within(cover).getByRole('listbox')).getByText('Groceries'));
    fireEvent.click(within(cover).getByRole('button', { name: 'Cover' }));
    await waitFor(() => expect(move).toHaveBeenCalledWith(thisMonth(), expect.objectContaining({ fromCategoryId: 'groceries', toCategoryId: 'eating' }), 'month', 'now'));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Cover' })).toBeNull());
    fireEvent.contextMenu(await rowOf('Fuel'), { clientX: 10, clientY: 10 });
    fireEvent.keyDown(document.activeElement as Element, { key: 'M' });
    const box = await screen.findByRole('dialog', { name: 'Move' });
    expect(within(within(box).getByRole('listbox')).queryByText('Groceries')).toBeNull();
  });

  it('a hidden category the page shows can have money taken out: its own figure moves money out, and its allocation can be set lower', async () => {
    await home().updateCategory('groceries', { isHidden: true });
    const set = vi.spyOn(home(), 'setAllocation');
    open('list', thisMonth());
    const allocated = must(findCategory((await home().getBudget(thisMonth(), 'month', 'now')).groups, 'groceries')).figures.allocatedCents;
    fireEvent.click(await rowOf('Groceries'));
    const panel = await screen.findByRole('complementary', { name: 'About Groceries' });
    expect(within(panel).getByRole('button', { name: /^Move money out of Groceries/ })).toBeTruthy();
    fireEvent.click(within(panel).getByRole('button', { name: /^Allocated for Groceries, / }));
    const input = await screen.findByRole('textbox', { name: /^Allocated for Groceries/ });
    fireEvent.change(input, { target: { value: centsToEntry(allocated - 1000) } });
    fireEvent.keyDown(input, { key: 'Enter' });
    await waitFor(() => expect(set).toHaveBeenCalledWith(thisMonth(), 'groceries', allocated - 1000, 'month', 'now'));
    await waitFor(async () => expect(must(findCategory((await home().getBudget(thisMonth(), 'month', 'now')).groups, 'groceries')).figures.allocatedCents).toBe(allocated - 1000));
  });

  it('a hidden category the safety net shows is never offered in the move box', async () => {
    await home().updateCategory('household', { isHidden: true });
    open('list', thisMonth());
    expect((await rowOf('Household')).querySelector('.tag.hid')).toBeTruthy();
    fireEvent.contextMenu(await rowOf('Fuel'), { clientX: 10, clientY: 10 });
    fireEvent.keyDown(document.activeElement as Element, { key: 'M' });
    const box = await screen.findByRole('dialog', { name: 'Move' });
    const list = within(box).getByRole('listbox');
    expect(within(list).queryByText('Household')).toBeNull();
    expect(within(list).getByText('Groceries')).toBeTruthy();
  });

  /**
   * Reads Fuel's `returnableCents` as `cents` (the invented server keeps no later months, so it cannot make a later month
   * need Fuel's money itself) and lets the move through without the expected figure, which the invented server would judge
   * against its own. Returns the move spy.
   */
  function laterMonthNeeds(id: string, cents: number) {
    const h = home();
    const read = h.getBudget.bind(h), send = h.moveMoney.bind(h);
    const patch = (m: BudgetMonth): BudgetMonth => ({ ...m, groups: m.groups.map((g) => ({ ...g, categories: g.categories.map((c) => (c.id === id && c.funding ? { ...c, funding: { ...c.funding, returnableCents: cents } } : c)) })) });
    vi.spyOn(h, 'getBudget').mockImplementation(async (...args) => patch(await read(...args)));
    return vi.spyOn(h, 'moveMoney').mockImplementation(async (month, body, ...rest) =>
      patch(await send(month, { fromCategoryId: body.fromCategoryId, toCategoryId: body.toCategoryId, amountCents: body.amountCents }, ...rest)));
  }

  it('returns only what can come out without overspending a later month: the question says how much and why, and the move sends that figure as expected', async () => {
    const holds = await figure('fuel');
    const move = laterMonthNeeds('fuel', 5000);
    const update = vi.spyOn(home(), 'updateCategory');
    open('list', thisMonth());
    const box = await hide('Fuel');
    expect(within(box).getByText(`Fuel holds ${formatMoney(holds)}, of which $50.00 can be returned without overspending a later month. Return that and hide it?`)).toBeTruthy();
    fireEvent.click(within(box).getByRole('button', { name: 'Return and hide' }), { detail: 1 });
    await waitFor(() => expect(update).toHaveBeenCalledWith('fuel', { isHidden: true }));
    expect(move).toHaveBeenCalledWith(thisMonth(), { fromCategoryId: 'fuel', toCategoryId: null, amountCents: 5000, expectReturnableCents: 5000 }, 'month', 'now');
  });

  it('when returning any of it would overspend a later month (the Fuel case), Hide explains and hides nothing', async () => {
    const holds = await figure('fuel');
    const move = laterMonthNeeds('fuel', 0);
    const update = vi.spyOn(home(), 'updateCategory');
    open('list', thisMonth());
    const box = await hide('Fuel');
    expect(within(box).getByText(`Fuel holds ${formatMoney(holds)}, but returning any of it would overspend a later month, so none can be returned. It stays shown.`)).toBeTruthy();
    expect(within(box).queryByRole('button', { name: 'Return and hide' })).toBeNull();
    fireEvent.click(within(box).getByRole('button', { name: 'Cancel' }));
    expect(move).not.toHaveBeenCalled();
    expect(update).not.toHaveBeenCalled();
  });

  it('a figure that changed since it was read is refused: nothing moved, nothing hidden, and the question shows the new figure', async () => {
    const holds = await figure('fuel');
    const update = vi.spyOn(home(), 'updateCategory');
    open('list', thisMonth());
    const box = await hide('Fuel');
    // Elsewhere, more is allocated to Fuel after the page read it.
    const allocated = must(findCategory((await home().getBudget(thisMonth(), 'month', 'now')).groups, 'fuel')).figures.allocatedCents;
    await home().setAllocation(thisMonth(), 'fuel', allocated + 1000);
    fireEvent.click(within(box).getByRole('button', { name: 'Return and hide' }), { detail: 1 });
    expect((await within(box).findByRole('alert')).textContent).toBe('The money in Fuel has changed. Look again before returning it.');
    expect(update).not.toHaveBeenCalled();
    expect(await figure('fuel')).toBe(holds + 1000);
    expect(await within(ask()).findByText(`Fuel holds ${formatMoney(holds + 1000)}. Return it to Unallocated and hide it?`)).toBeTruthy();
  });

  it('when the money changed and Fuel now holds nothing, the box closes, the server’s words show, and nothing is hidden', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    open('list', thisMonth());
    const box = await hide('Fuel');
    const f = must(findCategory((await home().getBudget(thisMonth(), 'month', 'now')).groups, 'fuel')).figures;
    await home().setAllocation(thisMonth(), 'fuel', f.allocatedCents - f.availableCents);
    fireEvent.click(within(box).getByRole('button', { name: 'Return and hide' }), { detail: 1 });
    await waitFor(() => expect(toast()).toBe('The money in Fuel has changed. Look again before returning it.'));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: /^Hide / })).toBeNull());
    // The box went by itself with the focus in it: the focus is back on the row.
    await waitFor(async () => expect(document.activeElement).toBe(await rowOf('Fuel')));
    expect(update).not.toHaveBeenCalled();
    expect((await rowOf('Fuel')).querySelector('.tag.hid')).toBeNull();
  });

  it('a refusal arriving after its question was taken away shows as a toast', async () => {
    const h = home();
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    vi.spyOn(h, 'moveMoney').mockImplementation(async () => { await held; throw new ApiError(409, 'Someone else changed this month. Try again.'); });
    const update = vi.spyOn(h, 'updateCategory');
    open('list', thisMonth());
    const box = await hide('Fuel');
    fireEvent.click(within(box).getByRole('button', { name: 'Return and hide' }), { detail: 1 });
    try {
      // A sent Return's box waits for a click elsewhere; opening another row's menu takes the question away.
      fireEvent.contextMenu(await rowOf('Groceries'), { clientX: 10, clientY: 10 });
      await waitFor(() => expect(screen.queryByRole('dialog', { name: /^Hide / })).toBeNull());
    } finally {
      release();
    }
    await waitFor(() => expect(toast()).toBe('Someone else changed this month. Try again.'));
    expect(update).not.toHaveBeenCalled();
  });

  it('Undo and Redo wait while the question is open', async () => {
    open('list', thisMonth());
    await hide('Fuel');
    const undo = screen.getByRole('button', { name: 'Undo' });
    await waitFor(() => expect(undo.title).toBe('Answer the question first'));
    expect(undo.getAttribute('aria-disabled')).toBe('true');
    fireEvent.click(within(ask()).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.getByRole('button', { name: 'Undo' }).title).not.toBe('Answer the question first'));
  });

  it('after Return and hide takes a row off the page, the focus goes to its group’s heading', async () => {
    const spare = await home().createCategory({ groupId: 'living', name: 'Spare' });
    await home().setAllocation(thisMonth(), spare.id, 1000);
    open('list', thisMonth());
    const box = await hide('Spare');
    fireEvent.click(within(box).getByRole('button', { name: 'Return and hide' }), { detail: 1 });
    await waitFor(async () => expect(within(await categories()).queryByText('Spare', { selector: 'td.name, td.name *' })).toBeNull());
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Hide categories in Living' })));
  });

  it('on a hidden row the page still shows, the panel offers no funding, only moving money out or covering; Allocated stays editable', async () => {
    await home().updateCategory('groceries', { isHidden: true });
    open('list', thisMonth());
    fireEvent.click(await rowOf('Groceries'));
    const panel = await screen.findByRole('complementary', { name: 'About Groceries' });
    expect(within(panel).queryByRole('button', { name: /^Fund / })).toBeNull();
    expect(within(panel).queryByRole('list', { name: 'Take money back' })).toBeNull();
    expect(within(panel).queryByRole('list', { name: "Set this month's allocation from earlier months" })).toBeNull();
    expect(within(panel).getByRole('button', { name: /^Allocated for Groceries, / })).toBeTruthy();
    expect(within(panel).getByRole('button', { name: /^Move money out of Groceries/ })).toBeTruthy();
  });
});

describe('the row menu, the rest', () => {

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
