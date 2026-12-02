import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';
import type { AllAccountsList, AllAccountsQuery } from '../../api/types';

// All accounts (owner, 2 December 2026; mockups/all-accounts.html): the whole app against the invented server, fresh for
// each test. Every list read and every write is recorded; `answer` may change what the list read answers.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');
const { SEARCH_PAUSE_MS } = await import('./AllAccountsPage');

interface Call { method: string; args: unknown[] }
let calls: Call[] = [];
const RECORDED = new Set(['listAllTransactions', 'createTransaction', 'updateTransaction', 'bulkTransactions']);
let answer: (q: AllAccountsQuery, real: (q: AllAccountsQuery) => Promise<AllAccountsList>) => Promise<AllAccountsList> = (q, real) => real(q);

function recording(api: Api): Api {
  return new Proxy(api, {
    get(target, key: string) {
      const value = (target as unknown as Record<string, unknown>)[key];
      if (key !== 'forBudget' || typeof value !== 'function') return value;
      return (budgetId: string) => {
        const scoped = (value as (id: string) => BudgetApi).call(target, budgetId);
        return new Proxy(scoped, {
          get(t, k: string) {
            const fn = (t as unknown as Record<string, unknown>)[k];
            if (!RECORDED.has(k) || typeof fn !== 'function') return fn;
            return (...args: unknown[]) => {
              calls.push({ method: k, args });
              if (k === 'listAllTransactions') return answer(args[0] as AllAccountsQuery, (q) => (fn as (q: AllAccountsQuery) => Promise<AllAccountsList>).call(t, q));
              return (fn as (...a: unknown[]) => unknown).apply(t, args);
            };
          },
        });
      };
    },
  });
}

let location = '';
function Probe() { const l = useLocation(); location = l.pathname + l.search; return null; }

function open(search = '') {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/accounts/all${search}`]}>
        <App />
        <Probe />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

let unrecorded: Api;
beforeEach(() => {
  sessionStorage.clear(); calls = []; answer = (q, real) => real(q);
  unrecorded = createFixtureApi({ signedIn: true }); server.api = recording(unrecorded);
});
afterEach(() => { cleanup(); localStorage.clear(); });

const lists = () => calls.filter((c) => c.method === 'listAllTransactions').map((c) => c.args[0] as AllAccountsQuery);
const lastList = () => lists().at(-1);
const writes = (method: string) => calls.filter((c) => c.method === method);
const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } });
/** Every answer a box's list offers (its labels), opening the list if it is closed. */
const listOf = (input: HTMLElement) => {
  if (input.getAttribute('aria-expanded') !== 'true') fireEvent.focus(input);
  const list = document.getElementById(input.getAttribute('aria-controls') ?? '');
  return [...(list?.querySelectorAll('[role="option"]') ?? [])].map((o) => o.getAttribute('data-label') ?? '');
};
/** Chooses an answer in a box's list by its label. */
const choose = (input: HTMLElement, label: string) => {
  if (input.getAttribute('aria-expanded') !== 'true') fireEvent.focus(input);
  const list = document.getElementById(input.getAttribute('aria-controls') ?? '');
  const option = [...(list?.querySelectorAll<HTMLElement>('[role="option"]') ?? [])].find((o) => o.getAttribute('data-label') === label);
  if (!option) throw new Error(`no answer ${label} in ${listOf(input).join(', ')}`);
  fireEvent.click(option);
};
const filterBar = () => screen.getByRole('group', { name: 'Filter transactions' });
const rowsShown = () => [...document.querySelectorAll<HTMLTableRowElement>('.reg tbody tr')].filter((r) => r.querySelector('input[type=checkbox]'));
const rowOf = (name: RegExp, n = 0) => (screen.getAllByRole('checkbox', { name })[n] as HTMLElement).closest('tr') as HTMLTableRowElement;
const countLine = () => screen.getByText(/transactions? ·/, { selector: '.countline' }).textContent;

describe('All accounts', () => {
  it('lists rows from several accounts, with an Account column after Date and no running total', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    const head = [...document.querySelectorAll('.reg thead th')].map((th) => th.textContent?.replace(/\s+/g, ' ').trim());
    expect(head.slice(1, 8)).toEqual(['Date', 'Account', 'Payee', 'Category', 'Note', 'Out', 'In']);
    expect(document.querySelector('.reg table')?.classList.contains('allacc')).toBe(true);
    expect(head).not.toContain('Running total');
    const accounts = new Set(rowsShown().map((r) => r.cells[2]?.textContent));
    expect([...accounts]).toEqual(expect.arrayContaining(['Everyday', 'Credit card']));
    expect(lastList()).toEqual({ offset: 0 });
  });

  it('sends a category chosen in the filter bar and shows the server’s count and totals, adding nothing up', async () => {
    answer = async (q, real) => ({ ...(await real(q)), totalCount: 987, outCents: 123456, inCents: 7800 });
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    const category = within(filterBar()).getByRole('combobox', { name: 'Category' });
    expect(listOf(category).slice(0, 4)).toEqual(['No category', 'Needs attention', 'Unallocated', 'Bills: Utilities: Electricity']);
    choose(category, 'Living: Household');
    await waitFor(() => expect(lastList()).toEqual({ category: 'household', offset: 0 }));
    await waitFor(() => expect(countLine()).toBe('987 transactions · $1,234.56 out · $78.00 in'));
    choose(within(filterBar()).getByRole('combobox', { name: 'Category' }), 'Unallocated');
    await waitFor(() => expect(lastList()).toEqual({ category: 'income', offset: 0 }));
    choose(within(filterBar()).getByRole('combobox', { name: 'Category' }), 'No category');
    await waitFor(() => expect(lastList()).toEqual({ category: 'none', offset: 0 }));
  });

  it('sends the account, payee and date filters, and Clear filters takes them all away', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    choose(within(filterBar()).getByRole('combobox', { name: 'Account' }), 'Credit card');
    await waitFor(() => expect(lastList()).toEqual({ accountId: 'card', offset: 0 }));
    const payee = within(filterBar()).getByRole('combobox', { name: 'Payee' });
    await waitFor(() => expect(listOf(payee)).toContain('Bayside Aquatic Centre'));
    choose(payee, 'Bayside Aquatic Centre');
    await waitFor(() => expect(lastList()?.payeeId).toBeTruthy());
    fireEvent.click(within(filterBar()).getByRole('button', { name: 'Last month' }));
    await waitFor(() => expect(lastList()).toMatchObject({ accountId: 'card', from: '2026-11-01', to: '2026-11-30' }));
    expect(within(filterBar()).getByRole('button', { name: 'Last month' }).getAttribute('aria-pressed')).toBe('true');
    fireEvent.click(within(filterBar()).getByRole('button', { name: 'Clear filters' }));
    await waitFor(() => expect(lastList()).toEqual({ offset: 0 }));
  });

  it('sends the search once typing pauses', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    const before = lists().length;
    const search = screen.getByRole('searchbox', { name: 'Search' });
    type(search, 'aq');
    type(search, 'aquatic');
    await waitFor(() => expect(lastList()).toEqual({ search: 'aquatic', offset: 0 }));
    expect(lists().slice(before).filter((q) => q.search === 'aq')).toEqual([]);
  });

  it('keeps its filters in the address, so a reload opens with them', async () => {
    open('?category=none&accountId=card');
    await waitFor(() => expect(lastList()).toEqual({ category: 'none', accountId: 'card', offset: 0 }));
    await waitFor(() => expect((within(filterBar()).getByRole('combobox', { name: 'Account' }) as HTMLInputElement).value).toBe('Credit card'));
    expect((within(filterBar()).getByRole('combobox', { name: 'Category' }) as HTMLInputElement).value).toBe('No category');
    choose(within(filterBar()).getByRole('combobox', { name: 'Account' }), 'Everyday');
    await waitFor(() => expect(location).toBe(`/b/${FIXTURE_BUDGET_ID}/accounts/all?category=none&accountId=everyday`));
  });

  it('hides transfers between accounts when ticked, sending transfers=hide and showing the server’s totals', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    answer = async (q, real) => ({ ...(await real(q)), totalCount: q.transfers === 'hide' ? 41 : 0, outCents: 500, inCents: 0 });
    const tick = within(filterBar()).getByRole('checkbox', { name: 'Hide transfers between accounts' });
    expect((tick as HTMLInputElement).checked).toBe(false);
    fireEvent.click(tick);
    await waitFor(() => expect(lastList()).toEqual({ transfers: 'hide', offset: 0 }));
    await waitFor(() => expect(countLine()).toBe('41 transactions · $5.00 out · $0.00 in'));
    expect(location).toContain('transfers=hide');
    fireEvent.click(within(filterBar()).getByRole('button', { name: 'Clear filters' }));
    await waitFor(() => expect((within(filterBar()).getByRole('checkbox', { name: 'Hide transfers between accounts' }) as HTMLInputElement).checked).toBe(false));
  });

  it('Show only these asks for attention=true and unticks Hide transfers, since the banner counts ignore every filter', async () => {
    open('?transfers=hide&category=household');
    await waitFor(() => expect(lastList()).toEqual({ category: 'household', transfers: 'hide', offset: 0 }));
    fireEvent.click(await screen.findByRole('button', { name: 'Show only these' }));
    await waitFor(() => expect(lastList()).toEqual({ attention: true, offset: 0 }));
    expect((within(filterBar()).getByRole('checkbox', { name: 'Hide transfers between accounts' }) as HTMLInputElement).checked).toBe(false);
    expect(location).toBe(`/b/${FIXTURE_BUDGET_ID}/accounts/all?attention=true`);
  });

  it('never asks for the next page while a write’s refresh is running, and asks once it ends', async () => {
    let held: Promise<void> | null = null, release = () => {};
    answer = async (q, real) => { if (held && q.offset === 0) { const h = held; held = null; await h; } return real({ ...q, limit: 4 }); };
    open();
    await waitFor(() => expect(rowsShown()).toHaveLength(4));
    const scroll = document.querySelector('.reg .scroll') as HTMLElement;
    Object.defineProperty(scroll, 'scrollHeight', { configurable: true, value: 1000 });
    Object.defineProperty(scroll, 'clientHeight', { configurable: true, value: 400 });
    scroll.scrollTop = 500;
    fireEvent.scroll(scroll);
    await waitFor(() => expect(rowsShown()).toHaveLength(8));
    // The scroll stays near the end; the next page loads only once the list is no longer being read.
    held = new Promise<void>((r) => { release = r; });
    const before = lists().length;
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Southern Mobile/ }));
    choose(screen.getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    await waitFor(() => expect(lists().slice(before).some((q) => q.offset === 0)).toBe(true));
    fireEvent.scroll(scroll);
    await new Promise((r) => setTimeout(r, 100));
    expect(lists().slice(before).some((q) => q.offset === 8)).toBe(false);
    await act(async () => { release(); });
    await waitFor(() => expect(rowOf(/^Select Southern Mobile/).cells[4]?.textContent).toBe('Living: Groceries'));
    await waitFor(() => expect(lists().some((q) => q.offset === 8)).toBe(true));
    await waitFor(() => expect(rowsShown()).toHaveLength(12));
    expect(rowOf(/^Select Southern Mobile/).cells[4]?.textContent).toBe('Living: Groceries');
  });

  it('keeps every key typed in the search, even one typed while its own last search is still reaching the address', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    const search = screen.getByRole('searchbox', { name: 'Search' }) as HTMLInputElement;
    const realSetTimeout = window.setTimeout;
    let once = true;
    const spy = vi.spyOn(window, 'setTimeout').mockImplementation(((fn: (...a: unknown[]) => void, ms?: number, ...rest: unknown[]) => realSetTimeout(() => {
      fn(...rest);
      // The debounce has just written "ab" to the address; "c" is typed before the page has drawn it.
      if (ms === SEARCH_PAUSE_MS && once) { once = false; fireEvent.change(search, { target: { value: 'abc' } }); }
    }, ms)) as typeof window.setTimeout);
    try {
      type(search, 'ab');
      await waitFor(() => expect(once).toBe(false));
      await waitFor(() => expect(lastList()).toEqual({ search: 'abc', offset: 0 }));
      expect(search.value).toBe('abc');
    } finally { spy.mockRestore(); }
  });

  it('G acts on the current row alone when it is not one of the ticked rows', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Pier Fish and Chips/ }));
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Corner Fruit Shop/ }));
    fireEvent.click(rowOf(/^Select Coastline Fuel/).cells[1] as HTMLElement);
    fireEvent.keyDown(window, { key: 'g' });
    expect(await screen.findByRole('combobox', { name: /^Category, Coastline Fuel/ })).toBeTruthy();
    expect(document.activeElement?.getAttribute('aria-label')).not.toBe('Change the category of the selected transactions');
  });

  it('G on a ticked current row goes to the selection bar’s Category box when several are ticked', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Coastline Fuel/ }));
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Pier Fish and Chips/ }));
    fireEvent.keyDown(window, { key: 'g' });
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toBe('Change the category of the selected transactions'));
  });

  it('shows the server’s words for a filter it does not know above the list, and the filter as applied, with its clear button', async () => {
    open('?accountId=nowhere');
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toBe('There is no account with id nowhere.');
    expect(alert.compareDocumentPosition(document.querySelector('.reg table') as Node) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    const box = within(filterBar()).getByRole('combobox', { name: 'Account' }) as HTMLInputElement;
    await waitFor(() => expect(box.value).toBe('Not in this budget'));
    fireEvent.click(within(filterBar()).getByRole('button', { name: 'Clear the account filter' }));
    await waitFor(() => expect(lastList()).toEqual({ offset: 0 }));
    await waitFor(() => expect(screen.queryByRole('alert')).toBeNull());
  });

  it('loads the next page as the list nears its end, keeping the rows already shown', async () => {
    answer = (q, real) => real({ ...q, limit: 4 });
    open();
    await waitFor(() => expect(rowsShown()).toHaveLength(4));
    const first = rowsShown().map((r) => r.textContent);
    const scroll = document.querySelector('.reg .scroll') as HTMLElement;
    Object.defineProperty(scroll, 'scrollHeight', { configurable: true, value: 1000 });
    Object.defineProperty(scroll, 'clientHeight', { configurable: true, value: 400 });
    scroll.scrollTop = 500;
    fireEvent.scroll(scroll);
    await waitFor(() => expect(lastList()).toEqual({ offset: 4 }));
    await waitFor(() => expect(rowsShown()).toHaveLength(8));
    expect(rowsShown().slice(0, 4).map((r) => r.textContent)).toEqual(first);
  });

  it('adds a row on the account chosen in its Account box', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    fireEvent.click(screen.getByRole('button', { name: 'Add transaction' }));
    const account = await screen.findByRole('combobox', { name: /^Account, new transaction/ });
    await waitFor(() => expect(document.activeElement).toBe(account));
    choose(account, 'Credit card');
    type(screen.getByRole('combobox', { name: /^Payee, new transaction/ }), 'Corner Cafe');
    type(screen.getByRole('combobox', { name: /^Category, new transaction/ }), 'Living: Eating out');
    type(screen.getByRole('textbox', { name: /^Amount out, new transaction/ }), '12.00');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(writes('createTransaction')).toHaveLength(1));
    expect(writes('createTransaction')[0]?.args[0]).toMatchObject({ accountId: 'card', amountCents: -1200, payeeName: 'Corner Cafe', categoryId: 'eating' });
  });

  it('changes the category of ticked rows from two accounts in one bulk call', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    fireEvent.click(screen.getAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ })[0] as HTMLElement);
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Pier Fish and Chips/ }));
    const bar = screen.getByRole('toolbar', { name: 'Actions for selected transactions' });
    expect(within(bar).getByText('2 selected')).toBeTruthy();
    choose(within(bar).getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    await waitFor(() => expect(writes('bulkTransactions')).toHaveLength(1));
    const body = writes('bulkTransactions')[0]?.args[0] as { ids: string[]; action: string; categoryId: string };
    expect(body.action).toBe('setCategory');
    expect(body.categoryId).toBe('groceries');
    expect(body.ids).toHaveLength(2);
    const rows = (await unrecorded.forBudget(FIXTURE_BUDGET_ID).listAllTransactions({})).transactions.filter((t) => body.ids.includes(t.id));
    expect(new Set(rows.map((t) => t.accountId))).toEqual(new Set(['card', 'everyday']));
  });

  it('changes a reconciled row’s category without asking to unlock it; anything else on it still asks', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    const recRow = () => rowsShown().find((r) => r.querySelector('.st.r') && r.textContent?.includes('Bayside Aquatic Centre')) as HTMLTableRowElement;
    const category = recRow().cells[4] as HTMLElement;
    act(() => { fireEvent.click(category); fireEvent.click(category); });
    const box = await screen.findByRole('combobox', { name: /^Category, Bayside Aquatic Centre/ });
    expect(screen.queryByRole('button', { name: 'Unlock and edit' })).toBeNull();
    // Only Category can be typed in: the row's other fields are words.
    expect(screen.queryByRole('combobox', { name: /^Payee, Bayside/ })).toBeNull();
    expect(screen.queryByRole('textbox', { name: /^Amount out, Bayside/ })).toBeNull();
    type(box, 'Living: Groceries');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(writes('updateTransaction')).toHaveLength(1));
    expect(writes('updateTransaction')[0]?.args[1]).toEqual({ categoryId: 'groceries' });
    // A click on its Payee asks to unlock, as before.
    await waitFor(() => expect(screen.queryByRole('combobox', { name: /^Category, Bayside/ })).toBeNull());
    const payee = recRow().cells[3] as HTMLElement;
    act(() => { fireEvent.click(payee); fireEvent.click(payee); });
    expect(await screen.findByRole('button', { name: 'Unlock and edit' })).toBeTruthy();
  });

  it('undoes a bulk change through the page’s own history', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Pier Fish and Chips/ }));
    choose(screen.getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    const undo = screen.getByRole('button', { name: 'Undo' });
    await waitFor(() => expect(undo.getAttribute('aria-disabled')).not.toBe('true'));
    await act(async () => { fireEvent.click(undo); });
    await waitFor(() => expect(rowOf(/^Select Pier Fish and Chips/).cells[4]?.textContent).toBe('Living: Eating out'));
  });
});
