import { afterEach, beforeEach, describe, expect, it, onTestFinished, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../api/api';
import type { Account, Budget } from '../api/types';

// The whole app, as a person who may only view the household (docs/SPEC.md 4.39), against the invented server.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../api', async (importOriginal) => (await import('../testApi')).servedApi(importOriginal, server));

const { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } = await import('../api/fixtures');
const { reportBudgetGone } = await import('../api/budgetGone');
const { reportBudgetViewOnly } = await import('../api/budgetViewOnly');
const { ApiError } = await import('../api/api');
const { App } = await import('../App');
const { keys } = await import('../queries');

const HOME = `/b/${FIXTURE_BUDGET_ID}`;
const WORDS = 'You can only view this budget.';
type Give = (budgetId: string, access: 'view' | 'edit' | null) => void;

/** Every call on a budget that is not a read (SPEC 4.39), whatever the server would answer, is a write here. */
const READ = /^(list|get|search)|^(categoryTransactions|categoryMoves|startLoanSimulation|runLoanSimulation|readLoanAtBank)$/;
let writes: string[] = [];
let give: Give = () => undefined;
/** Holds GET /budgets until released; a test that uses it releases it in a `finally`. */
let holdBudgets: Promise<void> | null = null;
let budgetsFail = false;
let budgetReads = 0;
let patchAccounts: (a: Account[]) => Account[] = (a) => a;

function serve(viewer: 'admin' | 'member' | 'viewer') {
  const real = createFixtureApi({ signedIn: true, viewer, onBudgetNotFound: reportBudgetGone, onBudgetViewOnly: reportBudgetViewOnly, giveAccess: (g) => { give = g; } });
  const made = new Map<string, BudgetApi>();
  server.api = {
    ...real,
    listBudgets: async () => {
      budgetReads++;
      if (budgetsFail) throw new ApiError(500, 'The server answered 500.');
      const list = await real.listBudgets();
      if (holdBudgets) await holdBudgets;
      return list;
    },
    forBudget: (id: string) => {
      const known = made.get(id);
      if (known) return known;
      const b = real.forBudget(id);
      const watched = Object.fromEntries(Object.entries(b).map(([name, call]) => [name, typeof call !== 'function' ? call : (...args: unknown[]) => {
        if (!READ.test(name)) writes.push(name);
        const answer = (call as (...a: unknown[]) => Promise<unknown>)(...args);
        return name === 'listAccounts' ? answer.then((a) => patchAccounts(a as Account[])) : answer;
      }])) as unknown as BudgetApi;
      made.set(id, watched);
      return watched;
    },
  };
}

function Where() {
  const { pathname, search } = useLocation();
  return <output data-testid="where">{pathname + search}</output>;
}
const where = () => screen.getByTestId('where').textContent;

let qc: QueryClient;
function open(url: string) {
  qc = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000 } } });
  render(<QueryClientProvider client={qc}><MemoryRouter initialEntries={[url]}><App /><Where /></MemoryRouter></QueryClientProvider>);
}
/** Every read has landed, so what is on screen is what stays. */
const settled = () => waitFor(() => { expect(qc.getQueryCache().getAll().length).toBeGreaterThan(3); expect(qc.isFetching()).toBe(0); });

beforeEach(() => {
  sessionStorage.clear();
  writes = []; holdBudgets = null; budgetsFail = false; budgetReads = 0; patchAccounts = (a) => a;
  // No quiet reading ahead: it would go on after the page has settled.
  vi.stubGlobal('requestIdleCallback', () => 0);
  serve('viewer');
});
afterEach(() => { cleanup(); localStorage.clear(); vi.unstubAllGlobals(); });

const CONTROL = 'a[href], button, input, select, textarea, summary, [tabindex="0"], [role="menuitem"], [role="option"]';
const nameOf = (el: Element): string => {
  const by = el.getAttribute('aria-labelledby');
  const label = el.getAttribute('aria-label') ?? (by ? by.split(' ').map((id) => document.getElementById(id)?.textContent ?? '').join(' ') : null)
    ?? (el.matches('select') ? (el as HTMLSelectElement).labels?.[0]?.firstChild?.textContent : (el as HTMLInputElement).labels?.[0]?.textContent);
  return (label || el.textContent || '').replace(/\s+/g, ' ').trim();
};
/** What a control is, for the lists below: what repeats for every account, category or column is named once. */
function kindOf(el: Element): string {
  if (el.matches('.acct a')) return el.closest('.acct.all') ? 'All accounts' : 'an account';
  if (el.matches('.grp')) return 'an account group';
  if (el.matches('tr.row')) return 'a category row';
  if (el.matches('.tile')) return 'a category tile';
  if (el.matches('ul.mini a')) return 'a latest transaction';
  if (el.matches('.twist')) return 'a fold';
  if (el.matches('.seg button')) return `${nameOf(el.closest('.seg') as Element)}: ${nameOf(el)}`;
  if (el.matches('th [role="separator"]')) return 'a column handle';
  if (el.matches('.makes button:not(.infotip)')) return 'a line of the whole budget';
  if (el.matches('[role="tab"]')) return 'a report';
  if (el.closest('#report') && !el.matches('.infotip')) return 'a part of the report';
  return nameOf(el);
}
/** Every control offered under the top bar, once each, in order of name. */
const offered = () => [...new Set([...document.querySelectorAll(CONTROL)].filter((el) => !el.closest('header.nav')).map(kindOf))].sort();
const sorted = (...lists: string[][]) => [...new Set(lists.flat())].sort();

const PANEL = ['All accounts', 'an account', 'an account group', 'Resize the accounts panel', 'Report a problem or idea'];
const HEADLINE = ['About days of cash', 'About weeks counted', 'Dec 2026December 2026', 'Previous month', 'Next month',
  'Layout: List', 'Layout: Runway', 'Layout: Board', 'Mode: Now', 'Mode: Plan'];
const WHOLE = ['a line of the whole budget', 'About these figures', 'Resize the category panel'];
const CATEGORY = ['‹ Whole budget', 'a latest transaction', 'Resize the category panel'];
const REGISTER = ['Search', 'Filter', 'a column handle'];
const REPORT = ['a report', 'Dates', 'Accounts: All▾'];

const PAGES: { name: string; url: string; layout?: string; ready: () => Promise<unknown>; offers: string[] }[] = [
  { name: 'the budget page, List', url: `${HOME}/budget`, ready: () => screen.findByRole('region', { name: 'Categories' }),
    offers: sorted(PANEL, HEADLINE, WHOLE, ['a category row', 'a fold']) },
  { name: 'the budget page with a category chosen', url: `${HOME}/budget`, ready: async () => { fireEvent.click(await screen.findByRole('row', { name: /^Groceries/ })); await screen.findByRole('complementary', { name: 'About Groceries' }); },
    offers: sorted(PANEL, HEADLINE, CATEGORY, ['a category row', 'a fold']) },
  { name: 'the budget page, Runway', url: `${HOME}/budget`, layout: 'Runway', ready: () => screen.findByRole('row', { name: /^Pay/ }),
    offers: sorted(PANEL, HEADLINE, WHOLE, ['a category row', 'a fold']) },
  { name: 'the budget page, Board', url: `${HOME}/budget`, layout: 'Board', ready: () => waitFor(() => expect(document.querySelector('.tile')).not.toBeNull()),
    offers: sorted(PANEL, HEADLINE, WHOLE, ['a category tile', 'a fold']) },
  { name: 'a cash account', url: `${HOME}/accounts/everyday`, ready: () => screen.findByRole('heading', { name: 'Everyday' }), offers: sorted(PANEL, REGISTER) },
  { name: 'a loan', url: `${HOME}/accounts/mortgage`, ready: () => screen.findByRole('heading', { name: 'Home loan' }),
    offers: sorted(PANEL, REGISTER, ['Loan details', 'Simulate']) },
  { name: 'All accounts', url: `${HOME}/accounts/all`, ready: () => screen.findByRole('heading', { name: 'All accounts' }),
    offers: sorted(PANEL, ['a column handle', 'Search', 'Category', 'Payee', 'Account', 'From', 'To', 'Clear', 'Hide transfers',
      'Dates: This month', 'Dates: Last month', 'Dates: This year', 'Dates: All']) },
  { name: 'a tracking account', url: `${HOME}/accounts/home`, ready: () => screen.findByRole('heading', { name: 'Home, valuation' }),
    offers: sorted(PANEL, ['About growth a year']) },
  { name: 'Net worth', url: `${HOME}/reports/net-worth`, ready: () => screen.findByRole('cell', { name: 'Net worth' }), offers: sorted(PANEL, REPORT, ['a fold', 'About assets and debts']) },
  { name: 'Spending', url: `${HOME}/reports/spending`, ready: () => screen.findByRole('group', { name: 'Spending by' }),
    offers: sorted(PANEL, REPORT, ['a part of the report', 'About shares', 'Spending by: By category', 'Spending by: By payee']) },
];

const KEYS = ['Enter', ' ', 'a', 'c', 'd', 'e', 'g', 'm', 'n', 'r', 's', 'Delete', 'ContextMenu', 'Home', 'End', 'ArrowDown', 'ArrowUp', 'Escape'];
const CHORDS = [{ key: 'F10', shiftKey: true }, { key: 'z', ctrlKey: true }, { key: 'y', ctrlKey: true }, { key: 'z', ctrlKey: true, shiftKey: true }, { key: 'Enter', ctrlKey: true }];

/** Clicks an element twice, then right-clicks it: the browser keeps its own menu. */
function worry(el: Element) {
  fireEvent.click(el, { detail: 1 });
  fireEvent.click(el, { detail: 2 });
  expect(fireEvent.contextMenu(el), `the browser's own menu on ${el.textContent ?? ''}`).toBe(true);
}
function press(on: Element) {
  for (const key of KEYS) {
    const left = fireEvent.keyDown(on, { key, code: key });
    // A key that would change something is the browser's own.
    if (!['End', 'ArrowDown', 'ArrowUp', 'Escape'].includes(key)) expect(left, key).toBe(true);
  }
  for (const chord of CHORDS) fireEvent.keyDown(on, chord);
}

describe('a person who can only view a budget', () => {
  it.each(PAGES)('is offered on $name exactly what reads, and no click, right-click or key there sends a write', async ({ url, layout, ready, offers }) => {
    open(url);
    if (layout) fireEvent.click(await screen.findByRole('button', { name: layout }));
    await ready();
    await settled();
    expect(offered()).toEqual(offers);

    const rows = () => [...document.querySelectorAll('.reg tbody tr, tr.row, .tile, .trk tbody tr')];
    const onBudget = document.querySelector('tr.row, .tile') !== null;
    const SEL = 'tr.row.sel, .tile.sel';
    const chosen = document.querySelector(SEL);
    const panel = new Set<string>();
    for (const row of rows()) {
      worry(row);
      for (const el of document.querySelectorAll(`.detail :is(${CONTROL})`)) panel.add(kindOf(el));
    }
    // Every category's panel, a card's, a loan's, a parent's and the monthly buffer's among them, only reads.
    expect(document.querySelector('.detail .edit')).toBeNull();
    for (const own of ['a latest transaction', '‹ Whole budget', 'a line of the whole budget', 'About these figures']) panel.delete(own);
    expect([...panel].sort()).toEqual(onBudget ? ['About priority', 'About the monthly buffer', 'Where it comes from$203.33'] : []);
    for (const cell of document.querySelectorAll('.reg tbody td, tr.row td, .trk tbody td')) fireEvent.click(cell);
    for (const link of document.querySelectorAll('.acct a')) expect(fireEvent.contextMenu(link)).toBe(true);
    const places = [document.body, rows()[0], document.querySelector('tr.cur'), document.querySelector('.acct:not(.all) a')];
    for (const on of places) if (on) press(on);
    // Last, so no Escape has closed what a click might open; on the budget page, back to what was chosen (a click clears a chosen row).
    if (rows()[0]) worry(rows()[0] as Element);
    const now = onBudget ? document.querySelector(SEL) : null;
    if (onBudget && now !== chosen) fireEvent.click((chosen ?? now) as Element);
    await settled();
    expect(document.querySelector('[role="menu"], [role="dialog"], [role="alertdialog"], .editing, .move-box, .selbar')).toBeNull();
    expect(offered()).toEqual(offers);
    expect(writes).toEqual([]);

    // Nothing was opened out of sight either: none of it is there once the person may edit.
    give(FIXTURE_BUDGET_ID, 'edit');
    await act(() => qc.invalidateQueries({ queryKey: keys.budgets }));
    await screen.findByRole('button', { name: '+ Add account' });
    expect(document.querySelector('[role="menu"], [role="dialog"], [role="alertdialog"], .editing, .move-box, .selbar')).toBeNull();
    expect(writes).toEqual([]);
  });

  it('may try any figure in the loan simulator and open another scenario, with nothing to save and nothing asked', async () => {
    open(`${HOME}/loan-simulator`);
    fireEvent.click(await screen.findByRole('button', { name: /^Mortgage/ }));
    const rate = await screen.findByLabelText(/^Interest rate/);
    await settled();
    for (const name of ['Save', 'Save as', 'Rename', 'Delete']) expect(screen.queryByRole('button', { name })).toBeNull();
    fireEvent.change(rate, { target: { value: '7.25' } });
    expect(screen.queryByText('Not saved')).toBeNull();
    const leaving = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(leaving);
    expect(leaving.defaultPrevented).toBe(false);
    fireEvent.click(screen.getByRole('button', { name: /^Scenario/ }));
    fireEvent.click(screen.getByRole('button', { name: 'From your own figures' }));
    await waitFor(() => expect(screen.getByRole('button', { name: /^Scenario/ }).textContent).toContain('New scenario'));
    expect(screen.queryByText(/changes not saved/)).toBeNull();
    for (const name of ['Save', 'Save as', 'Rename', 'Delete']) expect(screen.queryByRole('button', { name })).toBeNull();
    expect(writes).toEqual([]);
  });

  it('reads View only beside the budget’s name on every page: plain text with no other budget, otherwise a menu of the others alone', async () => {
    open(`${HOME}/reports/net-worth`);
    await screen.findByText('View only');
    const name = document.querySelector('.budgetname') as HTMLElement;
    expect(name.closest('button')).toBeNull();
    expect(name.textContent).toBe('HouseholdView only');
    // The name is cut short beside the tag in a narrow panel.
    expect(name.title).toBe('Household');
    cleanup();

    give(FIXTURE_SECOND_BUDGET_ID, 'view');
    open(`${HOME}/budget`);
    const button = await screen.findByRole('button', { name: 'Household, view only: budget menu' });
    expect(button.title).toBe('Household');
    fireEvent.click(button);
    const menu = document.querySelector('.budgetmenu') as HTMLElement;
    expect([...menu.querySelectorAll('a, button')].map((x) => x.textContent)).toEqual(['Trying things out']);
  });

  it('has every control back in another budget they can edit', async () => {
    give(FIXTURE_SECOND_BUDGET_ID, 'edit');
    open(`${HOME}/budget`);
    fireEvent.click(await screen.findByRole('button', { name: 'Household, view only: budget menu' }));
    fireEvent.click(screen.getByRole('link', { name: 'Trying things out' }));
    expect(await screen.findByRole('button', { name: 'Trying things out: budget menu' })).toBeTruthy();
    expect(await screen.findByRole('button', { name: '+ Add account' })).toBeTruthy();
    expect(screen.queryByText('View only')).toBeNull();
  });

  it('goes from the budget’s settings to its budget page, and ignores ?todo=1', async () => {
    open(`${HOME}/settings`);
    await waitFor(() => expect(where()).toBe(`${HOME}/budget`));
    cleanup();
    open(`${HOME}/accounts?todo=1`);
    await waitFor(() => expect(where()).toBe(`${HOME}/accounts/everyday`));
    await settled();
    const all = document.querySelectorAll('.reg tbody tr').length;
    cleanup();
    open(`${HOME}/accounts/everyday?todo=1`);
    await screen.findByRole('heading', { name: 'Everyday' });
    await settled();
    expect(document.querySelectorAll('.reg tbody tr')).toHaveLength(all);
  });

  it('lists the hidden categories as they are, and shows none again when one is chosen', async () => {
    give(FIXTURE_SECOND_BUDGET_ID, 'view');
    open(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget`);
    const control = await screen.findByRole('button', { name: 'Hidden (1)' });
    control.focus();
    fireEvent.click(control);
    const list = screen.getByRole('dialog', { name: 'Hidden categories' });
    const entry = within(list).getByText('Gym');
    expect(entry.closest('button')).toBeNull();
    fireEvent.click(entry);
    fireEvent.keyDown(list, { key: 'Enter' });
    expect(writes).toEqual([]);
    fireEvent.keyDown(list, { key: 'Escape' });
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(control);
  });

  it('shows a row’s state as a picture with its name, says Uncategorised where a category is missing, and still moves and searches from the keyboard', async () => {
    open(`${HOME}/accounts/everyday`);
    await screen.findByRole('heading', { name: 'Everyday' });
    await settled();
    const states = [...document.querySelectorAll('.reg tbody .st')];
    expect(states.length).toBeGreaterThan(5);
    for (const s of states) {
      expect(s.getAttribute('role')).toBe('img');
      expect(['Not cleared', 'To approve', 'Cleared', 'Reconciled']).toContain(s.getAttribute('aria-label'));
    }
    expect(screen.getAllByText('Uncategorised', { selector: '.reg .nocat' }).length).toBeGreaterThan(0);
    expect(document.querySelector('.todo')).toBeNull();
    const current = () => [...document.querySelectorAll('.reg tbody tr')].findIndex((r) => r.classList.contains('cur'));
    fireEvent.keyDown(document.body, { key: 'ArrowDown' });
    const first = current();
    fireEvent.keyDown(document.body, { key: 'ArrowDown' });
    expect(current()).toBeGreaterThan(first);
    expect(fireEvent.keyDown(document.body, { key: '/' })).toBe(false);
    const search = screen.getByRole('searchbox', { name: 'Search' });
    expect(document.activeElement).toBe(search);
    fireEvent.change(search, { target: { value: 'grocer' } });
    fireEvent.keyDown(search, { key: 'Escape' });
    expect((search as HTMLInputElement).value).toBe('');
    expect(screen.getByRole('note', { name: 'Register keys' }).textContent).toBe('↑↓ move/ search');
  });

  it('shows Loan details and the rate history as facts', async () => {
    open(`${HOME}/accounts/mortgage`);
    fireEvent.click(await screen.findByRole('button', { name: 'Loan details' }));
    const details = screen.getByRole('dialog', { name: 'Home loan details' });
    expect([...details.querySelectorAll('dl > div')].map((d) => [...d.children].map((x) => x.textContent))).toEqual([
      ['Interest rate', '5.50% a year'], ['Repayment', '$3,200.00'], ['How often', 'Monthly'], ['Next repayment', '21 Dec 2026'], ['Offset account', 'Offset'],
    ]);
    expect(details.querySelectorAll('input, select')).toHaveLength(0);
    fireEvent.click(within(details).getByRole('button', { name: 'Rate history' }));
    const rates = screen.getByRole('dialog', { name: 'Home loan rate history' });
    expect(await within(rates).findByText('6.25%', { selector: 'td b' })).toBeTruthy();
    expect([...rates.querySelectorAll('button, input')].map((x) => x.textContent)).toEqual(['Done']);
    fireEvent.click(within(rates).getByRole('button', { name: 'Done' }));
    fireEvent.click(within(details).getByRole('button', { name: 'Done' }));
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('has no dot for a job to do, but keeps a stopped feed’s, with its strip and no button, and no word on editing an account', async () => {
    patchAccounts = (list) => list.map((a) => (a.id === 'bills' ? { ...a, bankFeedStopped: true } : a));
    open(`${HOME}/accounts/bills`);
    await screen.findByRole('heading', { name: 'Bills account' });
    await settled();
    expect(document.querySelectorAll('.acct .att:not(.stop)')).toHaveLength(0);
    expect(document.querySelector('.acct.on .att.stop')).not.toBeNull();
    expect(document.querySelector('.feedstop')?.textContent).toBeTruthy();
    expect(document.querySelector('.feedstop button')).toBeNull();
    expect(screen.queryByText(/Shift\+F10/)).toBeNull();
    expect(document.querySelector('.acct:not(.all) a')?.getAttribute('aria-haspopup')).toBeNull();
  });
});

describe('reading the budget list', () => {
  /** The list as read longer ago than its stale time: anything that would read it again does. */
  const age = () => act(() => { qc.setQueryData(keys.budgets, (b: Budget[] | undefined) => b, { updatedAt: Date.now() - 31_000 }); });
  const observers = () => qc.getQueryCache().find({ queryKey: keys.budgets })?.getObserversCount();

  it('is done once for the page however many rows it has, and never by choosing a category, unfolding a group or changing the layout', async () => {
    serve('member');
    open(`${HOME}/budget`);
    await screen.findByRole('button', { name: 'Undo' });
    await settled();
    expect(budgetReads).toBe(1);
    const watching = observers();
    expect(document.querySelectorAll('tr.row').length).toBeGreaterThan(10);
    age();
    for (const fold of document.querySelectorAll<HTMLElement>('tr.group .twist')) fireEvent.click(fold);
    expect(document.querySelectorAll('tr.row')).toHaveLength(0);
    expect(observers()).toBe(watching);
    for (const fold of document.querySelectorAll<HTMLElement>('tr.group .twist')) fireEvent.click(fold);
    for (const row of document.querySelectorAll('tr.row')) fireEvent.click(row);
    for (const name of ['Runway', 'Board', 'List']) fireEvent.click(screen.getByRole('button', { name }));
    await settled();
    expect(observers()).toBe(watching);
    expect(budgetReads).toBe(1);
  });

  it('is done again on a change of page once it is stale, which brings raised access with it', async () => {
    open(`${HOME}/budget`);
    await screen.findByText('View only');
    await settled();
    fireEvent.click(screen.getByRole('link', { name: 'Everyday' }));
    await screen.findByRole('heading', { name: 'Everyday' });
    await settled();
    expect(budgetReads).toBe(1);
    give(FIXTURE_BUDGET_ID, 'edit');
    age();
    fireEvent.click(screen.getByRole('link', { name: 'Offset' }));
    expect(await screen.findByRole('button', { name: 'Add transaction' })).toBeTruthy();
    expect(budgetReads).toBe(2);
    expect(document.getElementById('toast')?.textContent).toBe('');
  });
});

describe('before the budget list answers', () => {
  it('draws no control that changes the budget, says nothing of View only and goes nowhere; then an editor has everything', async () => {
    serve('member');
    let release: () => void = () => undefined;
    holdBudgets = new Promise((r) => { release = r; });
    try {
      open(`${HOME}/accounts/everyday`);
      await waitFor(() => expect(document.querySelectorAll('.reg tbody tr').length).toBeGreaterThan(5));
      for (const name of ['Add transaction', 'Reconcile', 'Import', 'Undo', '+ Add account']) expect(screen.queryByRole('button', { name })).toBeNull();
      expect(document.querySelectorAll('.reg tbody input, .reg tbody button, .reg tbody select')).toHaveLength(0);
      expect(document.querySelector('.pen')).toBeNull();
      fireEvent.keyDown(document.body, { key: 'n' });
      expect(document.querySelector('.editing')).toBeNull();
      expect(screen.queryByText('View only')).toBeNull();
      expect(screen.queryByRole('alert')).toBeNull();
    } finally { release(); }
    expect(await screen.findByRole('button', { name: 'Add transaction' })).toBeTruthy();
    expect(document.querySelectorAll('.reg tbody input[type=checkbox]').length).toBeGreaterThan(5);
  });

  it('stays on the budget’s settings until it knows, and keeps ?todo=1 for an editor', async () => {
    serve('member');
    let release: () => void = () => undefined;
    holdBudgets = new Promise((r) => { release = r; });
    try {
      open(`${HOME}/settings`);
      await waitFor(() => expect(qc.getQueryData(keys.accounts(FIXTURE_BUDGET_ID))).toBeTruthy());
      expect(where()).toBe(`${HOME}/settings`);
    } finally { release(); }
    expect(await screen.findByRole('heading', { name: 'Budget settings' })).toBeTruthy();
    cleanup();
    open(`${HOME}/accounts?todo=1`);
    expect(await screen.findByRole('button', { name: 'Show all transactions' })).toBeTruthy();
    expect(where()).toMatch(/\?todo=1$/);
  });

  it('says so when the list cannot be read, and Try again gives an editor their controls', async () => {
    serve('member');
    budgetsFail = true;
    open(`${HOME}/budget`);
    const said = await screen.findByRole('alert');
    expect(said.textContent).toContain('Your budgets could not be read, so nothing can be changed here.');
    await screen.findByRole('region', { name: 'Categories' });
    expect(screen.queryByText('View only')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Undo' })).toBeNull();
    // A read still failing would be the one Try again joins.
    await settled();
    budgetsFail = false;
    fireEvent.click(within(await screen.findByRole('alert')).getByRole('button', { name: 'Try again' }));
    expect(await screen.findByRole('button', { name: 'Undo' })).toBeTruthy();
    expect(screen.queryByRole('alert')).toBeNull();
  });
});

describe('access reduced while a page is open', () => {
  const toasted = () => document.getElementById('toast')?.textContent;
  const listed = () => qc.getQueryData<Budget[]>(keys.budgets)?.find((b) => b.id === FIXTURE_BUDGET_ID)?.canEdit;
  beforeEach(() => serve('member'));

  it('says the server’s words, closes the edit row and turns the register view only, with the focus on the account’s name', async () => {
    open(`${HOME}/accounts/everyday`);
    await screen.findByRole('button', { name: 'Add transaction' });
    await settled();
    const whole = [...document.querySelectorAll('.reg tbody tr')].find((r) => r.querySelector('.rowedit') && !r.querySelector('.catpick') && !r.matches('.fresh'));
    fireEvent.click(whole?.querySelector('.rowedit') as HTMLElement);
    const note = await screen.findByLabelText(/^Note, /);
    act(() => note.focus());
    fireEvent.change(note, { target: { value: 'changed' } });
    give(FIXTURE_BUDGET_ID, 'view');
    fireEvent.keyDown(note, { key: 'Enter', ctrlKey: true });
    await waitFor(() => expect(document.querySelector('.editing')).toBeNull());
    expect(toasted()).toBe(WORDS);
    expect(listed()).toBe(false);
    expect(screen.getByText('View only')).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Add transaction' })).toBeNull();
    expect(document.activeElement).toBe(screen.getByRole('heading', { name: 'Everyday' }));
    // Given back, the row that was open does not come back with it.
    give(FIXTURE_BUDGET_ID, 'edit');
    await act(() => qc.invalidateQueries({ queryKey: keys.budgets }));
    expect(await screen.findByRole('button', { name: 'Add transaction' })).toBeTruthy();
    expect(document.querySelector('.editing')).toBeNull();
  });

  it('closes a window, and the account dialog over it', async () => {
    open(`${HOME}/budget`);
    await screen.findByRole('region', { name: 'Categories' });
    fireEvent.click(await screen.findByRole('button', { name: 'Household: budget menu' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Accounts' }));
    const edit = (await within(screen.getByRole('dialog', { name: 'Accounts' })).findAllByRole('button', { name: /^Edit/ }))[0] as HTMLElement;
    act(() => edit.focus());
    fireEvent.click(edit);
    const name = await screen.findByLabelText('Name');
    fireEvent.change(name, { target: { value: 'Everyday two' } });
    give(FIXTURE_BUDGET_ID, 'view');
    fireEvent.submit(name.closest('form') as HTMLFormElement);
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(toasted()).toBe(WORDS);
    expect(document.activeElement).toBe(document.querySelector('.mline .mpick'));
  });

  it('closes the Categories window mid-drag, leaving no menu, drag or held key behind', async () => {
    // jsdom has no layout: every row (.mrow) is 30 px tall, one under another, and any other box spans the rows inside it.
    const rects = vi.spyOn(Element.prototype, 'getBoundingClientRect').mockImplementation(function (this: Element) {
      const rect = (top: number, bottom: number) => ({ top, bottom, left: 0, right: 600, width: 600, height: bottom - top, x: 0, y: top, toJSON: () => ({}) }) as DOMRect;
      if (this.classList.contains('winbody')) return rect(0, 100000);
      const rows = [...document.querySelectorAll('.win .mrow')];
      const at = (el: Element) => 100 + rows.indexOf(el) * 30;
      if (rows.includes(this)) return rect(at(this), at(this) + 30);
      const inside = rows.filter((r) => this.contains(r));
      return inside.length ? rect(at(inside[0] as Element), at(inside[inside.length - 1] as Element) + 30) : rect(0, 0);
    });
    onTestFinished(() => rects.mockRestore());
    // jsdom has no PointerEvent: pointer events are mouse events of the pointer types.
    const pointer = (target: EventTarget, type: string, clientY: number) =>
      fireEvent(target as Element, new MouseEvent(type, { bubbles: true, cancelable: true, clientX: 60, clientY, button: 0, buttons: type === 'pointermove' ? 1 : 0 }));
    open(`${HOME}/budget`);
    await screen.findByRole('region', { name: 'Categories' });
    fireEvent.click(await screen.findByRole('button', { name: 'Household: budget menu' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Categories' }));
    const win = await screen.findByRole('dialog', { name: 'Categories' });
    await within(win).findByRole('button', { name: 'More for Fuel' });
    const row = (name: string) => [...win.querySelectorAll<HTMLElement>('li.mrow')].find((li) => li.querySelector('.mname')?.textContent === name) as HTMLElement;
    const from = row('Fuel').getBoundingClientRect().top + 10, to = row('Groceries').getBoundingClientRect().top + 2;
    pointer(row('Fuel').querySelector(':scope > .grip') as Element, 'pointerdown', from);
    pointer(document, 'pointermove', from + 8);
    pointer(document, 'pointermove', to);
    expect(document.body.classList.contains('cw-dragging')).toBe(true);
    expect(document.querySelector('.cw-dropline')).toBeTruthy();
    writes = [];
    give(FIXTURE_BUDGET_ID, 'view');
    await act(() => qc.invalidateQueries({ queryKey: keys.budgets }));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Categories' })).toBeNull());
    expect(screen.queryByRole('menu')).toBeNull();
    expect(document.querySelector('.grip, .cw-dropline, .cw-dragghost')).toBeNull();
    expect(document.body.classList.contains('cw-dragging')).toBe(false);
    // The drag ended with the window: a release sends nothing, and Escape is no longer swallowed.
    pointer(document, 'pointerup', to);
    expect(fireEvent.keyDown(document.body, { key: 'Escape' })).toBe(true);
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(writes).toEqual([]);
  });

  it('closes the move box on the budget page, and takes Undo away', async () => {
    open(`${HOME}/budget`);
    fireEvent.click((await screen.findAllByRole('button', { name: /^Move money out of Fuel/ }))[0] as HTMLElement);
    // One move saved, so there is a step to undo.
    const first = await screen.findByRole('dialog', { name: 'Move' });
    fireEvent.change(within(first).getByLabelText('Amount'), { target: { value: '1' } });
    fireEvent.click(within(first).getByRole('button', { name: 'Move' }));
    await waitFor(() => expect(screen.getByRole('button', { name: 'Undo' }).getAttribute('aria-disabled')).toBe('false'));
    fireEvent.click((await screen.findAllByRole('button', { name: /^Move money out of Fuel/ }))[0] as HTMLElement);
    const box = await screen.findByRole('dialog', { name: 'Move' });
    fireEvent.change(within(box).getByLabelText('Amount'), { target: { value: '1' } });
    give(FIXTURE_BUDGET_ID, 'view');
    fireEvent.click(within(box).getByRole('button', { name: 'Move' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(toasted()).toBe(WORDS);
    expect(screen.queryByRole('button', { name: 'Undo' })).toBeNull();
    expect(screen.queryByRole('button', { name: /^Move money/ })).toBeNull();
    await settled();
    fireEvent.keyDown(document.body, { key: 'z', ctrlKey: true });
    expect(writes).toEqual(['moveMoney', 'moveMoney']);
  });

  it('keeps the figures being tried in the loan simulator, and closes its question', async () => {
    open(`${HOME}/loan-simulator`);
    fireEvent.click(await screen.findByRole('button', { name: /^Mortgage/ }));
    fireEvent.change(await screen.findByLabelText(/^Interest rate/), { target: { value: '7.25' } });
    fireEvent.click(await screen.findByRole('button', { name: 'Save as' }));
    give(FIXTURE_BUDGET_ID, 'view');
    fireEvent.click(within(screen.getByRole('group', { name: 'Save as a new scenario' })).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.queryByRole('group', { name: 'Save as a new scenario' })).toBeNull());
    expect(toasted()).toBe(WORDS);
    expect((screen.getByLabelText(/^Interest rate/) as HTMLInputElement).value).toBe('7.25');
    expect(screen.queryByRole('button', { name: 'Save as' })).toBeNull();
  });

  it('says the words once when a read of the list, not a refusal, finds it, and draws view only', async () => {
    open(`${HOME}/accounts/everyday`);
    fireEvent.click(await screen.findByRole('button', { name: 'Add transaction' }));
    await waitFor(() => expect(document.querySelector('.editing')).not.toBeNull());
    give(FIXTURE_BUDGET_ID, 'view');
    await act(() => qc.invalidateQueries({ queryKey: keys.budgets }));
    await waitFor(() => expect(document.querySelector('.editing')).toBeNull());
    expect(toasted()).toBe(WORDS);
    expect(writes).toEqual([]);
  });
});
