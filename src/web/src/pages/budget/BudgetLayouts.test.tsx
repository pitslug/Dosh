import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useParams } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import { FIXTURE_BUDGET_ID } from '../../api/fixtures';
import { budgetGroupsKey, budgetViewKey, gettingStartedKey } from '../../budgets/paths';
import { BudgetScope } from '../../budgets/scope';
import { ToastProvider } from '../../ui/Toast';
import { UndoProvider } from '../../shell/UndoProvider';
import { formatMoney } from '../../money';
import { FUND_TOOLTIP } from '../../labels';

// The page runs against the invented fixtures (December 2026), as `npm run dev:fixtures` does.
const holder = vi.hoisted(() => ({ api: null as Api | null }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const { createFixtureApi } = await import('../../api/fixtures');
  const api = createFixtureApi({ signedIn: true });
  holder.api = api;
  return { ...real, api };
});

const { BudgetPage } = await import('./BudgetPage');

/** The household budget's endpoints on the shared fixture server. */
const home = () => must(holder.api).forBudget(FIXTURE_BUDGET_ID);
const VIEW_KEY = budgetViewKey(FIXTURE_BUDGET_ID);

/** The budget page as the app mounts it: inside its budget, read from the address. */
function InBudget() {
  const { budgetId = '' } = useParams();
  return <BudgetScope.Provider value={budgetId}><BudgetPage /></BudgetScope.Provider>;
}

function open(layout: 'list' | 'runway' | 'board', extra: Record<string, string> = {}) {
  localStorage.setItem(VIEW_KEY, JSON.stringify({ scale: 'month', mode: 'now', layout, ...extra }));
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <ToastProvider><UndoProvider>
        <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget?month=2026-12`]}>
          <Routes><Route path="/b/:budgetId/budget" element={<InBudget />} /></Routes>
        </MemoryRouter>
      </UndoProvider></ToastProvider>
    </QueryClientProvider>,
  );
}

function must<T>(v: T | null | undefined): T {
  if (v === null || v === undefined) throw new Error('missing');
  return v;
}

const panel = (name: string) => screen.findByRole('complementary', { name: `About ${name}` });

/** A stand-in for matchMedia whose phone width can be switched while the page is open. */
const screenWidth = { phone: false, listeners: new Set<() => void>() };
function phone(matches: boolean) {
  screenWidth.phone = matches;
  window.matchMedia = ((query: string) => ({
    get matches() { return screenWidth.phone && query === '(max-width: 760px)'; },
    media: query, onchange: null,
    addEventListener: (_: string, fn: () => void) => { screenWidth.listeners.add(fn); },
    removeEventListener: (_: string, fn: () => void) => { screenWidth.listeners.delete(fn); },
    addListener: () => undefined, removeListener: () => undefined, dispatchEvent: () => false,
  })) as unknown as typeof window.matchMedia;
}
function turnTo(phoneWidth: boolean) {
  screenWidth.phone = phoneWidth;
  act(() => { for (const fn of screenWidth.listeners) fn(); });
}
/** The Board's Living heading, named by the group's name and total only, not by its fold button. */
const LIVING_HEADING = /^Living/;
const tilesOf = (board: HTMLElement) => Array.from(board.querySelectorAll<HTMLButtonElement>('button.tile'));

beforeEach(() => phone(false));
afterEach(() => { cleanup(); localStorage.clear(); screenWidth.listeners.clear(); });

describe('the List layout', () => {
  it('shows a row per category from the fixture month, and selecting one opens the explain panel', async () => {
    open('list');
    const table = await screen.findByRole('region', { name: 'Categories' });
    expect(within(table).getByText('Council rates')).toBeTruthy();
    expect(within(table).getByText('Electricity')).toBeTruthy();
    fireEvent.click(within(table).getByText('Council rates'));
    expect(await panel('Council rates')).toBeTruthy();
  });
});

describe('the Board layout', () => {
  it('shows a tile per top-level category, line items inside their parent tile, and the group totals', async () => {
    open('board');
    const board = await screen.findByRole('region', { name: 'Categories' });
    expect(board.className).toBe('board');
    const tiles = tilesOf(board);
    const names = tiles.map((t) => t.querySelector('span')?.textContent);
    expect(names).toEqual(expect.arrayContaining(['Utilities', 'Council rates', 'Groceries', 'Eating out', 'Home loan repayment', 'Rainy day']));
    const utilities = tiles.find((t) => t.querySelector('span')?.textContent === 'Utilities');
    expect(utilities?.className).toContain('wide');
    expect(within(must(utilities)).getByText('Electricity')).toBeTruthy();
    // Eating out is overspent: the tile takes the overspent colour.
    expect(tiles.find((t) => t.querySelector('span')?.textContent === 'Eating out')?.className).toContain('over');
    expect(within(board).getByRole('heading', { name: LIVING_HEADING }).textContent).toContain('available');
  });

  it('builds every tile from phrasing content only, since a button may not hold a list or a block', async () => {
    open('board');
    const board = await screen.findByRole('region', { name: 'Categories' });
    const tiles = tilesOf(board);
    expect(tiles.length).toBeGreaterThan(0);
    const phrasing = new Set(['SPAN', 'SMALL', 'B', 'I']);
    for (const t of tiles) {
      expect([...t.querySelectorAll('*')].map((e) => e.tagName).filter((tag) => !phrasing.has(tag)), t.textContent ?? '').toEqual([]);
    }
    // The line items are still read out with their figures, in the parent tile.
    const utilities = must(tiles.find((t) => t.querySelector('span')?.textContent === 'Utilities'));
    expect(utilities.querySelectorAll('.kids > .kid')).toHaveLength(utilities.querySelectorAll('.kid').length);
    expect(within(utilities).getByText('Electricity').parentElement?.className).toBe('kid');
  });

  it('opens the same explain panel, with funding options, when a tile is selected', async () => {
    open('board');
    const board = await screen.findByRole('region', { name: 'Categories' });
    fireEvent.click(within(board).getByText('Household'));
    const about = await panel('Household');
    expect(within(about).getByRole('button', { name: 'Fund this month: $150.00, adds $50.00' })).toBeTruthy();
    // The selected tile is marked current, not pressed: it is not a toggle.
    expect(within(board).getByText('Household').closest('button')?.getAttribute('aria-current')).toBe('true');
    expect(tilesOf(board).filter((t) => t.hasAttribute('aria-current'))).toHaveLength(1);
    expect(tilesOf(board).some((t) => t.hasAttribute('aria-pressed'))).toBe(false);
  });

  it('shows the coming-up strip as a named group, with a fortnightly pay each time it lands', async () => {
    open('board');
    const strip = await screen.findByRole('group', { name: 'Coming up in the next three weeks' });
    expect(within(strip).getAllByText('Pay, Jordan')).toHaveLength(2);
  });

  it('shows exactly the server’s coming-up list, in its order, with a Covered mark only where the server says so', async () => {
    const original = home().getBudget.bind(home());
    const getBudget = vi.spyOn(home(), 'getBudget').mockImplementation(async (m, s, mode) => ({
      ...(await original(m, s, mode)),
      comingUp: [
        { kind: 'bill', scheduledItemId: 'si-x', categoryId: 'phones', name: 'Phones', date: '2026-12-09', amountCents: -6500, covered: true },
        { kind: 'pay', scheduledItemId: 'si-y', categoryId: null, name: 'Sam', date: '2026-12-11', amountCents: 10000, covered: null },
        { kind: 'bill', scheduledItemId: 'si-z', categoryId: 'gas', name: 'Gas', date: '2026-12-22', amountCents: -16000, covered: false },
      ],
    }));
    try {
      open('board');
      const strip = await screen.findByRole('group', { name: 'Coming up in the next three weeks' });
      await waitFor(() => expect(Array.from(strip.children).map((e) => e.className)).toEqual(['out', 'in', 'out']));
      expect(Array.from(strip.querySelectorAll('b')).map((b) => b.textContent)).toEqual(['Phones', 'Pay, Sam', 'Gas']);
      expect(Array.from(strip.querySelectorAll('small')).map((b) => b.textContent)).toEqual(['Wed, 9 Dec', 'Fri, 11 Dec', 'Tue, 22 Dec']);
      expect(Array.from(strip.children).map((e) => e.querySelector('.covered')?.textContent ?? '')).toEqual(['Covered', '', '']);
      expect(strip.textContent).not.toMatch(/overdue/i);
      expect(strip.children[0]?.textContent).toContain('−$65');
    } finally {
      getBudget.mockRestore();
    }
  });

  it('holds writes while the URL has moved to a month not yet loaded, then saves to the month that arrived', async () => {
    // January's figures are held until the test lets them go, so "not yet loaded" lasts as long as the checks need,
    // however busy the machine is.
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const original = home().getBudget.bind(home());
    vi.spyOn(home(), 'getBudget').mockImplementation(async (m, s, mode) => { if (m === '2027-01') await held; return original(m, s, mode); });
    open('board');
    const spy = vi.spyOn(home(), 'fundPeriod');
    const board = await screen.findByRole('region', { name: 'Categories' });
    fireEvent.click(within(board).getByText('Household'));
    await panel('Household');
    fireEvent.click(screen.getByRole('button', { name: 'Next month' }));
    // The URL says January but December is still on screen, so the funding button is held back.
    const waiting = within(await panel('Household')).getByRole('button', { name: 'Fund this month: $150.00, adds $50.00' });
    expect(waiting.getAttribute('aria-disabled')).toBe('true');
    fireEvent.click(waiting);
    expect(spy).not.toHaveBeenCalled();
    expect(within(await panel('Household')).getByRole('heading', { name: 'December' })).toBeTruthy();
    release();
    await waitFor(() => expect(within(screen.getByRole('complementary', { name: 'About Household' })).getByRole('heading', { name: 'January' })).toBeTruthy());
    // January's own figures: 61.00 carried in against 150.00, nothing allocated yet, so it funds the 89.00 needed.
    const fund = within(await panel('Household')).getByRole('button', { name: 'Fund this month: $89.00' });
    await waitFor(() => expect(fund.getAttribute('aria-disabled')).toBeNull());
    fireEvent.click(fund);
    expect(spy).toHaveBeenCalledWith('2027-01', { categoryId: 'household', scale: 'month', to: 'needed' }, 'now');
  });

  it('sends a write to the budget named in the figures on screen, not the one in the address', async () => {
    const api = must(holder.api);
    // The address says the household; the month that arrives says it belongs to the second budget.
    const original = home().getBudget.bind(home());
    const getBudget = vi.spyOn(home(), 'getBudget').mockImplementation(async (m, s, mode) => ({ ...(await original(m, s, mode)), budgetId: 'b-trial' }));
    const toTrial = vi.spyOn(api.forBudget('b-trial'), 'setAllocation').mockResolvedValue(await original('2026-12', 'month', 'now'));
    const toHome = vi.spyOn(home(), 'setAllocation');
    try {
      open('board');
      const board = await screen.findByRole('region', { name: 'Categories' });
      fireEvent.click(within(board).getByText('Household'));
      const about = await panel('Household');
      fireEvent.click(within(about).getByText('More options'));
      fireEvent.click(within(about).getByRole('button', { name: 'Allocated last month $150.00' }));
      await waitFor(() => expect(toTrial).toHaveBeenCalledWith('2026-12', 'household', 15000, 'month', 'now'));
      expect(toHome).not.toHaveBeenCalled();
    } finally {
      getBudget.mockRestore();
      toTrial.mockRestore();
      toHome.mockRestore();
    }
  });

  it('is what a phone shows, whatever layout was chosen, with no layout switch', async () => {
    phone(true);
    open('runway');
    const board = await screen.findByRole('region', { name: 'Categories' });
    expect(board.className).toBe('board');
    expect(screen.queryByRole('group', { name: 'Layout' })).toBeNull();
    expect(screen.queryByRole('region', { name: 'Runway' })).toBeNull();
  });

  it('leaves a stored Runway choice as it was when a phone shows the Board', async () => {
    phone(true);
    open('runway');
    await screen.findByRole('region', { name: 'Categories' });
    expect(JSON.parse(localStorage.getItem(VIEW_KEY) ?? '{}')).toMatchObject({ layout: 'runway' });
  });

  it('switches layout as the window crosses the phone width, and back', async () => {
    open('runway');
    await screen.findByRole('region', { name: 'Runway' });
    turnTo(true);
    expect((await screen.findByRole('region', { name: 'Categories' })).className).toBe('board');
    expect(screen.queryByRole('group', { name: 'Layout' })).toBeNull();
    turnTo(false);
    expect(await screen.findByRole('region', { name: 'Runway' })).toBeTruthy();
    expect(screen.getByRole('group', { name: 'Layout' })).toBeTruthy();
  });
});

describe('the Runway layout', () => {
  it('always shows weeks (owner, 3 December 2026): eight from this week’s Monday, pay coming in, and a row per category', async () => {
    const getRunway = vi.spyOn(home(), 'getRunway');
    const getBudget = vi.spyOn(home(), 'getBudget');
    open('runway');
    const runway = await screen.findByRole('region', { name: 'Runway' });
    await waitFor(() => expect(within(runway).getByText('Pay coming in')).toBeTruthy());
    // The Runway asks for weeks itself; the table beside it stays the month.
    expect(getRunway.mock.calls.every(([, scale]) => scale === 'week')).toBe(true);
    expect(getBudget.mock.calls.every(([, scale]) => scale === 'month')).toBe(true);
    const heads = within(runway).getAllByRole('columnheader').map((h) => h.textContent);
    expect(heads.slice(2)).toEqual(['7 Dec', '14 DecPay: Jordan', '21 Dec', '28 DecPay: Alex, Jordan', '4 Jan', '11 JanPay: Jordan', '18 Jan', '25 JanPay: Jordan']);
    const pays = Array.from(must(within(runway).getByText('Pay coming in').closest('tr')).querySelectorAll('td.cell')).map((c) => c.textContent);
    expect(pays.slice(0, 4)).toEqual(['', '$2,450', '', '$10,350']);
    // $400 a week, one Friday a week; Groceries holds $1,167, which covers two weeks and not the third.
    const groceries = Array.from(must(within(runway).getByText('Groceries').closest('tr')).querySelectorAll('td.cell'));
    expect(groceries.map((c) => c.textContent).slice(0, 3)).toEqual(['$400', '$400', '$400']);
    expect(groceries.map((c) => c.className).slice(0, 3)).toEqual(['cell full', 'cell full', 'cell']);
    expect(within(runway).getByText(/Funded-ahead line, Thu, 21 Jan/)).toBeTruthy();
    getRunway.mockRestore();
    getBudget.mockRestore();
  });

  it('shows the server’s cells for a category with line items in Now, and adds nothing up itself', async () => {
    const api = home();
    const original = api.getRunway.bind(api);
    const getRunway = vi.spyOn(api, 'getRunway').mockImplementation(async (month, scale) => {
      const r = await original(month, scale);
      return { ...r, rows: r.rows.map((row) => row.categoryId === 'utilities'
        ? { ...row, cells: row.cells.map((c, i) => (i === 0 ? { neededCents: 1234500, funded: true, hasBill: true } : c)) } : row) };
    });
    try {
      open('runway');
      const runway = await screen.findByRole('region', { name: 'Runway' });
      await waitFor(() => expect(within(runway).getByText('Utilities')).toBeTruthy());
      await waitFor(() => expect(must(within(runway).getByText('Utilities').closest('tr')).querySelectorAll('td.cell')[0]?.textContent).toBe('$12,345'));
      const cells = must(within(runway).getByText('Utilities').closest('tr')).querySelectorAll('td.cell');
      expect(cells[0]?.className).toBe('cell full due');
      // The other columns are the server's parent cells as sent.
      const parent = must((await original('2026-12', 'week')).rows.find((r) => r.categoryId === 'utilities'));
      expect(parent.isParent).toBe(true);
      const second = must(parent.cells[1]);
      expect(cells[1]?.textContent).toBe(second.neededCents ? formatMoney(second.neededCents, true) : ' ');
    } finally {
      getRunway.mockRestore();
    }
  });

  it('shows the server’s Plan figure for a category with line items', async () => {
    open('runway', { mode: 'plan' });
    const runway = await screen.findByRole('region', { name: 'Runway' });
    // The week's Plan figure, which is what each week column shows.
    const utilities = must((await home().getBudget('2026-12', 'week', 'plan')).groups.flatMap((g) => g.categories).find((c) => c.id === 'utilities'));
    await waitFor(() => expect(must(within(runway).getByText('Utilities').closest('tr')).querySelector('td.cell')?.textContent).toBe(formatMoney(utilities.figures.planCents, true)));
  });

  it('opens the explain panel when a row is selected', async () => {
    open('runway');
    const runway = await screen.findByRole('region', { name: 'Runway' });
    await waitFor(() => expect(within(runway).getByText('Council rates')).toBeTruthy());
    fireEvent.click(within(runway).getByText('Council rates'));
    expect(await panel('Council rates')).toBeTruthy();
  });

  it('fills every column with the server’s averaged figure in Plan', async () => {
    open('runway', { mode: 'plan' });
    const runway = await screen.findByRole('region', { name: 'Runway' });
    // $400 a week averages $400 a week; the pays row is a week of the year's pay.
    await waitFor(() => expect(must(within(runway).getByText('Groceries').closest('tr')).querySelector('td.cell')?.textContent).toBe('$400'));
    expect(within(runway).getByText('Averaged amount a week. Now shows when money is needed.')).toBeTruthy();
    expect(must(within(runway).getByText('Pay coming in').closest('tr')).querySelector('td.cell')?.textContent).toBe('$3,048');
  });

  it('dims the old columns and marks the runway busy while another month loads', async () => {
    const api = home();
    const original = api.getRunway.bind(api);
    vi.spyOn(api, 'getRunway').mockImplementation((month, scale) => (month === '2027-01' ? new Promise(() => undefined) : original(month, scale)));
    open('runway');
    const runway = await screen.findByRole('region', { name: 'Runway' });
    await waitFor(() => expect(within(runway).getByText('Pay coming in')).toBeTruthy());
    expect(runway.getAttribute('aria-busy')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Next month' }));
    await waitFor(() => expect(screen.getByRole('region', { name: 'Runway' }).getAttribute('aria-busy')).toBe('true'));
    const stale = screen.getByRole('region', { name: 'Runway' });
    expect(stale.className).toContain('stale');
    // The week columns are still the ones on screen, and they are marked as such.
    expect(within(stale).getAllByRole('columnheader')[2]?.textContent).toBe('7 Dec');
  });

  it('draws an uncovered bill before the funded-ahead line as a gap and one after it as later', async () => {
    open('runway');
    const runway = await screen.findByRole('region', { name: 'Runway' });
    await waitFor(() => expect(within(runway).getByText('Pay coming in')).toBeTruthy());
    // Funded ahead to 21 January. Electricity's $420 on 19 January is more than its $280, in the week of 18 January: a gap.
    const power = must(within(runway).getByText('Electricity').closest('tr')).querySelectorAll('td.cell');
    expect(power[6]?.className).toBe('cell due gap');
    // Insurance's second $186, on 28 January, is more than it holds after the first, in a week that starts after the line: later.
    const insurance = must(within(runway).getByText('Home and car insurance').closest('tr')).querySelectorAll('td.cell');
    expect(insurance[3]?.className).toBe('cell full due');
    expect(insurance[7]?.className).toBe('cell due later');
  });
});

describe('collapsing a category group', () => {
  const GROUPS_KEY = budgetGroupsKey(FIXTURE_BUDGET_ID);
  const fold = (name: string) => screen.findByRole('button', { name: `Hide categories in ${name}` });
  const unfold = (name: string) => screen.findByRole('button', { name: `Show categories in ${name}` });
  /** Every figure in the headline and the selected category's panel, to compare before and after. */
  const figuresOnScreen = async (about: string) =>
    [(await screen.findByRole('region', { name: 'Headline figures' })).textContent, (await panel(about)).textContent];

  it('in the List, hides a group’s categories and their line items but keeps its totals row, and shows them again', async () => {
    open('list');
    const table = await screen.findByRole('region', { name: 'Categories' });
    const bills = await fold('Bills');
    expect(bills.getAttribute('aria-expanded')).toBe('true');
    const figureCells = (row: Element) => Array.from(row.querySelectorAll('td')).slice(1).map((td) => td.textContent);
    const totals = figureCells(must(bills.closest('tr')));
    expect(totals.join('')).toContain('$');
    fireEvent.click(bills);
    expect(within(table).queryByText('Council rates')).toBeNull();
    expect(within(table).queryByText('Electricity')).toBeNull();
    // Other groups stay open, and the folded group's totals row is unchanged.
    expect(within(table).getByText('Groceries')).toBeTruthy();
    const shut = await unfold('Bills');
    expect(shut.getAttribute('aria-expanded')).toBe('false');
    expect(figureCells(must(shut.closest('tr')))).toEqual(totals);
    fireEvent.click(shut);
    expect(within(table).getByText('Council rates')).toBeTruthy();
    expect(within(table).getByText('Electricity')).toBeTruthy();
  });

  it('is remembered for the budget, and not shared with another budget', async () => {
    open('list');
    fireEvent.click(await fold('Bills'));
    await waitFor(() => expect(JSON.parse(localStorage.getItem(GROUPS_KEY) ?? '[]')).toHaveLength(1));
    expect(localStorage.getItem(budgetGroupsKey('b-trial'))).toBeNull();
    cleanup();
    open('list');
    expect(await unfold('Bills')).toBeTruthy();
    expect(within(await screen.findByRole('region', { name: 'Categories' })).queryByText('Council rates')).toBeNull();
  });

  it('ignores anything in storage that is not a list of group ids, and still folds and remembers', async () => {
    for (const junk of ['{"x":1}', '[1,"g"]', 'not json at all']) {
      localStorage.setItem(GROUPS_KEY, junk);
      open('list');
      const table = await screen.findByRole('region', { name: 'Categories' });
      // Nothing folded: every group shows its categories.
      expect(within(table).getByText('Council rates')).toBeTruthy();
      expect(within(table).queryAllByRole('button', { name: /^Show categories in / })).toHaveLength(0);
      fireEvent.click(await fold('Bills'));
      expect(within(table).queryByText('Council rates')).toBeNull();
      await waitFor(() => expect(JSON.parse(localStorage.getItem(GROUPS_KEY) ?? 'null')).toEqual(expect.arrayContaining([expect.any(String)])));
      expect((JSON.parse(localStorage.getItem(GROUPS_KEY) ?? '[]') as unknown[]).every((x) => typeof x === 'string')).toBe(true);
      cleanup();
      localStorage.clear();
    }
  });

  it('changes no figure and keeps the selected category’s explain panel, even when the group holding it is folded', async () => {
    open('list');
    const table = await screen.findByRole('region', { name: 'Categories' });
    fireEvent.click(within(table).getByText('Council rates'));
    // Once its latest spending has loaded, so the comparison is of a settled panel.
    await within(await panel('Council rates')).findByText('None yet.');
    const before = await figuresOnScreen('Council rates');
    fireEvent.click(await fold('Bills'));
    expect(within(table).queryByText('Council rates')).toBeNull();
    expect(await figuresOnScreen('Council rates')).toEqual(before);
    expect(within(await panel('Council rates')).getByRole('heading', { name: 'Council rates' })).toBeTruthy();
  });

  it('names the Fund button by its visible label, and keeps the tooltip as its description only', async () => {
    open('list');
    const button = await screen.findByRole('button', { name: 'Fund it' });
    expect(button.getAttribute('aria-label')).toBe(button.textContent);
    expect(button.title).toBe(FUND_TOOLTIP);
    expect(screen.queryByRole('button', { name: FUND_TOOLTIP })).toBeNull();
  });

  it('leaves Fund it funding every underfunded category, folded or not', async () => {
    // Held unanswered, so the shared fixture server's allocations stay as they are for the other tests.
    const fundAll = vi.spyOn(home(), 'fundUnderfunded').mockImplementation(() => new Promise(() => undefined));
    open('list');
    fireEvent.click(await fold('Living'));
    fireEvent.click(within(await screen.findByRole('region', { name: 'Headline figures' })).getByRole('button', { name: 'Fund it' }));
    // Unallocated covers only part of it, so the box asks; Enter takes From Unallocated.
    fireEvent.keyDown(within(await screen.findByRole('dialog', { name: /^Fund / })).getByRole('listbox'), { key: 'Enter' });
    await waitFor(() => expect(fundAll).toHaveBeenCalledWith('2026-12', undefined, 'month', 'now', false));
  });

  it('in the Runway, hides the group’s rows and keeps its heading', async () => {
    open('runway');
    const runway = await screen.findByRole('region', { name: 'Runway' });
    await waitFor(() => expect(within(runway).getByText('Groceries')).toBeTruthy());
    fireEvent.click(await fold('Living'));
    expect(within(runway).queryByText('Groceries')).toBeNull();
    expect(within(runway).getByText('Council rates')).toBeTruthy();
    fireEvent.click(await unfold('Living'));
    expect(within(runway).getByText('Groceries')).toBeTruthy();
  });

  it('on the Board, hides the group’s tiles and keeps its heading and total', async () => {
    open('board');
    const board = await screen.findByRole('region', { name: 'Categories' });
    const totalOf = (h: HTMLElement) => h.querySelector('h2 > span:last-child')?.textContent;
    const total = totalOf(within(board).getByRole('heading', { name: LIVING_HEADING }));
    expect(total).toContain('available');
    fireEvent.click(await fold('Living'));
    expect(within(board).queryByRole('group', { name: 'Living' })).toBeNull();
    expect(tilesOf(board).map((t) => t.querySelector('span')?.textContent)).not.toContain('Groceries');
    expect(totalOf(within(board).getByRole('heading', { name: LIVING_HEADING }))).toBe(total);
    fireEvent.click(await unfold('Living'));
    expect(within(board).getByRole('group', { name: 'Living' })).toBeTruthy();
  });

  it('is the same choice in every layout of the budget', async () => {
    open('list');
    fireEvent.click(await fold('Bills'));
    fireEvent.click(within(await screen.findByRole('group', { name: 'Layout' })).getByRole('button', { name: 'Board' }));
    const board = await screen.findByRole('region', { name: 'Categories' });
    await waitFor(() => expect(board.className).toBe('board'));
    expect(await unfold('Bills')).toBeTruthy();
    expect(tilesOf(board).map((t) => t.querySelector('span')?.textContent)).not.toContain('Council rates');
  });
});

describe('editing categories', () => {
  it('is not offered on the budget page: no Edit categories button in any layout, nor on a phone', async () => {
    for (const layout of ['list', 'runway', 'board'] as const) {
      open(layout);
      await screen.findByRole('region', { name: layout === 'runway' ? 'Runway' : 'Categories' });
      expect(screen.queryByRole('button', { name: /categories$/i })).toBeNull();
      expect(screen.queryByText('Edit categories')).toBeNull();
      cleanup();
    }
    phone(true);
    open('list');
    expect((await screen.findByRole('region', { name: 'Categories' })).className).toBe('board');
    expect(screen.queryByText('Edit categories')).toBeNull();
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  /** The budget page of `budgetId` in a layout, as the app mounts it. */
  const show = (budgetId: string, layout: 'list' | 'runway' | 'board') => {
    localStorage.setItem(budgetViewKey(budgetId), JSON.stringify({ scale: 'month', mode: 'now', layout }));
    // With Getting started hidden: while it shows, it says this instead (SPEC 4.38).
    localStorage.setItem(gettingStartedKey(budgetId), 'hidden');
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <ToastProvider><UndoProvider>
          <MemoryRouter initialEntries={[`/b/${budgetId}/budget`]}>
            <Routes><Route path="/b/:budgetId/budget" element={<InBudget />} /></Routes>
          </MemoryRouter>
        </UndoProvider></ToastProvider>
      </QueryClientProvider>,
    );
  };
  /** In each layout, and on a phone: the note says `note`, and `link` opens the Categories window over the page (no address). */
  const inEveryLayout = async (budgetId: string, note: RegExp, link: string, notSaid: RegExp[]) => {
    const check = async () => {
      const opener = await screen.findByRole('button', { name: link });
      expect(opener.getAttribute('aria-haspopup')).toBe('dialog');
      expect(screen.getByText(note)).toBeTruthy();
      for (const words of notSaid) expect(screen.queryByText(words)).toBeNull();
      expect(screen.queryByRole('link', { name: link })).toBeNull();
      cleanup();
    };
    for (const layout of ['list', 'runway', 'board'] as const) { show(budgetId, layout); await check(); }
    phone(true);
    show(budgetId, 'list');
    await check();
    phone(false);
  };
  // No groups and groups with no categories say the same words; the opener tells them apart.
  const NOTHING = /^No categories yet\.$/;
  const NO_CATEGORIES = NOTHING;
  const ALL_HIDDEN = /^Every category is hidden\./;

  it('with no groups at all, says nothing is set up and offers Add groups and categories, in every layout and on a phone', async () => {
    const fresh = await must(holder.api).createBudget('Nothing in it yet');
    await inEveryLayout(fresh.id, NOTHING, 'Add groups and categories', [ALL_HIDDEN]);
  });

  it('with groups but no categories, says to add categories and offers Add categories, in every layout and on a phone', async () => {
    const fresh = await must(holder.api).createBudget('Groups only');
    await must(holder.api).forBudget(fresh.id).createCategoryGroup({ name: 'Bills' });
    await inEveryLayout(fresh.id, NO_CATEGORIES, 'Add categories', [ALL_HIDDEN]);
  });

  it('with categories that are all hidden, says so and offers Show them in Categories, in every layout and on a phone', async () => {
    const fresh = await must(holder.api).createBudget('All hidden');
    const b = must(holder.api).forBudget(fresh.id);
    const g = await b.createCategoryGroup({ name: 'Living' });
    const c = await b.createCategory({ groupId: g.id, name: 'Groceries' });
    await b.updateCategory(c.id, { isHidden: true });
    await inEveryLayout(fresh.id, ALL_HIDDEN, 'Show them in Categories', [NOTHING, NO_CATEGORIES]);
  });
});

describe('the layout switch', () => {
  it('moves between the three layouts and remembers the choice', async () => {
    open('list');
    const sw = await screen.findByRole('group', { name: 'Layout' });
    expect(within(sw).getAllByRole('button').map((b) => b.textContent)).toEqual(['List', 'Runway', 'Board']);
    fireEvent.click(within(sw).getByRole('button', { name: 'Board' }));
    expect((await screen.findByRole('region', { name: 'Categories' })).className).toBe('board');
    expect(JSON.parse(localStorage.getItem(VIEW_KEY) ?? '{}')).toMatchObject({ layout: 'board' });
  });
});

describe('the explain panel’s priority line', () => {
  it('names Critical and Flexible with what they mean behind the i, and says nothing for Important, the default', async () => {
    open('list');
    const table = await screen.findByRole('region', { name: 'Categories' });
    fireEvent.click(within(table).getByText('Home and car insurance'));
    const critical = await panel('Home and car insurance');
    expect(critical.querySelector('.prioline')?.textContent).toBe('CriticalFunded first when money is short.');
    const tip = within(critical).getByRole('button', { name: 'About priority' });
    expect(document.getElementById(tip.getAttribute('aria-controls') ?? '')?.hidden).toBe(true);
    fireEvent.click(tip);
    expect(document.getElementById(tip.getAttribute('aria-controls') ?? '')?.hidden).toBe(false);

    fireEvent.click(within(table).getByText('Council rates'));
    const important = await panel('Council rates');
    expect(important.querySelector('.prioline')).toBeNull();
    expect(within(important).queryByRole('button', { name: 'About priority' })).toBeNull();
  });
});
