import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { QueryClient, QueryClientProvider, QueryObserver } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';
import type { FixtureOptions } from '../../api/fixtures';

// What the AI assistant changed (docs/SPEC.md 4.42, "In the client"; mockups/all-accounts.html?category=assistant): the
// "AI" after the category in both registers, All accounts' banner, filter and Checked. The whole app against the invented
// server, fresh for each test; a test may replace one budget call (`server.budget`).
const server = vi.hoisted(() => ({ api: null as unknown as Api, budget: {} as Record<string, unknown> }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const forBudget = (id: string) => {
    const made = server.api.forBudget(id) as unknown as Record<string, unknown>;
    return new Proxy(made, { get: (t, key: string) => (key in server.budget ? server.budget[key] : t[key]) });
  };
  const api = new Proxy({}, { get: (_t, key: string) => (key === 'forBudget' ? forBudget : (server.api as unknown as Record<string, unknown>)[key]) }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID, HOUSEHOLD_ASSISTANT_MARKS } = await import('../../api/fixtures');
const { App } = await import('../../App');
const { keys } = await import('../../queries');

const B = FIXTURE_BUDGET_ID;
const WORDS = {
  both: 'Category set and approved by the AI assistant, 9 December',
  approved: 'Approved by the AI assistant, 9 December',
  categorised: 'Category set by the AI assistant, 9 December',
};
const CHANGED_BY = 'Changed by the assistant';

let location = '';
function Probe() { const l = useLocation(); location = l.pathname + l.search; return null; }
let qc: QueryClient;
function start(options: FixtureOptions = { assistantMarks: HOUSEHOLD_ASSISTANT_MARKS }) {
  server.api = createFixtureApi({ signedIn: true, ...options });
}
function open(path: string) {
  qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[path]}><App /><Probe /></MemoryRouter>
    </QueryClientProvider>,
  );
}
const all = (search = '') => open(`/b/${B}/accounts/all${search}`);
const idle = async () => { await act(async () => {}); await waitFor(() => expect(qc.isFetching()).toBe(0)); };
const rowOf = (name: RegExp) => (screen.getAllByRole('checkbox', { name })[0] as HTMLElement).closest('tr') as HTMLTableRowElement;
const tagOf = (row: HTMLElement) => row.querySelector<HTMLElement>('.tag');
const banner = () => screen.queryByText((_, el) => el?.tagName === 'SPAN' && el.textContent === '3 changed by the AI assistant.');
/** Every answer a box's list offers (its labels), opening the list if it is closed. */
const listOf = (input: HTMLElement) => {
  if (input.getAttribute('aria-expanded') !== 'true') fireEvent.focus(input);
  const list = document.getElementById(input.getAttribute('aria-controls') ?? '');
  return [...(list?.querySelectorAll('[role="option"]') ?? [])].map((o) => o.getAttribute('data-label') ?? '');
};
const categoryFilter = () => within(screen.getByRole('group', { name: 'Filter transactions' })).getByRole('combobox', { name: 'Category' });

beforeEach(() => { sessionStorage.clear(); server.budget = {}; start(); });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('the AI assistant’s changes', () => {
  it('shows a small AI after the category, whose words say what it did and when, on All accounts', async () => {
    all();
    await screen.findByRole('checkbox', { name: /^Select Evergas/ });
    for (const [payee, what] of [[/^Select Pier Fish/, 'both'], [/^Select Coastline Fuel/, 'approved'], [/^Select Evergas/, 'categorised']] as const) {
      const tag = tagOf(rowOf(payee));
      expect(tag?.textContent).toBe('AI');
      expect(tag?.title).toBe(WORDS[what]);
    }
    expect(tagOf(rowOf(/^Select Saltbush Kitchen/))).toBeNull();
    // The row stays one line: the tag sits inside the category's own cell.
    expect(tagOf(rowOf(/^Select Evergas/))?.closest('td')?.textContent).toBe('Bills: Utilities: Gas AI');
    // An idle row's cell may cut the tag off with its ellipsis: the cell's title says it too.
    expect(tagOf(rowOf(/^Select Evergas/))?.closest('td')?.title).toBe(`Bills: Utilities: Gas (${WORDS.categorised})`);
    expect(tagOf(rowOf(/^Select Saltbush Kitchen/)) ?? rowOf(/^Select Saltbush Kitchen/).cells[5]?.title).toBe('Living: Eating out');
  });

  it('shows the same on an account’s register', async () => {
    open(`/b/${B}/accounts/everyday`);
    await screen.findByRole('checkbox', { name: /^Select Evergas/ });
    expect(tagOf(rowOf(/^Select Pier Fish/))?.title).toBe(WORDS.both);
    expect(tagOf(rowOf(/^Select Coastline Fuel/))?.title).toBe(WORDS.approved);
    expect(tagOf(rowOf(/^Select Evergas/))?.title).toBe(WORDS.categorised);
  });

  it('the banner says how many it changed, and Show only these filters by them under the API’s name', async () => {
    all();
    await waitFor(() => expect(banner()).toBeTruthy());
    const line = banner()?.closest('.todo') as HTMLElement;
    fireEvent.click(within(line).getByRole('button', { name: 'Show only these' }));
    await waitFor(() => expect(location).toBe(`/b/${B}/accounts/all?category=assistant`));
    await idle();
    expect(screen.getAllByRole('checkbox', { name: /^Select (?!all)/ }).length).toBe(3);
    expect(categoryFilter().getAttribute('value') ?? (categoryFilter() as HTMLInputElement).value).toBe(CHANGED_BY);
    fireEvent.click(within(banner()?.closest('.todo') as HTMLElement).getByRole('button', { name: 'Show all transactions' }));
    await waitFor(() => expect(location).toBe(`/b/${B}/accounts/all`));
  });

  it('the Category filter offers Changed by the assistant only while there are any', async () => {
    all();
    await waitFor(() => expect(banner()).toBeTruthy());
    expect(listOf(categoryFilter())).toContain(CHANGED_BY);
    cleanup();
    start({});
    all();
    await screen.findByRole('checkbox', { name: /^Select Evergas/ });
    await idle();
    expect(listOf(categoryFilter())).not.toContain(CHANGED_BY);
    expect(screen.queryByText(/changed by the AI assistant/)).toBeNull();
  });

  it('Checked is offered only under that filter, sends the ticked rows’ marks, and they lose their AI', async () => {
    const checked = vi.fn((...a: Parameters<BudgetApi['assistantChecked']>) => server.api.forBudget(B).assistantChecked(...a));
    server.budget.assistantChecked = checked;
    all();
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Evergas/ }));
    const bar = await screen.findByRole('toolbar', { name: 'Actions for selected transactions' });
    expect(within(bar).queryByRole('button', { name: 'Checked' })).toBeNull();
    cleanup();

    all('?category=assistant');
    await waitFor(() => expect(screen.getAllByRole('checkbox', { name: /^Select (?!all)/ }).length).toBe(3));
    await idle();
    const marks = [/^Select Evergas/, /^Select Coastline Fuel/].map((n) => {
      const row = rowOf(n);
      fireEvent.click(within(row).getAllByRole('checkbox')[0] as HTMLElement);
      return row;
    });
    const ids = (await server.api.forBudget(B).listAllTransactions({ category: 'assistant' })).transactions
      .filter((t) => t.payeeName === 'Evergas' || t.payeeName === 'Coastline Fuel').map((t) => t.assistantMark?.id);
    const tools = await screen.findByRole('toolbar', { name: 'Actions for selected transactions' });
    const press = within(tools).getByRole('button', { name: 'Checked' });
    // Beside Approve, as the mock-up draws it.
    expect(press.nextElementSibling?.textContent).toBe('Approve');
    press.focus();   // a browser's press focuses it; jsdom's click does not
    fireEvent.click(press);
    await waitFor(() => expect(checked).toHaveBeenCalledTimes(1));
    expect([...(checked.mock.calls[0]?.[0].markIds ?? [])].sort()).toEqual([...ids].sort());
    expect(await screen.findByText('2 checked')).toBeTruthy();
    // The bar it was pressed in has gone: the focus is put on the page's heading, not left on nothing.
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('heading', { level: 1, name: 'All accounts' })));
    await idle();
    expect(marks.every((r) => !r.isConnected)).toBe(true);
    expect(screen.getAllByRole('checkbox', { name: /^Select (?!all)/ }).length).toBe(1);
    expect((await server.api.forBudget(B).listAllTransactions({})).assistantCount).toBe(1);
  });

  it('Checked reads the payees’ suggestions and list again: a category it gave is learned once checked', async () => {
    const searches = vi.fn((...a: Parameters<BudgetApi['searchPayees']>) => server.api.forBudget(B).searchPayees(...a));
    const lists = vi.fn(() => server.api.forBudget(B).listAllPayees());
    server.budget.searchPayees = searches;
    server.budget.listAllPayees = lists;
    all('?category=assistant');
    await waitFor(() => expect(screen.getAllByRole('checkbox', { name: /^Select (?!all)/ }).length).toBe(3));
    await idle();
    const suggestions = new QueryObserver(qc, { queryKey: keys.payees(B, 'Evergas'), queryFn: () => searches('Evergas') });
    const stop = suggestions.subscribe(() => undefined);
    try {
      await waitFor(() => expect(suggestions.getCurrentResult().isSuccess).toBe(true));
      const used = () => suggestions.getCurrentResult().data?.find((p) => p.name === 'Evergas')?.usedCategories.map((u) => u.categoryId);
      expect(used()).toEqual([]);
      const before = { searches: searches.mock.calls.length, lists: lists.mock.calls.length };
      fireEvent.click(within(rowOf(/^Select Evergas/)).getAllByRole('checkbox')[0] as HTMLElement);
      fireEvent.click(within(await screen.findByRole('toolbar', { name: 'Actions for selected transactions' })).getByRole('button', { name: 'Checked' }));
      expect(await screen.findByText('1 checked')).toBeTruthy();
      await idle();
      expect(searches.mock.calls.length).toBeGreaterThan(before.searches);
      expect(lists.mock.calls.length).toBeGreaterThan(before.lists);
      await waitFor(() => expect(used()).toEqual(['gas']));
    } finally { stop(); }
  });

  it('once nothing is left to check, the filter is taken off', async () => {
    all('?category=assistant');
    await waitFor(() => expect(screen.getAllByRole('checkbox', { name: /^Select (?!all)/ }).length).toBe(3));
    await idle();
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select all/ }));
    fireEvent.click(within(await screen.findByRole('toolbar', { name: 'Actions for selected transactions' })).getByRole('button', { name: 'Checked' }));
    expect(await screen.findByText('3 checked')).toBeTruthy();
    await waitFor(() => expect(location).toBe(`/b/${B}/accounts/all`));
    await idle();
    expect(screen.queryByText(/changed by the AI assistant/)).toBeNull();
  });
});
