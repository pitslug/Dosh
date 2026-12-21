import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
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
const { ApiError } = await import('../../api/api');
const { findCategory } = await import('../../budget/logic');
const { formatMoney } = await import('../../money');
const { today } = await import('../../clock');
const { toIsoMonth } = await import('../../dates');
const { keys } = await import('../../queries');
const { anyHideSending } = await import('../../budget/hideSending');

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

// Marks a category hidden holding what it holds, as data hidden before Hide became the one way (owner, 21 December 2026).
let captured: (categoryId: string) => void = () => { throw new Error('No budget yet.'); };
const legacyHide = { hideHoldingMoney: (budgetId: string, hide: (categoryId: string) => void) => { if (budgetId === FIXTURE_BUDGET_ID) captured = hide; } };
// The fixtures make a budget when it is first reached, which hands over its hide.
const hideHolding = (categoryId: string) => { void home(); captured(categoryId); };
beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true, onBudgetNotFound: reportBudgetGone, ...legacyHide }); });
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
    expect(item('Set Needs').getAttribute('title')).toBe('Credit card payment fills itself from card spending, so it takes no Needed amount.');
    expect(item('Move money').getAttribute('aria-disabled')).toBeNull();
  });

  it('Hide (H) hides a category whose month is zero at once, and says where to show it again', async () => {
    const spare = await home().createCategory({ groupId: 'living', name: 'Spare' });
    const hideSpy = vi.spyOn(home(), 'hideCategory');
    const update = vi.spyOn(home(), 'updateCategory');
    open();
    fireEvent.contextMenu(await rowOf('Spare'), { clientX: 10, clientY: 10 });
    fireEvent.keyDown(document.activeElement as Element, { key: 'h' });
    await waitFor(() => expect(hideSpy).toHaveBeenCalledWith('2026-12', spare.id, 'month', 'now'));
    await waitFor(() => expect(toast()).toBe('Spare hidden. Show it from Hidden (1).'));
    await waitFor(async () => expect(within(await categories()).queryByText('Spare', { selector: 'td.name, td.name *' })).toBeNull());
    expect(update).not.toHaveBeenCalled();
    expect(screen.queryByRole('dialog')).toBeNull();
  });
});

// Owner, 4 December 2026 (mockups/hidden.html): hiding is one write that clears the category out from the month on screen
// (its Available and every later month's allocation back to Unallocated) and hides it; an overspent one is covered first; a
// hidden category has no row on the page and is shown again from Hidden.
describe('Hide on a category that holds money', () => {
  // Every hide a test sent has answered by its end: none is left on its way for the next.
  afterEach(async () => { await waitFor(() => expect(anyHideSending()).toBe(false)); });
  const ask = () => screen.getByRole('dialog', { name: /^Hide / });
  // The month on screen is today's month, so the figures are read from the invented server for it, never written in.
  const thisMonth = () => toIsoMonth(today());
  const figure = async (id: string) => must(findCategory((await home().getBudget(thisMonth(), 'month', 'now')).groups, id)).figures.availableCents;
  async function hide(name: string) {
    fireEvent.contextMenu(await rowOf(name), { clientX: 10, clientY: 10 });
    fireEvent.keyDown(document.activeElement as Element, { key: 'h' });
    return ask();
  }
  const go = (box: HTMLElement) => within(box).getByRole('button', { name: 'Return to Unallocated, then hide' });
  const gone = async (name: string) => waitFor(async () => expect(within(await categories()).queryByText(name, { selector: 'td.name, td.name *' })).toBeNull());

  it('asks first, in the server’s figure for the month on screen, and sends nothing until asked', async () => {
    const hideSpy = vi.spyOn(home(), 'hideCategory');
    const update = vi.spyOn(home(), 'updateCategory');
    open('list', thisMonth());
    const holds = await figure('fuel');
    expect(holds).toBeGreaterThan(0);
    const box = await hide('Fuel');
    expect(screen.getByRole('dialog', { name: 'Hide Fuel' })).toBe(box);
    expect(within(box).getByText(`Fuel holds ${formatMoney(holds)}.`)).toBeTruthy();
    expect(within(box).queryByText(/later months/)).toBeNull();
    expect(document.activeElement).toBe(go(box));
    expect(screen.queryByRole('menu')).toBeNull();
    expect(hideSpy).not.toHaveBeenCalled();
    expect(update).not.toHaveBeenCalled();
  });

  it('names what later months hold, from the server, and asks even when this month holds nothing', async () => {
    server.api = createFixtureApi({ signedIn: true, laterAllocations: [
      { budgetId: FIXTURE_BUDGET_ID, categoryId: 'fuel', month: '2027-01', cents: 30000 },
      { budgetId: FIXTURE_BUDGET_ID, categoryId: 'fuel', month: '2027-02', cents: 30000 },
      { budgetId: FIXTURE_BUDGET_ID, categoryId: 'phones', month: '2027-03', cents: 5000 },
    ] });
    open('list', thisMonth());
    const box = await hide('Fuel');
    expect(within(box).getByText("Later months' $600.00 goes back to Unallocated too.")).toBeTruthy();
    fireEvent.click(within(box).getByRole('button', { name: 'Cancel' }));
    expect(await figure('phones')).toBe(0);
    const next = await hide('Phones');
    expect(within(next).getByText('Phones holds nothing this month.')).toBeTruthy();
    expect(within(next).getByText("Later months' $50.00 goes back to Unallocated too.")).toBeTruthy();
    fireEvent.click(go(next), { detail: 1 });
    await waitFor(() => expect(toast()).toBe('Returned $0.00 and $50.00 from later months to Unallocated. Phones hidden. Show it from Hidden (1).'));
  });

  it('asks when later months hold allocations that add up to zero, saying they are cleared too', async () => {
    server.api = createFixtureApi({ signedIn: true, laterAllocations: [
      { budgetId: FIXTURE_BUDGET_ID, categoryId: 'phones', month: '2027-01', cents: 30000 },
      { budgetId: FIXTURE_BUDGET_ID, categoryId: 'phones', month: '2027-02', cents: -30000 },
    ] });
    const hideSpy = vi.spyOn(home(), 'hideCategory');
    open('list', thisMonth());
    expect(await figure('phones')).toBe(0);
    const box = await hide('Phones');
    expect(within(box).getByText('Phones holds nothing this month.')).toBeTruthy();
    expect(within(box).getByText('It has allocations in later months; they are cleared too.')).toBeTruthy();
    expect(hideSpy).not.toHaveBeenCalled();
  });

  it('words later allocations below zero as money taken from Unallocated, in the question and the toast', async () => {
    server.api = createFixtureApi({ signedIn: true, laterAllocations: [{ budgetId: FIXTURE_BUDGET_ID, categoryId: 'phones', month: '2027-01', cents: -500 }] });
    open('list', thisMonth());
    const box = await hide('Phones');
    expect(within(box).getByText('Its later months take $5.00 from Unallocated when cleared.')).toBeTruthy();
    fireEvent.click(go(box), { detail: 1 });
    await waitFor(() => expect(toast()).toBe('Clearing later months took $5.00 from Unallocated. Phones hidden. Show it from Hidden (1).'));
  });

  it('the press sends one hide to the month on screen, says what it returned, and the row leaves the page for Hidden, which takes the focus', async () => {
    const holds = await figure('fuel');
    const hideSpy = vi.spyOn(home(), 'hideCategory');
    const update = vi.spyOn(home(), 'updateCategory');
    const move = vi.spyOn(home(), 'moveMoney');
    open('list', thisMonth());
    fireEvent.click(go(await hide('Fuel')), { detail: 1 });
    await waitFor(() => expect(toast()).toBe(`Returned ${formatMoney(holds)} to Unallocated. Fuel hidden. Show it from Hidden (1).`));
    expect(hideSpy).toHaveBeenCalledTimes(1);
    expect(hideSpy).toHaveBeenCalledWith(thisMonth(), 'fuel', 'month', 'now');
    expect(update).not.toHaveBeenCalled();
    expect(move).not.toHaveBeenCalled();
    await gone('Fuel');
    expect(screen.queryByRole('dialog', { name: /^Hide / })).toBeNull();
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Hidden (1)' })));
  });

  it('Undo puts the money back and leaves the category hidden', async () => {
    const holds = await figure('fuel');
    open('list', thisMonth());
    fireEvent.click(go(await hide('Fuel')), { detail: 1 });
    await gone('Fuel');
    const undo = screen.getByRole('button', { name: 'Undo' });
    await waitFor(() => expect(undo.title).toMatch(/^Undo returned Fuel to Unallocated from /));
    fireEvent.click(undo);
    await waitFor(async () => expect(await figure('fuel')).toBe(holds));
    expect(findCategory((await home().getBudget(thisMonth(), 'month', 'now')).groups, 'fuel')?.isHidden).toBe(true);
    expect(within(await categories()).queryByText('Fuel', { selector: 'td.name, td.name *' })).toBeNull();
  });

  it('Cancel and Escape send nothing and put the focus back on the row', async () => {
    const hideSpy = vi.spyOn(home(), 'hideCategory');
    open('list', thisMonth());
    let box = await hide('Fuel');
    fireEvent.click(within(box).getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(await rowOf('Fuel'));
    box = await hide('Fuel');
    expect(fireEvent.keyDown(go(box), { key: 'Escape' })).toBe(false);
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(await rowOf('Fuel'));
    expect(hideSpy).not.toHaveBeenCalled();
  });

  it('the second click of a double click and a held Enter send nothing more', async () => {
    const hideSpy = vi.spyOn(home(), 'hideCategory');
    open('list', thisMonth());
    const button = go(await hide('Fuel'));
    expect(fireEvent.keyDown(button, { key: 'Enter', repeat: true })).toBe(false);
    fireEvent.click(button, { detail: 2 });
    expect(hideSpy).not.toHaveBeenCalled();
    fireEvent.click(button, { detail: 1 });
    fireEvent.click(button, { detail: 1 });
    await gone('Fuel');
    expect(hideSpy).toHaveBeenCalledTimes(1);
  });

  it('a refused hide hides nothing, and the box shows the server’s words', async () => {
    vi.spyOn(home(), 'hideCategory').mockRejectedValue(new ApiError(409, 'Someone else changed this month. Try again.'));
    open('list', thisMonth());
    const box = await hide('Fuel');
    fireEvent.click(go(box), { detail: 1 });
    expect((await within(box).findByRole('alert')).textContent).toBe('Someone else changed this month. Try again.');
    expect(findCategory((await home().getBudget(thisMonth(), 'month', 'now')).groups, 'fuel')?.isHidden).toBe(false);
  });

  // A refusal's words belong to the question they answer: whatever drops that question drops them with it, so they never
  // show under another category's question.
  async function refusedInFuel() {
    vi.spyOn(home(), 'hideCategory').mockRejectedValueOnce(new ApiError(409, 'Someone else changed this month. Try again.'));
    const box = await hide('Fuel');
    fireEvent.click(go(box), { detail: 1 });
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

  it('Hide does nothing on a row whose hide is on its way, and a refusal for its dropped question is a toast, never words in another question', async () => {
    const h = home();
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const hideSpy = vi.spyOn(h, 'hideCategory').mockImplementationOnce(async () => { await held; throw new ApiError(409, 'Someone else changed this month. Try again.'); });
    open('list', thisMonth());
    try {
      fireEvent.click(go(await hide('Fuel')), { detail: 1 });
      await waitFor(() => expect(hideSpy).toHaveBeenCalledTimes(1));
      // Opening the row menu drops the question; Hide on Fuel then does nothing while its hide is on its way.
      fireEvent.contextMenu(await rowOf('Fuel'), { clientX: 10, clientY: 10 });
      fireEvent.keyDown(document.activeElement as Element, { key: 'h' });
      expect(screen.queryByRole('dialog', { name: /^Hide / })).toBeNull();
      await waitFor(() => expect(toast()).toBe('Fuel is still being hidden.'));
      await hide('Utilities');
    } finally {
      release();
    }
    await waitFor(() => expect(toast()).toBe('Someone else changed this month. Try again.'));
    noWords();
    expect(hideSpy).toHaveBeenCalledTimes(1);
  });

  /** Holds the next hide until `release`; then lets it through to the invented server. */
  function holdHide() {
    const h = home();
    const original = h.hideCategory.bind(h);
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const spy = vi.spyOn(h, 'hideCategory').mockImplementationOnce(async (...args) => { await held; return original(...args); });
    return { spy, release: () => release() };
  }

  it('a click elsewhere waits for a sent hide; the box reads busy until the row is hidden', async () => {
    const { release } = holdHide();
    open('list', thisMonth());
    const box = await hide('Fuel');
    const button = go(box);
    fireEvent.click(button, { detail: 1 });
    try {
      await waitFor(() => expect(button.getAttribute('aria-disabled')).toBe('true'));
      fireEvent.mouseDown(document.body);
      expect(screen.getByRole('dialog', { name: 'Hide Fuel' })).toBe(box);
    } finally {
      release();
    }
    await gone('Fuel');
    await waitFor(() => expect(screen.queryByRole('dialog', { name: /^Hide / })).toBeNull());
  });

  for (const how of ['Escape', 'Cancel'] as const) {
    it(`${how} closes the box while a sent hide is on its way, saying so; Undo stops waiting, and the hide still completes`, async () => {
      const { spy, release } = holdHide();
      open('list', thisMonth());
      const box = await hide('Fuel');
      const button = go(box);
      fireEvent.click(button, { detail: 1 });
      try {
        await waitFor(() => expect(spy).toHaveBeenCalledTimes(1));
        await waitFor(() => expect(screen.getByRole('button', { name: 'Undo' }).title).toBe('Answer the question first'));
        if (how === 'Escape') expect(fireEvent.keyDown(button, { key: 'Escape' })).toBe(false);
        else fireEvent.click(within(box).getByRole('button', { name: 'Cancel' }));
        await waitFor(() => expect(screen.queryByRole('dialog', { name: /^Hide / })).toBeNull());
        expect(toast()).toBe('Fuel is still being hidden.');
        await waitFor(() => expect(screen.getByRole('button', { name: 'Undo' }).title).not.toBe('Answer the question first'));
      } finally {
        release();
      }
      await waitFor(() => expect(toast()).toMatch(/^Returned \$[\d,.]+ to Unallocated\. Fuel hidden\./));
      expect(spy).toHaveBeenCalledTimes(1);
    });
  }

  it('a hide on its way from the Categories window stops Hide on that row of the budget page', async () => {
    const { spy, release } = holdHide();
    open('list', thisMonth());
    fireEvent.click(await screen.findByRole('button', { name: 'Household: budget menu' }));
    fireEvent.click(screen.getByRole('button', { name: 'Categories' }));
    const win = await screen.findByRole('dialog', { name: 'Categories' });
    // Hide is in the window's row menu, under the row's ⋯ (owner, 21 December 2026).
    fireEvent.click(await within(win).findByRole('button', { name: 'More for Household' }));
    fireEvent.click(within(screen.getByRole('menu', { name: 'Actions for Household' })).getByRole('menuitem', { name: 'Hide' }));
    const goWin = await within(win).findByRole('button', { name: 'Return to Unallocated, then hide' });
    fireEvent.click(goWin, { detail: 1 });
    try {
      await waitFor(() => expect(goWin.getAttribute('aria-disabled')).toBe('true'));
      fireEvent.click(within(win).getByRole('button', { name: 'Done' }));
      await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Categories' })).toBeNull());
      fireEvent.contextMenu(await rowOf('Household'), { clientX: 10, clientY: 10 });
      fireEvent.keyDown(document.activeElement as Element, { key: 'h' });
      expect(screen.queryByRole('dialog', { name: /^Hide / })).toBeNull();
      await waitFor(() => expect(toast()).toBe('Household is still being hidden.'));
    } finally {
      release();
    }
    await waitFor(() => expect(toast()).toMatch(/Household hidden$/));
    expect(spy).toHaveBeenCalledTimes(1);
  });

  it('a newer read that changes what the box offers never pulls the focus back from where the person put it', async () => {
    const qc = open('list', thisMonth());
    await hide('Fuel');
    const groceries = await rowOf('Groceries');
    groceries.focus();
    // Elsewhere Fuel becomes overspent; the page reads the month again.
    const f = must(findCategory((await home().getBudget(thisMonth(), 'month', 'now')).groups, 'fuel')).figures;
    await home().setAllocation(thisMonth(), 'fuel', f.allocatedCents - f.availableCents - 1000);
    await act(async () => { await qc.invalidateQueries({ queryKey: keys.budgetAll(FIXTURE_BUDGET_ID) }); });
    expect(await within(ask()).findByRole('button', { name: 'Cover overspending' })).toBeTruthy();
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(document.activeElement).toBe(await rowOf('Groceries'));
  });

  it('when a refused hide’s newer read turns the question overspent, the focus moves to what the box now offers', async () => {
    open('list', thisMonth());
    const box = await hide('Fuel');
    const f = must(findCategory((await home().getBudget(thisMonth(), 'month', 'now')).groups, 'fuel')).figures;
    await home().setAllocation(thisMonth(), 'fuel', f.allocatedCents - f.availableCents - 1000);
    fireEvent.click(go(box), { detail: 1 });
    const cover = await within(ask()).findByRole('button', { name: 'Cover overspending' });
    await waitFor(() => expect(document.activeElement).toBe(cover));
    expect(within(ask()).getByRole('alert').textContent).toBe('Fuel is overspent by $10.00. Cover it first.');
  });

  it('when a newer read leaves nothing to return, the box goes by itself with the focus back on the row, and nothing is hidden', async () => {
    const qc = open('list', thisMonth());
    await hide('Fuel');
    const f = must(findCategory((await home().getBudget(thisMonth(), 'month', 'now')).groups, 'fuel')).figures;
    await home().setAllocation(thisMonth(), 'fuel', f.allocatedCents - f.availableCents);
    await act(async () => { await qc.invalidateQueries({ queryKey: keys.budgetAll(FIXTURE_BUDGET_ID) }); });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: /^Hide / })).toBeNull());
    await waitFor(async () => expect(document.activeElement).toBe(await rowOf('Fuel')));
    expect(findCategory((await home().getBudget(thisMonth(), 'month', 'now')).groups, 'fuel')?.isHidden).toBe(false);
  });

  it('a refusal arriving after its question was taken away shows as a toast', async () => {
    const h = home();
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    vi.spyOn(h, 'hideCategory').mockImplementation(async () => { await held; throw new ApiError(409, 'Someone else changed this month. Try again.'); });
    open('list', thisMonth());
    fireEvent.click(go(await hide('Fuel')), { detail: 1 });
    try {
      // A sent hide's box waits for a click elsewhere; opening another row's menu takes the question away.
      fireEvent.contextMenu(await rowOf('Groceries'), { clientX: 10, clientY: 10 });
      await waitFor(() => expect(screen.queryByRole('dialog', { name: /^Hide / })).toBeNull());
    } finally {
      release();
    }
    await waitFor(() => expect(toast()).toBe('Someone else changed this month. Try again.'));
  });

  it('an overspent category is not hidden: Hide says to cover it first and offers the Cover box', async () => {
    const hideSpy = vi.spyOn(home(), 'hideCategory');
    open('list', thisMonth());
    const over = await figure('eating');
    expect(over).toBeLessThan(0);
    const box = await hide('Eating out');
    expect(within(box).getByText(`Eating out is overspent by ${formatMoney(-over)}. Cover it first.`)).toBeTruthy();
    expect(within(box).queryByRole('button', { name: 'Return to Unallocated, then hide' })).toBeNull();
    fireEvent.click(within(box).getByRole('button', { name: 'Cover overspending' }));
    expect(await screen.findByRole('dialog', { name: 'Cover' })).toBeTruthy();
    expect(screen.queryByRole('dialog', { name: /^Hide / })).toBeNull();
    expect(hideSpy).not.toHaveBeenCalled();
  });

  it('a category holding line items is judged by them: while one holds money, hide each line item first', async () => {
    const hideSpy = vi.spyOn(home(), 'hideCategory');
    open('list', thisMonth());
    const box = await hide('Utilities');
    expect(within(box).getByText('Utilities has line items holding money. Hide each line item first.')).toBeTruthy();
    fireEvent.click(within(box).getByRole('button', { name: 'Cancel' }));
    expect(hideSpy).not.toHaveBeenCalled();
  });

  it('a payment category goes straight to the server, which answers as before, and nothing changes', async () => {
    open('list', thisMonth());
    fireEvent.contextMenu(await rowOf('Credit card payment'), { clientX: 10, clientY: 10 });
    fireEvent.keyDown(document.activeElement as Element, { key: 'h' });
    await waitFor(() => expect(toast()).toBe('Credit card payment is the payment category of Credit card. Close the account to hide it.'));
    expect(await rowOf('Credit card payment')).toBeTruthy();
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
});

// Owner, 4 December 2026 (mockups/hidden.html): on the selected row the name opens a small panel to rename it, hide it or
// open Categories.
describe('the name panel', () => {
  afterEach(async () => { await waitFor(() => expect(anyHideSending()).toBe(false)); });
  const panel = () => screen.getByRole('dialog', { name: /^(?!Hide )/ });
  const nameBox = () => screen.getByRole('textbox', { name: 'Name' }) as HTMLInputElement;
  async function openPanel(name: string) {
    fireEvent.click(await rowOf(name));
    const button = await waitFor(async () => must((await rowOf(name)).querySelector<HTMLElement>('button.nm')));
    fireEvent.click(button);
    return button;
  }

  it('only the selected row’s name is a button, and it opens the panel with the name selected', async () => {
    open();
    const fuel = await rowOf('Fuel');
    expect(fuel.querySelector('button.nm')).toBeNull();
    const button = await openPanel('Fuel');
    expect(button.getAttribute('aria-haspopup')).toBe('dialog');
    expect(button.getAttribute('aria-expanded')).toBe('true');
    expect(panel().classList.contains('name-box')).toBe(true);
    expect(document.activeElement).toBe(nameBox());
    expect([nameBox().selectionStart, nameBox().selectionEnd]).toEqual([0, 'Fuel'.length]);
    expect(within(panel()).getByRole('button', { name: 'OK' })).toBeTruthy();
    expect(within(panel()).getByRole('button', { name: 'Hide' })).toBeTruthy();
    expect(within(panel()).getByText('Edit categories…')).toBeTruthy();
    expect((await rowOf('Groceries')).querySelector('button.nm')).toBeNull();
  });

  it('Enter saves a rename and closes the panel, with the focus back on the name', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    open();
    await openPanel('Fuel');
    fireEvent.change(nameBox(), { target: { value: 'Petrol' } });
    fireEvent.keyDown(nameBox(), { key: 'Enter' });
    await waitFor(() => expect(update).toHaveBeenCalledWith('fuel', { name: 'Petrol' }));
    await waitFor(() => expect(screen.queryByRole('textbox', { name: 'Name' })).toBeNull());
    await waitFor(async () => expect(document.activeElement).toBe((await rowOf('Petrol')).querySelector('button.nm')));
  });

  it('OK saves a rename; a refusal stays under the box, which stays open with what was typed', async () => {
    open();
    await openPanel('Groceries');
    fireEvent.change(nameBox(), { target: { value: 'Fuel' } });
    fireEvent.click(within(panel()).getByRole('button', { name: 'OK' }));
    const alert = await within(panel()).findByRole('alert');
    expect(alert.textContent).toBe('There is already a category called Fuel (in Living). Names are used once.');
    expect(nameBox().getAttribute('aria-invalid')).toBe('true');
    expect(nameBox().value).toBe('Fuel');
  });

  it('Escape and Cancel close it, saving nothing, with the focus back on the name; a click elsewhere closes it too', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    open();
    let button = await openPanel('Fuel');
    fireEvent.change(nameBox(), { target: { value: 'Petrol' } });
    expect(fireEvent.keyDown(nameBox(), { key: 'Escape' })).toBe(false);
    expect(screen.queryByRole('textbox', { name: 'Name' })).toBeNull();
    await waitFor(async () => expect(document.activeElement).toBe((await rowOf('Fuel')).querySelector('button.nm')));
    button = must((await rowOf('Fuel')).querySelector<HTMLElement>('button.nm'));
    fireEvent.click(button);
    fireEvent.click(within(panel()).getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('textbox', { name: 'Name' })).toBeNull();
    fireEvent.click(button);
    expect(nameBox()).toBeTruthy();
    fireEvent.mouseDown(document.body);
    expect(screen.queryByRole('textbox', { name: 'Name' })).toBeNull();
    expect(update).not.toHaveBeenCalled();
  });

  it('Hide saves a typed name first, then asks; Cancel goes back to the panel with Hide in focus', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    open();
    await openPanel('Fuel');
    fireEvent.change(nameBox(), { target: { value: 'Petrol' } });
    fireEvent.click(within(panel()).getByRole('button', { name: 'Hide' }), { detail: 1 });
    await waitFor(() => expect(update).toHaveBeenCalledWith('fuel', { name: 'Petrol' }));
    const box = await screen.findByRole('dialog', { name: 'Hide Petrol' });
    fireEvent.click(within(box).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(nameBox().value).toBe('Petrol'));
    expect(document.activeElement).toBe(within(panel()).getByRole('button', { name: 'Hide' }));
  });

  it('Hide after a typed name, on a category holding nothing, hides it under its new name', async () => {
    const spare = await home().createCategory({ groupId: 'living', name: 'Spare' });
    const hideSpy = vi.spyOn(home(), 'hideCategory');
    open();
    await openPanel('Spare');
    fireEvent.change(nameBox(), { target: { value: 'Odds and ends' } });
    fireEvent.click(within(panel()).getByRole('button', { name: 'Hide' }), { detail: 1 });
    await waitFor(() => expect(toast()).toBe('Odds and ends hidden. Show it from Hidden (1).'));
    expect(hideSpy).toHaveBeenCalledWith('2026-12', spare.id, 'month', 'now');
    expect(findCategory((await home().getBudget('2026-12', 'month', 'now')).groups, spare.id)?.name).toBe('Odds and ends');
  });

  it('a refused name stops Hide there', async () => {
    const hideSpy = vi.spyOn(home(), 'hideCategory');
    open();
    await openPanel('Groceries');
    fireEvent.change(nameBox(), { target: { value: 'Fuel' } });
    fireEvent.click(within(panel()).getByRole('button', { name: 'Hide' }), { detail: 1 });
    expect((await within(panel()).findByRole('alert')).textContent).toBe('There is already a category called Fuel (in Living). Names are used once.');
    expect(screen.queryByRole('dialog', { name: /^Hide / })).toBeNull();
    expect(hideSpy).not.toHaveBeenCalled();
  });

  it('Hide on a category holding nothing hides it at once, and its row leaves the page', async () => {
    await home().createCategory({ groupId: 'living', name: 'Spare' });
    const hideSpy = vi.spyOn(home(), 'hideCategory');
    open();
    await openPanel('Spare');
    fireEvent.click(within(panel()).getByRole('button', { name: 'Hide' }), { detail: 1 });
    await waitFor(() => expect(toast()).toBe('Spare hidden. Show it from Hidden (1).'));
    expect(hideSpy).toHaveBeenCalledTimes(1);
    await waitFor(async () => expect(within(await categories()).queryByText('Spare', { selector: 'td.name, td.name *' })).toBeNull());
  });

  it('Edit categories… opens the Categories window at the category', async () => {
    open();
    await openPanel('Eating out');
    fireEvent.click(within(panel()).getByText('Edit categories…'));
    const win = await screen.findByRole('dialog', { name: 'Categories' });
    const found = await waitFor(() => must(within(win).getByText('Eating out', { selector: '.mname' }).closest('li')));
    expect(found.classList.contains('found')).toBe(true);
    expect(screen.queryByRole('textbox', { name: 'Name' })).toBeNull();
  });
});

// Owner, 4 December 2026: hidden categories have no rows; Hidden (n), under the last group, lists them and shows one again.
describe('Hidden, under the table', () => {
  const control = (n: number) => screen.findByRole('button', { name: `Hidden (${n})` });
  const list = () => screen.getByRole('dialog', { name: 'Show a hidden category' });
  const entries = () => within(list()).getAllByRole('button');

  it('is there only while something is hidden', async () => {
    open();
    await rowOf('Fuel');
    expect(screen.queryByRole('button', { name: /^Hidden \(/ })).toBeNull();
  });

  it('a hidden category has no row even while it holds money, and its group’s heading leaves it out', async () => {
    hideHolding('household');
    hideHolding('water');
    open();
    expect(await control(2)).toBeTruthy();
    const region = await categories();
    expect(within(region).queryByText('Household', { selector: 'td.name, td.name *' })).toBeNull();
    expect(await rowOf('Electricity')).toBeTruthy();
    expect(within(region).queryByText('Water', { selector: 'td.name, td.name *' })).toBeNull();
    // The group's name is the group panel's button (owner, 4 December 2026).
    const living = must(within(region).getByText('Living', { selector: 'tr.group td .gnm' }).closest('tr'));
    const read = await home().getBudget('2026-12', 'month', 'now');
    expect(living.querySelectorAll('td')[4]?.textContent).toBe(formatMoney(must(read.groups.find((g) => g.id === 'living')).totals.availableCents));
    expect(must(read.groups.find((g) => g.id === 'living')).totals.availableCents)
      .toBe(must(read.groups.find((g) => g.id === 'living')).categories.filter((c) => !c.isHidden).reduce((t, c) => t + c.figures.availableCents, 0));
  });

  it('lists hidden categories under the group each came from, a line item under its category, with Available only when not zero', async () => {
    hideHolding('household');
    hideHolding('water');
    await home().createCategory({ groupId: 'living', name: 'Spare' }).then((c) => { hideHolding(c.id); });
    open();
    fireEvent.click(await control(3));
    const heads = Array.from(list().querySelectorAll('li.mhead')).map((h) => h.textContent);
    expect(heads).toEqual(['Bills', 'Utilities', 'Living']);
    const read = (await home().getBudget('2026-12', 'month', 'now')).groups;
    const label = (id: string, name: string) => { const a = must(findCategory(read, id)).figures.availableCents; return a ? `Show ${name}, ${formatMoney(a)} available` : `Show ${name}`; };
    expect(must(findCategory(read, 'household')).figures.availableCents).not.toBe(0);
    expect(entries().map((b) => b.getAttribute('aria-label'))).toEqual([label('water', 'Water'), label('household', 'Household'), 'Show Spare']);
    expect(document.activeElement).toBe(entries()[0]);
  });

  it('choosing one shows it at once with a toast; the list stays open on the next entry and closes when none are left', async () => {
    hideHolding('household');
    hideHolding('cleaner');
    const update = vi.spyOn(home(), 'updateCategory');
    open();
    fireEvent.click(await control(2));
    fireEvent.click(must(entries()[0]), { detail: 1 });
    await waitFor(() => expect(update).toHaveBeenCalledWith('household', { isHidden: false }));
    await waitFor(() => expect(toast()).toBe('Household shown, back in Living.'));
    expect(await rowOf('Household')).toBeTruthy();
    await waitFor(() => expect(entries().map((b) => b.getAttribute('aria-label'))).toEqual([expect.stringMatching(/^Show Cleaner/)]));
    await waitFor(() => expect(document.activeElement).toBe(entries()[0]));
    fireEvent.click(must(entries()[0]), { detail: 1 });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Show a hidden category' })).toBeNull());
    expect(screen.queryByRole('button', { name: /^Hidden \(/ })).toBeNull();
    expect(await rowOf('Cleaner')).toBeTruthy();
  });

  it('the arrows, Home and End move; Escape and Tab close it with the focus back on the control; a click elsewhere closes it', async () => {
    for (const id of ['household', 'cleaner', 'gifts']) hideHolding(id);
    open();
    const button = await control(3);
    fireEvent.click(button);
    expect(document.activeElement).toBe(entries()[0]);
    fireEvent.keyDown(document.activeElement as Element, { key: 'ArrowDown' });
    expect(document.activeElement).toBe(entries()[1]);
    fireEvent.keyDown(document.activeElement as Element, { key: 'End' });
    expect(document.activeElement).toBe(entries()[2]);
    fireEvent.keyDown(document.activeElement as Element, { key: 'Home' });
    expect(document.activeElement).toBe(entries()[0]);
    for (const key of ['Escape', 'Tab']) {
      expect(fireEvent.keyDown(document.activeElement as Element, { key })).toBe(false);
      expect(screen.queryByRole('dialog', { name: 'Show a hidden category' })).toBeNull();
      expect(document.activeElement).toBe(button);
      fireEvent.click(button);
    }
    fireEvent.mouseDown(document.body);
    expect(screen.queryByRole('dialog', { name: 'Show a hidden category' })).toBeNull();
  });

  it('a held Enter on an entry shows nothing', async () => {
    hideHolding('household');
    const update = vi.spyOn(home(), 'updateCategory');
    open();
    fireEvent.click(await control(1));
    expect(fireEvent.keyDown(must(entries()[0]), { key: 'Enter', repeat: true })).toBe(false);
    expect(update).not.toHaveBeenCalled();
  });

  it('a hidden category holding money is never offered in Cover either', async () => {
    hideHolding('household');
    expect(must(findCategory((await home().getBudget('2026-12', 'month', 'now')).groups, 'household')).figures.availableCents).toBeGreaterThan(0);
    open();
    fireEvent.contextMenu(await rowOf('Eating out'), { clientX: 10, clientY: 10 });
    fireEvent.click(item('Cover overspending'));
    const cover = await screen.findByRole('dialog', { name: 'Cover' });
    const listbox = within(cover).getByRole('listbox');
    expect(within(listbox).queryByText('Household')).toBeNull();
    expect(within(listbox).getByText('Groceries')).toBeTruthy();
  });

  it('the Runway has Hidden too, under its last row, and shows one again', async () => {
    hideHolding('household');
    const update = vi.spyOn(home(), 'updateCategory');
    open('runway');
    const region = await categories();
    expect(within(region).queryByText('Household', { selector: 'td.name, td.name *' })).toBeNull();
    fireEvent.click(await within(region).findByRole('button', { name: 'Hidden (1)' }));
    fireEvent.click(must(entries()[0]), { detail: 1 });
    await waitFor(() => expect(update).toHaveBeenCalledWith('household', { isHidden: false }));
    await waitFor(() => expect(toast()).toBe('Household shown, back in Living.'));
    expect(await rowOf('Household')).toBeTruthy();
  });

  it('the Board has no Hidden control (the Categories window brings a category back there)', async () => {
    hideHolding('household');
    open('board');
    expect(await within(await categories()).findByText('Fuel')).toBeTruthy();
    expect(screen.queryByRole('button', { name: /^Hidden \(/ })).toBeNull();
  });

  it('an open move box closes when its category is hidden elsewhere and the page reads again', async () => {
    const qc = open();
    fireEvent.contextMenu(await rowOf('Fuel'), { clientX: 10, clientY: 10 });
    fireEvent.keyDown(document.activeElement as Element, { key: 'M' });
    expect(await screen.findByRole('dialog', { name: 'Move' })).toBeTruthy();
    // Another tab hides Fuel; this page reads the month again.
    hideHolding('fuel');
    await act(async () => { await qc.invalidateQueries({ queryKey: keys.budgetAll(FIXTURE_BUDGET_ID) }); });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Move' })).toBeNull());
  });

  it('an open move box on a line item closes when the category holding it is hidden elsewhere', async () => {
    const qc = open();
    fireEvent.contextMenu(await rowOf('Electricity'), { clientX: 10, clientY: 10 });
    fireEvent.keyDown(document.activeElement as Element, { key: 'M' });
    expect(await screen.findByRole('dialog', { name: /^(Move|Cover)$/ })).toBeTruthy();
    hideHolding('utilities');
    await act(async () => { await qc.invalidateQueries({ queryKey: keys.budgetAll(FIXTURE_BUDGET_ID) }); });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: /^(Move|Cover)$/ })).toBeNull());
  });

  it('a hidden category is never offered in the move box', async () => {
    hideHolding('household');
    open();
    fireEvent.contextMenu(await rowOf('Fuel'), { clientX: 10, clientY: 10 });
    fireEvent.keyDown(document.activeElement as Element, { key: 'M' });
    const box = await screen.findByRole('dialog', { name: 'Move' });
    const listbox = within(box).getByRole('listbox');
    expect(within(listbox).queryByText('Household')).toBeNull();
    expect(within(listbox).getByText('Groceries')).toBeTruthy();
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
