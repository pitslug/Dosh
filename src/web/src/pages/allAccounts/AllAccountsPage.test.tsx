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
const { ApiError } = await import('../../api');

interface Call { method: string; args: unknown[] }
let calls: Call[] = [];
const RECORDED = new Set(['listAllTransactions', 'createTransaction', 'updateTransaction', 'bulkTransactions', 'previewBulkMoves']);
/** While set, every write waits for it before it reaches the server: the write is sent, but not yet made. */
let writeHold: Promise<void> | null = null;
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
              // A preview is not a write: a held write never holds the preview asked before it (SPEC 4.4).
              const hold = k === 'previewBulkMoves' ? null : writeHold;
              if (hold) return hold.then(() => (fn as (...a: unknown[]) => unknown).apply(t, args));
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

let qc: QueryClient;
function open(search = '') {
  qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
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
  sessionStorage.clear(); calls = []; answer = (q, real) => real(q); writeHold = null;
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
/** Nothing left to land: React's pending work flushed and no read running. A write is sent as the click happens. */
const idle = async () => { await act(async () => {}); await waitFor(() => expect(qc.isFetching()).toBe(0)); };

/**
 * November rows are in a past month (the fixtures' month is December), so a change of their category asks "Move the allocations
 * too?" (owner, 5 December 2026; SPEC 4.4) in the bar above the list, unless the move is card spending, whose month the invented
 * server leaves out. No sends the change alone.
 */
const onlyTheCategory = async () => fireEvent.click(within(await screen.findByRole('alertdialog', { name: 'Move the allocations too?' })).getByRole('button', { name: 'No, only the category' }));

describe('All accounts', () => {
  it('lists rows from several accounts, with an Account column after Date and no running total', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    const head = [...document.querySelectorAll('.reg thead th')].map((th) => th.textContent?.replace(/\s+/g, ' ').trim());
    expect(head.slice(1, 9)).toEqual(['', 'Date', 'Account', 'Payee', 'Category', 'Note', 'Out', 'In']);
    expect(document.querySelector('.reg table')?.classList.contains('allacc')).toBe(true);
    expect(head).not.toContain('Running total');
    const accounts = new Set(rowsShown().map((r) => r.cells[3]?.textContent));
    expect([...accounts]).toEqual(expect.arrayContaining(['Everyday', 'Credit card']));
    expect(lastList()).toEqual({ offset: 0, limit: 100 });
  });

  it('sends a category chosen in the filter bar and shows the server’s count and totals, adding nothing up', async () => {
    answer = async (q, real) => ({ ...(await real(q)), totalCount: 987, outCents: 123456, inCents: 7800 });
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    const category = within(filterBar()).getByRole('combobox', { name: 'Category' });
    expect(listOf(category).slice(0, 4)).toEqual(['No category', 'Needs attention', 'Unallocated', 'Bills: Utilities: Electricity']);
    choose(category, 'Living: Household');
    await waitFor(() => expect(lastList()).toEqual({ category: 'household', offset: 0, limit: 100 }));
    await waitFor(() => expect(countLine()).toBe('987 transactions · $1,234.56 out · $78.00 in'));
    choose(within(filterBar()).getByRole('combobox', { name: 'Category' }), 'Unallocated');
    await waitFor(() => expect(lastList()).toEqual({ category: 'income', offset: 0, limit: 100 }));
    choose(within(filterBar()).getByRole('combobox', { name: 'Category' }), 'No category');
    await waitFor(() => expect(lastList()).toEqual({ category: 'none', offset: 0, limit: 100 }));
  });

  it('sends the account, payee and date filters, and Clear filters takes them all away', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    choose(within(filterBar()).getByRole('combobox', { name: 'Account' }), 'Credit card');
    await waitFor(() => expect(lastList()).toEqual({ accountId: 'card', offset: 0, limit: 100 }));
    const payee = within(filterBar()).getByRole('combobox', { name: 'Payee' });
    await waitFor(() => expect(listOf(payee)).toContain('Bayside Aquatic Centre'));
    choose(payee, 'Bayside Aquatic Centre');
    await waitFor(() => expect(lastList()?.payeeId).toBeTruthy());
    fireEvent.click(within(filterBar()).getByRole('button', { name: 'Last month' }));
    await waitFor(() => expect(lastList()).toMatchObject({ accountId: 'card', from: '2026-11-01', to: '2026-11-30' }));
    expect(within(filterBar()).getByRole('button', { name: 'Last month' }).getAttribute('aria-pressed')).toBe('true');
    fireEvent.click(within(filterBar()).getByRole('button', { name: 'Clear filters' }));
    await waitFor(() => expect(lastList()).toEqual({ offset: 0, limit: 100 }));
  });

  it('sends the search once typing pauses', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    const before = lists().length;
    const search = screen.getByRole('searchbox', { name: 'Search' });
    type(search, 'aq');
    type(search, 'aquatic');
    await waitFor(() => expect(lastList()).toEqual({ search: 'aquatic', offset: 0, limit: 100 }));
    expect(lists().slice(before).filter((q) => q.search === 'aq')).toEqual([]);
  });

  it('keeps its filters in the address, so a reload opens with them', async () => {
    open('?category=none&accountId=card');
    await waitFor(() => expect(lastList()).toEqual({ category: 'none', accountId: 'card', offset: 0, limit: 100 }));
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
    await waitFor(() => expect(lastList()).toEqual({ transfers: 'hide', offset: 0, limit: 100 }));
    await waitFor(() => expect(countLine()).toBe('41 transactions · $5.00 out · $0.00 in'));
    expect(location).toContain('transfers=hide');
    fireEvent.click(within(filterBar()).getByRole('button', { name: 'Clear filters' }));
    await waitFor(() => expect((within(filterBar()).getByRole('checkbox', { name: 'Hide transfers between accounts' }) as HTMLInputElement).checked).toBe(false));
  });

  it('Show only these asks for attention=true and unticks Hide transfers, since the banner counts ignore every filter', async () => {
    open('?transfers=hide&category=household');
    await waitFor(() => expect(lastList()).toEqual({ category: 'household', transfers: 'hide', offset: 0, limit: 100 }));
    fireEvent.click(await screen.findByRole('button', { name: 'Show only these' }));
    await waitFor(() => expect(lastList()).toEqual({ attention: true, offset: 0, limit: 100 }));
    expect((within(filterBar()).getByRole('checkbox', { name: 'Hide transfers between accounts' }) as HTMLInputElement).checked).toBe(false);
    expect(location).toBe(`/b/${FIXTURE_BUDGET_ID}/accounts/all?attention=true`);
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
      await waitFor(() => expect(lastList()).toEqual({ search: 'abc', offset: 0, limit: 100 }));
      expect(search.value).toBe('abc');
    } finally { spy.mockRestore(); }
  });

  it('G acts on the current row alone when it is not one of the ticked rows', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Pier Fish and Chips/ }));
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Corner Fruit Shop/ }));
    fireEvent.click(rowOf(/^Select Coastline Fuel/).cells[2] as HTMLElement);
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
    await waitFor(() => expect(lastList()).toEqual({ offset: 0, limit: 100 }));
    await waitFor(() => expect(screen.queryByRole('alert')).toBeNull());
  });

  /** The list's scroll box, given a layout jsdom lacks: 1000 px of rows in a 400 px box. */
  function layoutOf(scroll: HTMLElement) {
    Object.defineProperty(scroll, 'scrollHeight', { configurable: true, value: 1000 });
    Object.defineProperty(scroll, 'clientHeight', { configurable: true, value: 400 });
  }
  /** Scrolls near the end of the list. */
  const nearEnd = (scroll: HTMLElement) => { scroll.scrollTop = 500; fireEvent.scroll(scroll); scroll.scrollTop = 0; };
  /** Scrolls to the end and stays there. */
  const atEnd = (scroll: HTMLElement) => { scroll.scrollTop = 600; fireEvent.scroll(scroll); };
  /** A promise and the function that settles it. */
  const gate = () => { let open = () => {}; const p = new Promise<void>((r) => { open = r; }); return { p, open }; };
  /** A read held after it has taken the server's answer: it lands later, with what the server held when it was asked. */
  const heldAnswer = (when: (q: AllAccountsQuery) => boolean, g: { p: Promise<void> }, base = scaled) => {
    let armed = true;
    return async (q: AllAccountsQuery, real: (q: AllAccountsQuery) => Promise<AllAccountsList>) => {
      if (!armed || !when(q)) return base(q, real);
      armed = false;
      const early = await base(q, real);
      await g.p;
      return early;
    };
  };
  /** Settled: the list is not being read and nothing is held. */
  const settled = () => waitFor(() => expect(document.querySelector('.reg .scroll')?.getAttribute('aria-busy')).toBeNull());
  // The server pages 1 in 25 of what is asked for, so a short invented budget behaves like a long one: 100 asks for 4.
  const scaled = (q: AllAccountsQuery, real: (q: AllAccountsQuery) => Promise<AllAccountsList>) => real({ ...q, limit: Math.max(1, (q.limit ?? 100) / 25) });

  it('grows the one list by 100 as it nears its end, keeping the rows already shown', async () => {
    answer = scaled;
    open();
    await waitFor(() => expect(rowsShown()).toHaveLength(4));
    await settled();
    const first = rowsShown().map((r) => r.textContent);
    const scroll = document.querySelector('.reg .scroll') as HTMLElement;
    layoutOf(scroll);
    const before = lists().length;
    nearEnd(scroll);
    await waitFor(() => expect(rowsShown()).toHaveLength(8));
    await settled();
    expect(lists().slice(before)).toEqual([{ offset: 0, limit: 200 }]);
    expect(rowsShown().slice(0, 4).map((r) => r.textContent)).toEqual(first);
  });

  it('ends a write made as the list grows with the written value on screen, though the bigger read began before it', async () => {
    const read = gate(), write = gate();
    answer = heldAnswer((q) => q.limit === 200, read);
    open();
    await waitFor(() => expect(rowsShown()).toHaveLength(4));
    await settled();
    const scroll = document.querySelector('.reg .scroll') as HTMLElement;
    layoutOf(scroll);
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Southern Mobile/ }));
    writeHold = write.p;
    choose(screen.getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    await waitFor(() => expect(writes('bulkTransactions')).toHaveLength(1));
    const before = lists().length;
    nearEnd(scroll);
    await waitFor(() => expect(lists().slice(before)).toEqual([{ offset: 0, limit: 200 }]));
    writeHold = null;
    await act(async () => { write.open(); });
    await new Promise((r) => setTimeout(r, 150));
    await act(async () => { read.open(); });
    await settled();
    await waitFor(() => expect(rowsShown()).toHaveLength(8));
    expect(rowOf(/^Select Southern Mobile/).cells[5]?.textContent).toBe('Living: Groceries');
  });

  it('ends a write made as a filter changes with the written value on screen, though the new read began before it', async () => {
    const read = gate(), write = gate();
    answer = heldAnswer((q) => q.accountId === 'everyday', read, (q, real) => real(q));
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Southern Mobile/ });
    await settled();
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Southern Mobile/ }));
    writeHold = write.p;
    choose(screen.getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    await waitFor(() => expect(writes('bulkTransactions')).toHaveLength(1));
    choose(within(filterBar()).getByRole('combobox', { name: 'Account' }), 'Everyday');
    await waitFor(() => expect(lastList()).toEqual({ accountId: 'everyday', offset: 0, limit: 100 }));
    writeHold = null;
    await act(async () => { write.open(); });
    await new Promise((r) => setTimeout(r, 150));
    await act(async () => { read.open(); });
    await settled();
    await waitFor(() => expect(rowsShown().every((r) => r.cells[3]?.textContent === 'Everyday')).toBe(true));
    expect(rowOf(/^Select Southern Mobile/).cells[5]?.textContent).toBe('Living: Groceries');
  });

  it('opens a row fully editable after Unlock and edit, though a bigger read began before the unlock', async () => {
    const read = gate(), write = gate();
    answer = heldAnswer((q) => q.limit === 200, read, (q, real) => real({ ...q, limit: q.limit === 200 ? 40 : 22 }));
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    await settled();
    const scroll = document.querySelector('.reg .scroll') as HTMLElement;
    layoutOf(scroll);
    const recRow = () => rowsShown().find((r) => r.querySelector('.st.r') && r.textContent?.includes('Bayside Aquatic Centre')) as HTMLTableRowElement;
    const payee = recRow().cells[4] as HTMLElement;
    act(() => { fireEvent.click(payee); fireEvent.click(payee); });
    writeHold = write.p;
    fireEvent.click(await screen.findByRole('button', { name: 'Unlock and edit' }));
    await waitFor(() => expect(writes('updateTransaction')).toHaveLength(1));
    const before = lists().length;
    nearEnd(scroll);
    await waitFor(() => expect(lists().slice(before)).toEqual([{ offset: 0, limit: 200 }]));
    writeHold = null;
    await act(async () => { write.open(); });
    await new Promise((r) => setTimeout(r, 150));
    await act(async () => { read.open(); });
    expect(await screen.findByRole('combobox', { name: /^Payee, Bayside Aquatic Centre/ })).toBeTruthy();
    expect(screen.queryByText(/only the category can change/)).toBeNull();
  });

  it('keeps borrowed rows inert while a new read loads: a click, a key and the bulk bar do nothing until the real rows land', async () => {
    const read = gate();
    answer = heldAnswer((q) => q.limit === 200, read);
    open();
    await waitFor(() => expect(rowsShown()).toHaveLength(4));
    await settled();
    const scroll = document.querySelector('.reg .scroll') as HTMLElement;
    layoutOf(scroll);
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Evergas/ }));
    nearEnd(scroll);
    await waitFor(() => expect(lastList()).toEqual({ offset: 0, limit: 200 }));
    expect(scroll.getAttribute('aria-busy')).toBe('true');
    const tick = () => within(rowOf(/^Select Southern Mobile/)).getByRole('button', { name: /^Entered, not at the bank yet/ });
    fireEvent.click(tick());
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select all/ }));
    expect(screen.getByRole('toolbar', { name: 'Actions for selected transactions' }).textContent).toContain('1 selected');
    fireEvent.click(rowOf(/^Select Southern Mobile/).cells[2] as HTMLElement);
    fireEvent.keyDown(window, { key: 'c' });
    fireEvent.click(screen.getByRole('button', { name: 'Mark cleared' }));
    await new Promise((r) => setTimeout(r, 150));
    expect(writes('updateTransaction')).toHaveLength(0);
    expect(writes('bulkTransactions')).toHaveLength(0);
    await act(async () => { read.open(); });
    await settled();
    fireEvent.click(tick());
    await waitFor(() => expect(writes('updateTransaction')).toHaveLength(1));
  });

  it('keeps the rows on screen when a bigger read fails, says why with Try again, and asks again only when told to', async () => {
    let fail = true;
    answer = async (q, real) => { if (q.limit === 200 && fail) throw new ApiError(500, 'The server could not answer.'); return scaled(q, real); };
    open();
    await waitFor(() => expect(rowsShown()).toHaveLength(4));
    await settled();
    const shown = rowsShown().map((r) => r.textContent);
    const scroll = document.querySelector('.reg .scroll') as HTMLElement;
    layoutOf(scroll);
    const before = lists().length;
    nearEnd(scroll);
    expect((await screen.findByRole('alert')).textContent).toBe('The server could not answer.');
    expect(rowsShown().map((r) => r.textContent)).toEqual(shown);
    await new Promise((r) => setTimeout(r, 400));
    nearEnd(scroll);
    await new Promise((r) => setTimeout(r, 200));
    expect(lists().slice(before)).toEqual([{ offset: 0, limit: 200 }]);
    fail = false;
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    await waitFor(() => expect(rowsShown()).toHaveLength(8));
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('says why Save waits on rows kept from the last read beside the error, and sends nothing', async () => {
    answer = async (q, real) => { if (q.limit === 200) throw new ApiError(500, 'The server could not answer.'); return scaled(q, real); };
    open();
    await waitFor(() => expect(rowsShown()).toHaveLength(4));
    await settled();
    const mobile = rowOf(/^Select Southern Mobile/);
    act(() => { fireEvent.click(mobile.cells[6] as HTMLElement); fireEvent.click(mobile.cells[6] as HTMLElement); });
    const note = await screen.findByRole('textbox', { name: /^Note, Southern Mobile/ });
    fireEvent.change(note, { target: { value: 'Two phones' } });
    const scroll = document.querySelector('.reg .scroll') as HTMLElement;
    layoutOf(scroll);
    nearEnd(scroll);
    await screen.findByRole('alert');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Waiting for the list. Try again above.')).toBeTruthy();
    expect(writes('updateTransaction')).toHaveLength(0);
    expect((screen.getByRole('textbox', { name: /^Note, Southern Mobile/ }) as HTMLInputElement).value).toBe('Two phones');
  });

  it('closes a saved row when the refresh after it fails, and says the list could not be refreshed', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Pier Fish and Chips/ });
    await settled();
    const pier = rowOf(/^Select Pier Fish and Chips/);
    act(() => { fireEvent.click(pier.cells[5] as HTMLElement); fireEvent.click(pier.cells[5] as HTMLElement); });
    fireEvent.change(await screen.findByRole('combobox', { name: /^Category, Pier Fish and Chips/ }), { target: { value: 'Living: Groceries' } });
    answer = async () => { throw new ApiError(500, 'The server could not answer.'); };
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.queryByRole('combobox', { name: /^Category, Pier Fish and Chips/ })).toBeNull());
    expect((await screen.findByRole('alert')).textContent).toBe('The server could not answer.');
    expect(screen.getByRole('button', { name: 'Try again' })).toBeTruthy();
    expect(rowsShown().length).toBeGreaterThan(0);
  });

  it('sends only what was changed in an open row, whatever a refresh lands underneath it', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Pier Fish and Chips/ });
    await settled();
    const pier = rowOf(/^Select Pier Fish and Chips/);
    act(() => { fireEvent.click(pier.cells[6] as HTMLElement); fireEvent.click(pier.cells[6] as HTMLElement); });
    const note = await screen.findByRole('textbox', { name: /^Note, Pier Fish and Chips/ });
    // Elsewhere the amount changes from $58.50 to $45.00, and a refresh brings it under the open row.
    const id = (await unrecorded.forBudget(FIXTURE_BUDGET_ID).listAllTransactions({ search: 'Pier Fish' })).transactions[0]?.id ?? '';
    await unrecorded.forBudget(FIXTURE_BUDGET_ID).updateTransaction(id, { amountCents: -4500 });
    await act(async () => { await qc.invalidateQueries(); });
    await settled();
    fireEvent.change(note, { target: { value: 'Friday tea' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(writes('updateTransaction')).toHaveLength(1));
    expect(writes('updateTransaction')[0]?.args[1]).toEqual({ memo: 'Friday tea' });
  });

  it('opens Unlock and edit’s row from the rows after it, though a second write cut its refresh short', async () => {
    const read = gate();
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    await settled();
    const recRow = () => rowsShown().find((r) => r.querySelector('.st.r') && r.textContent?.includes('Bayside Aquatic Centre')) as HTMLTableRowElement;
    const payee = recRow().cells[4] as HTMLElement;
    act(() => { fireEvent.click(payee); fireEvent.click(payee); });
    const unlock = await screen.findByRole('button', { name: 'Unlock and edit' });
    // The unlock's refresh is held; a tick on another row is a second write, whose refresh cuts the first one short.
    answer = heldAnswer(() => true, read, (q, real) => real(q));
    const before = lists().length;
    fireEvent.click(unlock);
    await waitFor(() => expect(writes('updateTransaction')).toHaveLength(1));
    // The unlock's refresh has begun, and is held.
    await waitFor(() => expect(lists().length).toBeGreaterThan(before));
    fireEvent.click(within(rowOf(/^Select Southern Mobile/)).getByRole('button', { name: /^Entered, not at the bank yet/ }));
    await waitFor(() => expect(writes('updateTransaction')).toHaveLength(2));
    expect(await screen.findByRole('combobox', { name: /^Payee, Bayside Aquatic Centre/ })).toBeTruthy();
    expect(screen.queryByText(/only the category can change/)).toBeNull();
    await act(async () => { read.open(); });
  });

  it('closes an open row whose row leaves the list, so the list’s keys act again', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Pier Fish and Chips/ });
    await settled();
    const pier = rowOf(/^Select Pier Fish and Chips/);
    act(() => { fireEvent.click(pier.cells[6] as HTMLElement); fireEvent.click(pier.cells[6] as HTMLElement); });
    await screen.findByRole('textbox', { name: /^Note, Pier Fish and Chips/ });
    choose(within(filterBar()).getByRole('combobox', { name: 'Account' }), 'Credit card');
    await waitFor(() => expect(rowsShown().every((r) => r.cells[3]?.textContent === 'Credit card')).toBe(true));
    await settled();
    await waitFor(() => expect(screen.queryByRole('textbox', { name: /^Note, Pier Fish and Chips/ })).toBeNull());
    fireEvent.click(rowOf(/^Select Saltbush Kitchen/).cells[2] as HTMLElement);
    fireEvent.keyDown(window, { key: 'c' });
    await waitFor(() => expect(writes('updateTransaction')).toHaveLength(1));
  });

  it('judges the position again when a read lands, so a list still at its end keeps growing', async () => {
    answer = scaled;
    open();
    await waitFor(() => expect(rowsShown()).toHaveLength(4));
    await settled();
    const scroll = document.querySelector('.reg .scroll') as HTMLElement;
    layoutOf(scroll);
    const before = lists().length;
    atEnd(scroll);
    await waitFor(() => expect(lists().slice(before).map((q) => q.limit)).toContain(300));
  });

  it('stops growing at 5,000 rows and says so', async () => {
    const page = await unrecorded.forBudget(FIXTURE_BUDGET_ID).listAllTransactions({ limit: 4 });
    answer = async () => ({ ...page, nextOffset: 4, totalCount: 9000 });
    open();
    await waitFor(() => expect(rowsShown()).toHaveLength(4));
    await settled();
    const scroll = document.querySelector('.reg .scroll') as HTMLElement;
    layoutOf(scroll);
    for (let n = 200; n <= 5000; n += 100) {
      nearEnd(scroll);
      await waitFor(() => expect(lastList()?.limit).toBe(n));
      await settled();
    }
    const before = lists().length;
    nearEnd(scroll);
    await new Promise((r) => setTimeout(r, 100));
    expect(lists().slice(before)).toEqual([]);
    expect(screen.getByText('Showing the first 5,000. Filter to see older ones.')).toBeTruthy();
  });

  it('opens a row fully editable after Unlock and edit, and saving it says the ordinary thing', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    const recRow = () => rowsShown().find((r) => r.querySelector('.st.r') && r.textContent?.includes('Bayside Aquatic Centre')) as HTMLTableRowElement;
    const payee = recRow().cells[4] as HTMLElement;
    act(() => { fireEvent.click(payee); fireEvent.click(payee); });
    fireEvent.click(await screen.findByRole('button', { name: 'Unlock and edit' }));
    const box = await screen.findByRole('combobox', { name: /^Payee, Bayside Aquatic Centre/ });
    expect(screen.getByRole('textbox', { name: /^Amount out, Bayside Aquatic Centre/ })).toBeTruthy();
    expect(screen.queryByText(/only the category can change/)).toBeNull();
    fireEvent.change(screen.getByRole('textbox', { name: /^Note, Bayside Aquatic Centre/ }), { target: { value: 'Term 4, changed' } });
    void box;
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Saved')).toBeTruthy();
  });

  it('opens a row again only once its saved change is on screen, so a second change keeps the first', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Pier Fish and Chips/ });
    await settled();
    const pier = () => rowOf(/^Select Pier Fish and Chips/);
    act(() => { fireEvent.click(pier().cells[5] as HTMLElement); fireEvent.click(pier().cells[5] as HTMLElement); });
    fireEvent.change(await screen.findByRole('combobox', { name: /^Category, Pier Fish and Chips/ }), { target: { value: 'Living: Groceries' } });
    let release = () => {};
    let held: Promise<void> | null = new Promise<void>((r) => { release = r; });
    answer = async (q, real) => { if (held) { const h = held; held = null; await h; } return real(q); };
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(writes('updateTransaction')).toHaveLength(1));
    // The refresh is held: the row stays open, so nothing can be opened on rows from before the save.
    await new Promise((r) => setTimeout(r, 150));
    expect(screen.getByRole('combobox', { name: /^Category, Pier Fish and Chips/ })).toBeTruthy();
    await act(async () => { release(); });
    await waitFor(() => expect(screen.queryByRole('combobox', { name: /^Category, Pier Fish and Chips/ })).toBeNull());
    expect(pier().cells[5]?.textContent).toBe('Living: Groceries');
    act(() => { fireEvent.click(pier().cells[6] as HTMLElement); fireEvent.click(pier().cells[6] as HTMLElement); });
    fireEvent.change(await screen.findByRole('textbox', { name: /^Note, Pier Fish and Chips/ }), { target: { value: 'Friday tea' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(writes('updateTransaction')).toHaveLength(2));
    expect(writes('updateTransaction')[1]?.args[1]).toEqual({ memo: 'Friday tea' });
    await waitFor(() => expect(pier().cells[6]?.textContent).toBe('Friday tea'));
    expect(pier().cells[5]?.textContent).toBe('Living: Groceries');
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

  it('changes a reconciled row’s category without an unlock after Change category; anything else on it still asks', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    const recRow = () => rowsShown().find((r) => r.querySelector('.st.r') && r.textContent?.includes('Bayside Aquatic Centre')) as HTMLTableRowElement;
    const category = recRow().cells[5] as HTMLElement;
    act(() => { fireEvent.click(category); fireEvent.click(category); });
    // Edit asks first (owner, 4 December 2026): Change category, Unlock and edit, Keep it locked.
    fireEvent.click(await screen.findByRole('button', { name: 'Change category' }));
    const box = await screen.findByRole('combobox', { name: /^Category, Bayside Aquatic Centre/ });
    expect(screen.queryByRole('button', { name: 'Unlock and edit' })).toBeNull();
    // Only Category can be typed in: the row's other fields are words.
    expect(screen.queryByRole('combobox', { name: /^Payee, Bayside/ })).toBeNull();
    expect(screen.queryByRole('textbox', { name: /^Amount out, Bayside/ })).toBeNull();
    type(box, 'Living: Groceries');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    // A November card row: the invented server leaves out any past month where card spending moves, so nothing is asked.
    await waitFor(() => expect(writes('updateTransaction')).toHaveLength(1));
    expect(writes('updateTransaction')[0]?.args[1]).toEqual({ categoryId: 'groceries', moveAllocations: false });
    // A click on its Payee asks to unlock, as before.
    await waitFor(() => expect(screen.queryByRole('combobox', { name: /^Category, Bayside/ })).toBeNull());
    const payee = recRow().cells[4] as HTMLElement;
    act(() => { fireEvent.click(payee); fireEvent.click(payee); });
    expect(await screen.findByRole('button', { name: 'Unlock and edit' })).toBeTruthy();
  });

  it('asks before changing ticked rows of which one is reconciled, and sends nothing on Keep', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    const recTick = rowsShown().find((r) => r.querySelector('.st.r') && r.textContent?.includes('Bayside Aquatic Centre'))?.querySelector('input[type=checkbox]') as HTMLElement;
    fireEvent.click(recTick);
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Pier Fish and Chips/ }));
    choose(screen.getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    const q = await screen.findByRole('alertdialog');
    expect(q.textContent).toContain('Change the category of 2 transactions to Living: Groceries?');
    expect(q.textContent).toContain('1 of these 2 is reconciled: its category changes and it stays reconciled.');
    expect(writes('bulkTransactions')).toHaveLength(0);
    fireEvent.click(within(q).getByRole('button', { name: 'Keep' }));
    await idle();
    expect(writes('bulkTransactions')).toHaveLength(0);
    // Asked again, Yes sends the ticked ids.
    choose(screen.getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Yes, change' }));
    // The reconciled row is a November card row, whose month the invented server leaves out: nothing more is asked.
    await waitFor(() => expect(writes('bulkTransactions')).toHaveLength(1));
    expect((writes('bulkTransactions')[0]?.args[0] as { ids: string[] }).ids).toHaveLength(2);
  });

  it('drops the question about ticked rows, sending nothing, when a filter changes, though the rows still show; Keep keeps the chosen category', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    const recTick = rowsShown().find((r) => r.querySelector('.st.r') && r.textContent?.includes('Bayside Aquatic Centre'))?.querySelector('input[type=checkbox]') as HTMLElement;
    fireEvent.click(recTick);
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Pier Fish and Chips/ }));
    const box = () => screen.getByRole('combobox', { name: 'Change the category of the selected transactions' }) as HTMLInputElement;
    choose(box(), 'Living: Groceries');
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Keep' }));
    await idle();
    expect(box().value).toBe('Living: Groceries');
    choose(box(), 'Living: Groceries');
    await screen.findByRole('alertdialog');
    choose(within(filterBar()).getByRole('combobox', { name: 'Account' }), 'Everyday');
    await waitFor(() => expect(lastList()).toEqual({ accountId: 'everyday', offset: 0, limit: 100 }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    await idle();
    expect(writes('bulkTransactions')).toHaveLength(0);
  });

  it('drops the question when the filters change back to a list already read, the same rows showing at once', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    choose(within(filterBar()).getByRole('combobox', { name: 'Account' }), 'Everyday');
    await waitFor(() => expect(lastList()).toEqual({ accountId: 'everyday', offset: 0, limit: 100 }));
    await idle();
    // Back to every account: the first read is cached, so its rows show at once, never borrowed.
    fireEvent.click(within(filterBar()).getByRole('button', { name: /^Clear filters/ }));
    await waitFor(() => expect(rowsShown().some((r) => r.cells[3]?.textContent !== 'Everyday')).toBe(true));
    await idle();
    // Both ticked rows are on Everyday, so they still show under its filter.
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Pier Fish and Chips/ }));
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Harvest Lane Grocer, −\$184\.20/ }));
    choose(screen.getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    await screen.findByRole('alertdialog');
    choose(within(filterBar()).getByRole('combobox', { name: 'Account' }), 'Everyday');
    expect(document.querySelector('.reg table')?.classList.contains('inert')).toBe(false);
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    await idle();
    expect(writes('bulkTransactions')).toHaveLength(0);
  });

  it('G on one reconciled row asks first, offering Change category', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    const rec = rowsShown().find((r) => r.querySelector('.st.r') && r.textContent?.includes('Bayside Aquatic Centre')) as HTMLTableRowElement;
    fireEvent.click(rec.cells[2] as HTMLElement);
    fireEvent.keyDown(window, { key: 'g' });
    fireEvent.click(await screen.findByRole('button', { name: 'Change category' }));
    expect(await screen.findByRole('combobox', { name: /^Category, Bayside Aquatic Centre/ })).toBeTruthy();
    expect(writes('updateTransaction')).toHaveLength(0);
  });

  it('undoes a bulk change through the page’s own history', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Pier Fish and Chips/ }));
    choose(screen.getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    const undo = screen.getByRole('button', { name: 'Undo' });
    await waitFor(() => expect(undo.getAttribute('aria-disabled')).not.toBe('true'));
    await act(async () => { fireEvent.click(undo); });
    await waitFor(() => expect(rowOf(/^Select Pier Fish and Chips/).cells[5]?.textContent).toBe('Living: Eating out'));
  });
});

// Select everything matching the filter (owner, 3 December 2026; SPEC 4.4): the header tick covers the rows loaded; the bar
// then offers every row the server counts, for one change of category sent as the filter with the count shown.
describe('All accounts, everything matching', () => {
  const EVERYDAY = '?accountId=everyday';
  /** The list loads only `n` rows, as if the rest were still to come; the count and totals stay the server's. */
  const loadOnly = (n: number) => { answer = (q, real) => real({ ...q, limit: Math.min(q.limit ?? 100, n) }); };
  const matching = async () => (await unrecorded.forBudget(FIXTURE_BUDGET_ID).listAllTransactions({ accountId: 'everyday' })).totalCount;
  const bar = () => screen.getByRole('toolbar', { name: 'Actions for selected transactions' });
  const headerTick = () => screen.getByRole('checkbox', { name: /^(Select all|Clear the selection)/ });
  async function openLoaded(n = 3) {
    loadOnly(n);
    open(EVERYDAY);
    await waitFor(() => expect(rowsShown()).toHaveLength(n));
    await waitFor(() => expect(countLine()).toMatch(/^\d+ transactions/));
  }
  async function selectEverything() {
    fireEvent.click(headerTick());
    const total = await matching();
    fireEvent.click(within(bar()).getByRole('button', { name: `Select all ${total} that match` }));
    await waitFor(() => expect(within(bar()).getByText(`All ${total} matching selected`)).toBeTruthy());
    return total;
  }

  it('offers every row that matches only when the server has more than is loaded', async () => {
    await openLoaded(3);
    expect(screen.queryByRole('toolbar', { name: 'Actions for selected transactions' })).toBeNull();
    fireEvent.click(headerTick());
    const total = await matching();
    expect(total).toBeGreaterThan(3);
    expect(within(bar()).getByText('3 selected')).toBeTruthy();
    expect(within(bar()).getByRole('button', { name: `Select all ${total} that match` })).toBeTruthy();
    // One row unticked: the loaded rows are no longer all ticked, so nothing more is offered.
    fireEvent.click(screen.getAllByRole('checkbox', { name: /^Select (?!all)/ })[0] as HTMLElement);
    expect(within(bar()).queryByRole('button', { name: /that match$/ })).toBeNull();
  });

  it('offers nothing more when every matching row is loaded', async () => {
    open(EVERYDAY);
    const total = await matching();
    await waitFor(() => expect(rowsShown()).toHaveLength(total));
    fireEvent.click(headerTick());
    expect(within(bar()).getByText(`${total} selected`)).toBeTruthy();
    expect(within(bar()).queryByRole('button', { name: /that match$/ })).toBeNull();
  });

  it('asks once with the server’s count, then sends the page’s filter and that count, and clears the selection', async () => {
    await openLoaded(3);
    const total = await selectEverything();
    choose(within(bar()).getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    const ask = await screen.findByRole('alertdialog');
    expect(ask.textContent).toContain(`Change the category of up to ${total} transactions to Living: Groceries?`);
    expect(ask.textContent).toContain('Transfers, splits and starting balances are left as they are.');
    expect(writes('bulkTransactions')).toHaveLength(0);
    // Keep asks nothing and sends nothing; the selection stays.
    fireEvent.click(within(ask).getByRole('button', { name: 'Keep' }));
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(within(bar()).getByText(`All ${total} matching selected`)).toBeTruthy();
    expect(writes('bulkTransactions')).toHaveLength(0);

    // The fingerprint of the list on screen, read before the write changes it.
    const { fingerprint } = await unrecorded.forBudget(FIXTURE_BUDGET_ID).listAllTransactions({ accountId: 'everyday' });
    choose(within(bar()).getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Yes, change' }));
    await waitFor(() => expect(writes('bulkTransactions')).toHaveLength(1));
    expect(writes('bulkTransactions')[0]?.args[0]).toEqual({ action: 'setCategory', categoryId: 'groceries', filter: { accountId: 'everyday' }, expectedCount: total, fingerprint });
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toMatch(/given the category/));
    await waitFor(() => expect(screen.queryByRole('toolbar', { name: 'Actions for selected transactions' })).toBeNull());
    const after = await unrecorded.forBudget(FIXTURE_BUDGET_ID).listAllTransactions({ accountId: 'everyday', category: 'groceries' });
    expect(after.totalCount).toBeGreaterThan(3);
  });

  it('says how many of the matching rows are reconciled, from the server’s count of the read on screen', async () => {
    const real = (await unrecorded.forBudget(FIXTURE_BUDGET_ID).listAllTransactions({ accountId: 'everyday' })).reconciledCount;
    expect(real).toBe(1);
    await openLoaded(3);
    const total = await selectEverything();
    choose(within(bar()).getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    expect((await screen.findByRole('alertdialog')).textContent).toContain('1 of them is reconciled: its category changes and it stays reconciled.');
    fireEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Keep' }));
    // The figure is the server's, never counted from the rows loaded.
    answer = async (q, r) => ({ ...(await r({ ...q, limit: Math.min(q.limit ?? 100, 3) })), reconciledCount: 7 });
    await act(async () => { await qc.invalidateQueries(); });
    await waitFor(() => expect(within(bar()).getByText(`All ${total} matching selected`)).toBeTruthy());
    choose(within(bar()).getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    expect((await screen.findByRole('alertdialog')).textContent).toContain('7 of them are reconciled: their category changes and they stay reconciled.');
  });

  it('asks again rather than send when the server’s reconciled count changes under the question', async () => {
    let reconciled = 1;
    answer = async (q, r) => ({ ...(await r({ ...q, limit: Math.min(q.limit ?? 100, 3) })), reconciledCount: reconciled });
    open(EVERYDAY);
    await waitFor(() => expect(rowsShown()).toHaveLength(3));
    await selectEverything();
    choose(within(bar()).getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    expect((await screen.findByRole('alertdialog')).textContent).toContain('1 of them is reconciled');
    reconciled = 2;
    await act(async () => { await qc.invalidateQueries(); });
    await idle();
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    expect(writes('bulkTransactions')).toHaveLength(0);
    // Asked again, it shows the new count.
    choose(within(bar()).getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    expect((await screen.findByRole('alertdialog')).textContent).toContain('2 of them are reconciled');
  });

  it('drops back to the ticked rows when a read brings another fingerprint with the same count, and sends the one on screen', async () => {
    let print = 'first read';
    answer = async (q, r) => ({ ...(await r({ ...q, limit: Math.min(q.limit ?? 100, 3) })), fingerprint: print });
    open(EVERYDAY);
    await waitFor(() => expect(rowsShown()).toHaveLength(3));
    const total = await selectEverything();
    print = 'second read';
    await act(async () => { await qc.invalidateQueries(); });
    await idle();
    await waitFor(() => expect(within(bar()).queryByText(`All ${total} matching selected`)).toBeNull());
    expect(within(bar()).getByText('3 selected')).toBeTruthy();
    // Chosen again on the read now on screen, what is sent carries that read's fingerprint: first the preview of its allocations
    // (SPEC 4.4), which the invented server refuses here, as it would the write, since that fingerprint is the test's own.
    fireEvent.click(within(bar()).getByRole('button', { name: `Select all ${total} that match` }));
    choose(within(bar()).getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Yes, change' }));
    await waitFor(() => expect(writes('previewBulkMoves')).toHaveLength(1));
    expect(writes('previewBulkMoves')[0]?.args[0]).toMatchObject({ expectedCount: total, fingerprint: 'second read' });
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toContain('The list has changed since it was shown'));
    expect(writes('bulkTransactions')).toHaveLength(0);
  });

  it('says nothing about reconciled rows when the server counts none', async () => {
    answer = async (q, r) => ({ ...(await r({ ...q, limit: Math.min(q.limit ?? 100, 3) })), reconciledCount: 0 });
    open(EVERYDAY);
    await waitFor(() => expect(rowsShown()).toHaveLength(3));
    await selectEverything();
    choose(within(bar()).getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    expect((await screen.findByRole('alertdialog')).textContent).not.toContain('reconciled');
  });

  it('ignores the second click of a double click on Yes, change', async () => {
    await openLoaded(3);
    await selectEverything();
    choose(within(bar()).getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Yes, change' }), { detail: 2 });
    await idle();
    expect(writes('bulkTransactions')).toHaveLength(0);
    expect(screen.getByRole('alertdialog')).toBeTruthy();
  });

  it('shows the server’s words when the list changed since it was shown, and reads the list and count again', async () => {
    // The screen shows one more than the server now matches.
    answer = async (q, real) => { const r = await real({ ...q, limit: Math.min(q.limit ?? 100, 3) }); return { ...r, totalCount: r.totalCount + 1 }; };
    open(EVERYDAY);
    await waitFor(() => expect(rowsShown()).toHaveLength(3));
    fireEvent.click(headerTick());
    const shown = (await matching()) + 1;
    fireEvent.click(within(bar()).getByRole('button', { name: `Select all ${shown} that match` }));
    choose(within(bar()).getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    const readsBefore = lists().length;
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Yes, change' }));
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toContain('The list has changed since it was shown'));
    await waitFor(() => expect(lists().length).toBeGreaterThan(readsBefore));
    const unchanged = await unrecorded.forBudget(FIXTURE_BUDGET_ID).listAllTransactions({ accountId: 'everyday', category: 'groceries' });
    expect(unchanged.totalCount).toBeLessThan(shown - 1);
  });

  it('undoes the whole change as one step of the page’s history', async () => {
    await openLoaded(3);
    const before = (await unrecorded.forBudget(FIXTURE_BUDGET_ID).listAllTransactions({ accountId: 'everyday', limit: 5000 })).transactions
      .map((t) => `${t.id}:${t.categoryId}`);
    await selectEverything();
    choose(within(bar()).getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Yes, change' }));
    const undo = screen.getByRole('button', { name: 'Undo' });
    await waitFor(() => expect(undo.getAttribute('aria-disabled')).not.toBe('true'));
    expect(undo.getAttribute('title')).toMatch(/^Undo gave \d+ a category/);
    await act(async () => { fireEvent.click(undo); });
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toMatch(/^Undone/));
    const now = (await unrecorded.forBudget(FIXTURE_BUDGET_ID).listAllTransactions({ accountId: 'everyday', limit: 5000 })).transactions
      .map((t) => `${t.id}:${t.categoryId}`);
    expect(now).toEqual(before);
  });

  it('leaves the other actions inert while everything matching is selected, and Select only the loaded gives them back', async () => {
    await openLoaded(3);
    await selectEverything();
    for (const name of ['Approve', 'Mark cleared', 'Mark not cleared', 'Delete']) {
      const button = within(bar()).getByRole('button', { name });
      expect(button.getAttribute('aria-disabled')).toBe('true');
      expect(button.getAttribute('title')).toBe('Works on ticked rows only');
      fireEvent.click(button);
    }
    // The register's keys that act on ticked rows do nothing either.
    fireEvent.click(rowsShown()[0]?.cells[2] as HTMLElement);
    fireEvent.keyDown(window, { key: 'c' });
    fireEvent.keyDown(window, { key: 'Delete' });
    await new Promise((r) => setTimeout(r, 100));
    expect(writes('bulkTransactions')).toHaveLength(0);
    expect(writes('updateTransaction')).toHaveLength(0);
    expect(screen.queryByRole('alertdialog')).toBeNull();

    fireEvent.click(within(bar()).getByRole('button', { name: 'Select only the 3 loaded' }));
    expect(within(bar()).getByText('3 selected')).toBeTruthy();
    expect(within(bar()).getByRole('button', { name: 'Mark cleared' }).getAttribute('aria-disabled')).toBeNull();
  });

  it('while it asks, only Enter, Escape and Tab act, wherever the focus is: n, e and Enter on a row open nothing', async () => {
    await openLoaded(3);
    await selectEverything();
    choose(within(bar()).getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    await screen.findByRole('alertdialog');
    const row = rowsShown()[0] as HTMLElement;
    (document.activeElement as HTMLElement | null)?.blur();
    fireEvent.keyDown(document.body, { key: 'n' });
    fireEvent.keyDown(document.body, { key: 'e' });
    fireEvent.keyDown(document.body, { key: 'Delete' });
    expect(document.querySelectorAll('tr.editing')).toHaveLength(0);
    expect(screen.getByRole('alertdialog')).toBeTruthy();
    // Escape keeps, as Delete's question does; the selection stands.
    fireEvent.keyDown(document.body, { key: 'Escape' });
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(within(bar()).getByText(/^All \d+ matching selected$/)).toBeTruthy();
    // Asked again, Enter on a row is the yes: it opens no row, and sends the change once.
    choose(within(bar()).getByRole('combobox', { name: 'Change the category of the selected transactions' }), 'Living: Groceries');
    await screen.findByRole('alertdialog');
    fireEvent.keyDown(row, { key: 'Enter', repeat: true });
    expect(writes('bulkTransactions')).toHaveLength(0);
    fireEvent.keyDown(row, { key: 'Enter' });
    expect(document.querySelectorAll('tr.editing')).toHaveLength(0);
    await waitFor(() => expect(writes('bulkTransactions')).toHaveLength(1));
  });

  it('A and the row menu act on nothing while everything matching is selected, and say why', async () => {
    await openLoaded(3);
    await selectEverything();
    fireEvent.click(rowsShown()[1]?.cells[2] as HTMLElement);
    fireEvent.keyDown(window, { key: 'a' });
    expect(document.getElementById('toast')?.textContent).toBe('Works on ticked rows only');
    fireEvent.contextMenu(rowsShown()[1]?.cells[4] as HTMLElement);
    expect(screen.queryByRole('menu')).toBeNull();
    await new Promise((r) => setTimeout(r, 100));
    expect(writes('bulkTransactions')).toHaveLength(0);
    expect(writes('updateTransaction')).toHaveLength(0);
  });

  it('leaves everything matching when a refresh brings another count, back to the ticked rows', async () => {
    await openLoaded(3);
    const total = await selectEverything();
    // An older row arrives elsewhere: the rows loaded stay the same three, the server's count rises.
    await unrecorded.forBudget(FIXTURE_BUDGET_ID).createTransaction({ accountId: 'everyday', date: '2026-01-02', amountCents: -100, payeeName: 'Late Kiosk', categoryId: 'groceries' });
    await act(async () => { await qc.invalidateQueries(); });
    await waitFor(() => expect(countLine()).toMatch(new RegExp(`^${total + 1} transactions`)));
    await waitFor(() => expect(within(bar()).queryByText(/matching selected$/)).toBeNull());
    expect(within(bar()).getByText('3 selected')).toBeTruthy();
    expect(within(bar()).getByRole('button', { name: `Select all ${total + 1} that match` })).toBeTruthy();
  });

  it('drops the selection when more rows load', async () => {
    answer = (q, real) => real({ ...q, limit: (q.limit ?? 100) <= 100 ? 3 : 6 });
    open(EVERYDAY);
    await waitFor(() => expect(rowsShown()).toHaveLength(3));
    await waitFor(() => expect(document.querySelector('.reg .scroll')?.getAttribute('aria-busy')).toBeNull());
    await selectEverything();
    const scroll = document.querySelector('.reg .scroll') as HTMLElement;
    Object.defineProperty(scroll, 'scrollHeight', { configurable: true, value: 1000 });
    Object.defineProperty(scroll, 'clientHeight', { configurable: true, value: 400 });
    scroll.scrollTop = 500; fireEvent.scroll(scroll);
    await waitFor(() => expect(rowsShown()).toHaveLength(6));
    await waitFor(() => expect(screen.queryByRole('toolbar', { name: 'Actions for selected transactions' })).toBeNull());
  });

  it('drops the selection when a filter or the search changes', async () => {
    await openLoaded(3);
    await selectEverything();
    fireEvent.change(screen.getByRole('searchbox', { name: 'Search' }), { target: { value: 'a' } });
    await waitFor(() => expect(lastList()?.search).toBe('a'));
    await waitFor(() => expect(screen.queryByRole('toolbar', { name: 'Actions for selected transactions' })).toBeNull());

    fireEvent.change(screen.getByRole('searchbox', { name: 'Search' }), { target: { value: '' } });
    await waitFor(() => expect(lastList()?.search).toBeUndefined());
    await waitFor(() => expect(rowsShown()).toHaveLength(3));
    await selectEverything();
    fireEvent.click(within(filterBar()).getByRole('button', { name: 'Last month' }));
    await waitFor(() => expect(lastList()?.from).toBe('2026-11-01'));
    await waitFor(() => expect(screen.queryByRole('toolbar', { name: 'Actions for selected transactions' })).toBeNull());
  });
});

// Unallocated in the selection bar (owner, 4 December 2026; SPEC 4.4): the bar's Category box offers income as the row's own
// Category box does, sent as `isIncome: true`; rows off a cash account are left alone and counted by the server.
describe('All accounts, changing ticked rows to Unallocated', () => {
  const bar = () => screen.getByRole('toolbar', { name: 'Actions for selected transactions' });
  const box = () => within(bar()).getByRole('combobox', { name: 'Change the category of the selected transactions' });
  async function everythingMatching() {
    answer = (q, real) => real({ ...q, limit: Math.min(q.limit ?? 100, 3) });
    open('?accountId=everyday');
    await waitFor(() => expect(rowsShown()).toHaveLength(3));
    fireEvent.click(screen.getByRole('checkbox', { name: /^(Select all|Clear the selection)/ }));
    const total = (await unrecorded.forBudget(FIXTURE_BUDGET_ID).listAllTransactions({ accountId: 'everyday' })).totalCount;
    fireEvent.click(within(bar()).getByRole('button', { name: `Select all ${total} that match` }));
    await waitFor(() => expect(within(bar()).getByText(`All ${total} matching selected`)).toBeTruthy());
    return total;
  }

  it('offers Unallocated, and never Split, in the bar’s Category box', async () => {
    open();
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Coastline Fuel/ }));
    const answers = listOf(box());
    expect(answers).toContain('Unallocated');
    expect(answers).not.toContain('Split');
  });

  it('sends isIncome for the ticked rows and says how many took no income', async () => {
    open();
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Coastline Fuel/ }));
    fireEvent.click(screen.getAllByRole('checkbox', { name: /^Select Saltbush Kitchen/ })[0] as HTMLElement);
    choose(box(), 'Unallocated');
    await waitFor(() => expect(writes('bulkTransactions')).toHaveLength(1));
    const body = writes('bulkTransactions')[0]?.args[0] as { ids: string[]; action: string; isIncome?: boolean; categoryId?: string };
    expect({ action: body.action, isIncome: body.isIncome, categoryId: body.categoryId, count: body.ids.length })
      .toEqual({ action: 'setCategory', isIncome: true, categoryId: undefined, count: 2 });
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe('1 marked as income; left alone: 1 on an account that takes no income'));
    await waitFor(() => expect(rowOf(/^Select Coastline Fuel/).cells[5]?.textContent).toBe('Unallocated'));
    const undo = screen.getByRole('button', { name: 'Undo' });
    await waitFor(() => expect(undo.getAttribute('title')).toMatch(/^Undo marked 1 as income/));
  });

  it('asks before changing everything matching to Unallocated, saying only cash rows take income, then sends the filter', async () => {
    const total = await everythingMatching();
    const { fingerprint } = await unrecorded.forBudget(FIXTURE_BUDGET_ID).listAllTransactions({ accountId: 'everyday' });
    choose(box(), 'Unallocated');
    const ask = await screen.findByRole('alertdialog');
    expect(ask.textContent).toContain(`Change the category of up to ${total} transactions to Unallocated?`);
    expect(ask.textContent).toContain('Only rows on a cash account take income; the rest are left as they are.');
    fireEvent.click(within(ask).getByRole('button', { name: 'Yes, change' }));
    await onlyTheCategory();
    await waitFor(() => expect(writes('bulkTransactions')).toHaveLength(1));
    expect(writes('bulkTransactions')[0]?.args[0]).toEqual({ action: 'setCategory', isIncome: true, filter: { accountId: 'everyday' }, expectedCount: total, fingerprint, moveAllocations: false });
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toMatch(/marked as income/));
  });

  it('asks whether to move past months’ allocations for everything matching, from the preview of the same filter, and sends them with Yes', async () => {
    const total = await everythingMatching();
    const { fingerprint } = await unrecorded.forBudget(FIXTURE_BUDGET_ID).listAllTransactions({ accountId: 'everyday' });
    choose(box(), 'Living: Household');
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Yes, change' }));
    const moves = await screen.findByRole('alertdialog', { name: 'Move the allocations too?' });
    expect(writes('previewBulkMoves')[0]?.args[0]).toEqual({ action: 'setCategory', categoryId: 'household', filter: { accountId: 'everyday' }, expectedCount: total, fingerprint });
    expect(moves.textContent).toMatch(/^Move the allocations too\?November 2026: /);
    expect(writes('bulkTransactions')).toHaveLength(0);
    fireEvent.click(within(moves).getByRole('button', { name: 'Yes, move them' }));
    await waitFor(() => expect(writes('bulkTransactions')).toHaveLength(1));
    expect(writes('bulkTransactions')[0]?.args[0]).toEqual({ action: 'setCategory', categoryId: 'household', filter: { accountId: 'everyday' }, expectedCount: total, fingerprint, moveAllocations: true });
  });

  it('a change of everything matching to a category says nothing about income', async () => {
    await everythingMatching();
    choose(box(), 'Living: Groceries');
    expect((await screen.findByRole('alertdialog')).textContent).not.toContain('income');
  });
});

// A change to Unallocated counts only the reconciled rows it reaches (review, 4 December 2026): the ticked rows by the
// client's copy of the rule (`takesBulkIncome`), everything matching by the server's `reconciledIncomeCount`.
describe('All accounts, the reconciled rows a change to Unallocated reaches', () => {
  const bar = () => screen.getByRole('toolbar', { name: 'Actions for selected transactions' });
  const box = () => within(bar()).getByRole('combobox', { name: 'Change the category of the selected transactions' });

  it('counts a reconciled cash row ticked beside a reconciled card row, and not the card row', async () => {
    open();
    fireEvent.click((await screen.findAllByRole('checkbox', { name: /^Select Harvest Lane Grocer, −\$184\.20/ }))[0] as HTMLElement);
    const card = rowsShown().find((r) => r.querySelector('.st.r') && r.textContent?.includes('Bayside Aquatic Centre')) as HTMLTableRowElement;
    fireEvent.click(card.querySelector('input[type=checkbox]') as HTMLElement);
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Coastline Fuel/ }));
    choose(box(), 'Unallocated');
    const ask = await screen.findByRole('alertdialog');
    expect(ask.textContent).toContain('Change the category of 3 transactions to Unallocated?');
    expect(ask.textContent).toContain('1 of these 3 is reconciled');
    expect(writes('bulkTransactions')).toHaveLength(0);
  });

  it('asks nothing when the only reconciled row ticked is on a card', async () => {
    open();
    await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ });
    const card = rowsShown().find((r) => r.querySelector('.st.r') && r.textContent?.includes('Bayside Aquatic Centre')) as HTMLTableRowElement;
    fireEvent.click(card.querySelector('input[type=checkbox]') as HTMLElement);
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Coastline Fuel/ }));
    choose(box(), 'Unallocated');
    await waitFor(() => expect(writes('bulkTransactions')).toHaveLength(1));
    expect(screen.queryByRole('alertdialog')).toBeNull();
  });

  it('says nothing about reconciled rows when everything matching is on a card, where a category would say how many', async () => {
    answer = (q, real) => real({ ...q, limit: Math.min(q.limit ?? 100, 3) });
    open('?accountId=card');
    await waitFor(() => expect(rowsShown()).toHaveLength(3));
    fireEvent.click(screen.getByRole('checkbox', { name: /^(Select all|Clear the selection)/ }));
    const head = await unrecorded.forBudget(FIXTURE_BUDGET_ID).listAllTransactions({ accountId: 'card' });
    expect([head.reconciledCount, head.reconciledIncomeCount]).toEqual([2, 0]);
    fireEvent.click(within(bar()).getByRole('button', { name: `Select all ${head.totalCount} that match` }));
    choose(box(), 'Living: Groceries');
    expect((await screen.findByRole('alertdialog')).textContent).toContain('2 of them are reconciled');
    fireEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Keep' }));
    choose(box(), 'Unallocated');
    const ask = await screen.findByRole('alertdialog');
    expect(ask.textContent).not.toContain('reconciled');
    fireEvent.click(within(ask).getByRole('button', { name: 'Yes, change' }));
    await waitFor(() => expect(writes('bulkTransactions')).toHaveLength(1));
  });
});
