import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../api/api';

// The whole app runs against the invented server, fresh for each test, which reports a vanished budget as the real
// client does.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } = await import('../api/fixtures');
const { reportBudgetGone } = await import('../api/budgetGone');
const { ApiError } = await import('../api/api');
const { App } = await import('../App');
const { LAST_BUDGET_KEY } = await import('../budgets/paths');
const { NO_BUDGET_TEXT } = await import('./OpenBudget');
const { keys } = await import('../queries');

function Where() {
  const { pathname, search } = useLocation();
  return <output data-testid="where">{pathname + search}</output>;
}
const where = () => screen.getByTestId('where').textContent;

function open(url: string) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[url]}>
        <App />
        <Where />
      </MemoryRouter>
    </QueryClientProvider>,
  );
  return qc;
}
const fixtures = (viewer: 'admin' | 'member' = 'admin') => createFixtureApi({ signedIn: true, viewer, onBudgetNotFound: reportBudgetGone });
const cached = (qc: QueryClient, budgetId: string) => qc.getQueryCache().findAll({ queryKey: keys.b(budgetId) }).length;

beforeEach(() => { sessionStorage.clear(); server.api = fixtures(); });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('opening a budget', () => {
  it('sends / to the last-opened budget while the list still has it', async () => {
    localStorage.setItem(LAST_BUDGET_KEY, FIXTURE_SECOND_BUDGET_ID);
    open('/');
    await waitFor(() => expect(where()).toBe(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget`));
    expect(await screen.findByText('Food and drink', { selector: 'b, td *, td' })).toBeTruthy();
  });

  it('sends /budget, keeping its month, to the first budget by name when the last-opened one is gone', async () => {
    localStorage.setItem(LAST_BUDGET_KEY, 'deleted-long-ago');
    open('/budget?month=2027-01');
    await waitFor(() => expect(where()).toBe(`/b/${FIXTURE_BUDGET_ID}/budget?month=2027-01`));
  });

  it('remembers the budget opened as last-budget', async () => {
    open(`/b/${FIXTURE_SECOND_BUDGET_ID}/accounts`);
    await waitFor(() => expect(localStorage.getItem(LAST_BUDGET_KEY)).toBe(FIXTURE_SECOND_BUDGET_ID));
  });
});

describe('switching budgets', () => {
  it('goes to the same page of the other budget and shows nothing from the first, not even while it loads', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget?month=2026-12`);
    const table = await screen.findByRole('region', { name: 'Categories' });
    expect(within(table).getByText('Council rates')).toBeTruthy();
    fireEvent.click(await screen.findByRole('button', { name: 'Budget: Household. Switch budget' }));
    fireEvent.click(screen.getByRole('link', { name: 'Trying things out' }));
    expect(where()).toBe(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget?month=2026-12`);
    // The second budget has not answered yet: its page is loading, and no household figure or name is on screen.
    expect(screen.queryByText('Council rates')).toBeNull();
    expect(screen.queryByText('Everyday')).toBeNull();
    const next = await screen.findByRole('region', { name: 'Categories' });
    expect(within(next).getByText('Food and drink')).toBeTruthy();
    expect(within(next).queryByText('Groceries')).toBeNull();
    expect(screen.getByRole('button', { name: 'Budget: Trying things out. Switch budget' })).toBeTruthy();
    const accounts = screen.getByRole('complementary', { name: 'Accounts' });
    expect(within(accounts).getByText('Spending')).toBeTruthy();
    expect(within(accounts).queryByText('Everyday')).toBeNull();
  });

  it('goes from an account to the other budget’s Budget page', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`);
    fireEvent.click(await screen.findByRole('button', { name: 'Budget: Household. Switch budget' }));
    fireEvent.click(screen.getByRole('link', { name: 'Trying things out' }));
    expect(where()).toBe(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget`);
  });

  it('shows the name alone, with no menu, when there is only one budget to see', async () => {
    server.api = fixtures('member');
    open('/');
    await waitFor(() => expect(where()).toBe(`/b/${FIXTURE_BUDGET_ID}/budget`));
    const nav = screen.getByRole('banner');
    expect(await within(nav).findByText('Household')).toBeTruthy();
    expect(within(nav).queryByRole('button', { name: /Switch budget/ })).toBeNull();
  });
});

describe('a budget that is gone', () => {
  it('drops its cache, forgets it as last-opened and leaves for / when it answers budget_not_found', async () => {
    const qc = open(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget`);
    await screen.findByText('Food and drink', { selector: 'b, td *, td' });
    expect(cached(qc, FIXTURE_SECOND_BUDGET_ID)).toBeGreaterThan(0);
    // Another administrator deletes it; the next refresh of the page is refused.
    await server.api.deleteBudget(FIXTURE_SECOND_BUDGET_ID, { confirmName: 'Trying things out', currentPassword: 'right' });
    void qc.invalidateQueries({ queryKey: keys.b(FIXTURE_SECOND_BUDGET_ID) });
    // Through / to the budget that is left.
    await waitFor(() => expect(where()).toBe(`/b/${FIXTURE_BUDGET_ID}/budget`));
    await waitFor(() => expect(cached(qc, FIXTURE_SECOND_BUDGET_ID)).toBe(0));
    expect(localStorage.getItem(LAST_BUDGET_KEY)).toBe(FIXTURE_BUDGET_ID);
    expect(cached(qc, FIXTURE_BUDGET_ID)).toBeGreaterThan(0);
  });

  it('treats an address naming a budget the person cannot see the same way', async () => {
    server.api = fixtures('member');
    localStorage.setItem(LAST_BUDGET_KEY, FIXTURE_SECOND_BUDGET_ID);
    open(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget`);
    await waitFor(() => expect(where()).toBe(`/b/${FIXTURE_BUDGET_ID}/budget`));
    expect(localStorage.getItem(LAST_BUDGET_KEY)).toBe(FIXTURE_BUDGET_ID);
  });

  it('keeps the page and the cache for an ordinary missing account', async () => {
    const qc = open(`/b/${FIXTURE_BUDGET_ID}/accounts/no-such-account`);
    expect((await screen.findByRole('alert')).textContent).toBe('There is no such account.');
    expect(where()).toBe(`/b/${FIXTURE_BUDGET_ID}/accounts/no-such-account`);
    // And a 404 from the server for a missing row is not a vanished budget either.
    await expect(server.api.forBudget(FIXTURE_BUDGET_ID).deleteValuation('no-such-valuation')).rejects.toMatchObject({ status: 404, code: null });
    expect(where()).toBe(`/b/${FIXTURE_BUDGET_ID}/accounts/no-such-account`);
    expect(cached(qc, FIXTURE_BUDGET_ID)).toBeGreaterThan(0);
  });
});

describe('someone with no budget', () => {
  it('as a member, is told to ask an admin, with Settings and Sign out still there', async () => {
    const member = fixtures('member');
    server.api = new Proxy(member, { get: (t, key: string) => (key === 'listBudgets' ? () => Promise.resolve([]) : (t as unknown as Record<string, unknown>)[key]) });
    open('/');
    expect(await screen.findByText(NO_BUDGET_TEXT)).toBeTruthy();
    expect(screen.getByRole('link', { name: 'Settings' })).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Sign out' })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Create a budget' })).toBeNull();
  });

  it('as an administrator, is offered Create a budget, which opens the new budget', async () => {
    for (const [id, name] of [[FIXTURE_BUDGET_ID, 'Household'], [FIXTURE_SECOND_BUDGET_ID, 'Trying things out']] as const) {
      await server.api.deleteBudget(id, { confirmName: name, currentPassword: 'right' });
    }
    const create = vi.spyOn(server.api, 'createBudget');
    open('/accounts');
    expect(await screen.findByRole('heading', { name: 'Create a budget' })).toBeTruthy();
    fireEvent.change(screen.getByLabelText('Name of the budget'), { target: { value: 'Fresh start' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create a budget' }));
    await waitFor(() => expect(where()).toMatch(/^\/b\/[^/]+\/budget$/));
    expect(create).toHaveBeenCalledWith('Fresh start');
    expect(await within(screen.getByRole('banner')).findByText('Fresh start')).toBeTruthy();
  });
});

/** The fixture server, until `state.gone`: then no budget is listed and every budget route answers budget_not_found. */
function vanishing(base: Api) {
  const state = { gone: false };
  const refuse = (budgetId: string) => new Proxy({}, {
    get: (_t, k) => (k === 'budgetId' ? budgetId : () => {
      reportBudgetGone(budgetId);
      return Promise.reject(new ApiError(404, 'There is no such budget, or you do not have access to it.', null, 'budget_not_found'));
    }),
  });
  const api = new Proxy(base, {
    get: (t, key: string) => {
      if (state.gone && key === 'listBudgets') return () => Promise.resolve([]);
      if (state.gone && key === 'forBudget') return refuse;
      return (t as unknown as Record<string, unknown>)[key];
    },
  });
  return { api, state };
}

describe('a vanished budget is forgotten', () => {
  it('leaves a member whose only budget went on the no-budget page, with no budget remembered', async () => {
    const { api, state } = vanishing(fixtures('member'));
    server.api = api;
    const qc = open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    await screen.findByRole('region', { name: 'Categories' });
    expect(localStorage.getItem(LAST_BUDGET_KEY)).toBe(FIXTURE_BUDGET_ID);
    state.gone = true;
    void qc.invalidateQueries();
    expect(await screen.findByText(NO_BUDGET_TEXT)).toBeTruthy();
    expect(where()).toBe('/');
    expect(localStorage.getItem(LAST_BUDGET_KEY)).toBeNull();
  });

  it('forgets a budget whose card on Settings is refused, and leaves Settings where it was', async () => {
    localStorage.setItem(LAST_BUDGET_KEY, FIXTURE_SECOND_BUDGET_ID);
    const qc = open('/settings?section=budget');
    await screen.findByRole('article', { name: 'Trying things out' });
    await server.api.deleteBudget(FIXTURE_SECOND_BUDGET_ID, { confirmName: 'Trying things out', currentPassword: 'right' });
    void qc.invalidateQueries({ queryKey: keys.b(FIXTURE_SECOND_BUDGET_ID) });
    await waitFor(() => expect(localStorage.getItem(LAST_BUDGET_KEY)).toBeNull());
    expect(where()).toBe('/settings?section=budget');
  });
});

describe('old addresses and storage', () => {
  it('opens an old /accounts/{id} bookmark on that account in the opened budget', async () => {
    // Not the first account, so landing on the accounts list would show another one.
    open('/accounts/bills?todo=1');
    await waitFor(() => expect(where()).toBe(`/b/${FIXTURE_BUDGET_ID}/accounts/bills?todo=1`));
    expect(await screen.findByRole('heading', { name: 'Bills account' })).toBeTruthy();
  });

  it('removes the unscoped view keys from before several budgets, without carrying them over', async () => {
    localStorage.setItem('budget-view', JSON.stringify({ layout: 'board' }));
    localStorage.setItem('register-view:everyday', JSON.stringify({ range: 'year' }));
    localStorage.setItem(`register-view:${FIXTURE_BUDGET_ID}:everyday`, JSON.stringify({ range: 'month' }));
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    await screen.findByRole('region', { name: 'Categories' });
    expect(localStorage.getItem('budget-view')).toBeNull();
    expect(localStorage.getItem('register-view:everyday')).toBeNull();
    expect(localStorage.getItem(`register-view:${FIXTURE_BUDGET_ID}:everyday`)).not.toBeNull();
    // The list layout, not the old key's board: nothing was carried over.
    expect((await screen.findByRole('region', { name: 'Categories' })).className).not.toBe('board');
  });
});

describe('the account dialog', () => {
  it('does not follow a slow new account into its budget after the person has switched away', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    await screen.findByRole('region', { name: 'Categories' });
    fireEvent.click(screen.getByRole('button', { name: '+ Add account' }));
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Slow savings' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add account' }));
    // Before the server answers, switch budget.
    fireEvent.click(screen.getByRole('button', { name: 'Budget: Household. Switch budget' }));
    fireEvent.click(screen.getByRole('link', { name: 'Trying things out' }));
    await waitFor(async () => expect((await server.api.forBudget(FIXTURE_BUDGET_ID).listAccounts()).some((a) => a.name === 'Slow savings')).toBe(true));
    await new Promise((r) => setTimeout(r, 150));
    expect(where()).toBe(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget`);
  });

  it('opens and saves a tracking account of kind Other', async () => {
    const created = await server.api.forBudget(FIXTURE_BUDGET_ID).createAccount({ name: 'Car', group: 'tracking', trackingKind: 'other', openingCents: 900000, asAt: '2026-12-01' });
    expect(created.trackingKind).toBe('other');
    const update = vi.spyOn(server.api.forBudget(FIXTURE_BUDGET_ID), 'updateAccount');
    open(`/b/${FIXTURE_BUDGET_ID}/accounts/${created.id}`);
    fireEvent.click(await screen.findByRole('button', { name: 'Edit Car' }));
    const kind = screen.getByLabelText('Kind of account') as HTMLSelectElement;
    expect(kind.value).toBe('other');
    expect(kind.selectedOptions[0]?.textContent).toBe('Other');
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Family car' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(update).toHaveBeenCalledWith(created.id, { name: 'Family car', trackingKind: 'other' }));
  });
});
