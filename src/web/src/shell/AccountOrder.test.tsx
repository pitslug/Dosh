import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../api/api';
import type { AccountOrderRequest } from '../api/types';

// The account dialog's Order line (docs/SPEC.md 4.32): an open account's place among its group's open accounts, as the side
// panel shows them, with Move up and Move down, each saving at once with one PUT /accounts/order. Against the invented
// server, fresh for each test; a test may replace a budget call (`server.budget`).
const server = vi.hoisted(() => ({ api: null as unknown as Api, budget: {} as Record<string, unknown> }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  const forBudget = (id: string) => {
    const made = server.api.forBudget(id) as unknown as Record<string, unknown>;
    return new Proxy(made, { get: (t, key: string) => (key in server.budget ? server.budget[key] : t[key]) });
  };
  const api = new Proxy({}, { get: (_t, key: string) => (key === 'forBudget' ? forBudget : (server.api as unknown as Record<string, unknown>)[key]) }) as Api;
  return { ...real, useFixtures: true, fixtureToday: '2026-12-10', api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../api/fixtures');
const { ToastProvider } = await import('../ui/Toast');
const { BudgetScope } = await import('../budgets/scope');
const { AccountDialog } = await import('./AccountDialog');
const { keys } = await import('../queries');
const { ApiError } = await import('../api/api');

const B = FIXTURE_BUDGET_ID;
const CHANGED = 'Something changed while this order was saving. Try again.';
let qc: QueryClient;

async function open(id: string) {
  qc = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 0 } } });
  qc.setQueryData(keys.accounts(B), await server.api.forBudget(B).listAccounts());
  render(
    <QueryClientProvider client={qc}>
      <ToastProvider>
        <MemoryRouter initialEntries={[`/b/${B}/budget`]}>
          <BudgetScope.Provider value={B}>
            <AccountDialog target={{ mode: 'edit', id }} onClose={() => {}} />
          </BudgetScope.Provider>
        </MemoryRouter>
      </ToastProvider>
    </QueryClientProvider>,
  );
  await screen.findByRole('heading', { name: 'Edit account' });
}
const up = () => screen.getByRole('button', { name: 'Move up' });
const down = () => screen.getByRole('button', { name: 'Move down' });
const place = () => screen.getByText(/^Order: /).textContent;
const cashIds = async () => (await server.api.forBudget(B).listAccounts()).filter((a) => a.group === 'cash' && !a.isClosed).map((a) => a.id);

beforeEach(() => {
  server.api = createFixtureApi({ signedIn: true, viewer: 'admin' });
  server.budget = {};
});
afterEach(cleanup);

describe('the account dialog’s Order line', () => {
  it('says the account’s place in its group, as the side panel orders it', async () => {
    await open('bills');
    expect(place()).toBe('Order: 2 of 3 in Cash');
  });

  it('Move down sends the group’s open accounts with this one moved one place, in one write, and shows the new place', async () => {
    const order = vi.spyOn(server.api.forBudget(B), 'orderAccounts');
    await open('everyday');
    expect(await cashIds()).toEqual(['everyday', 'bills', 'offset']);

    fireEvent.click(down());

    await waitFor(() => expect(place()).toBe('Order: 2 of 3 in Cash'));
    expect(order).toHaveBeenCalledTimes(1);
    expect(order).toHaveBeenCalledWith({ group: 'cash', ids: ['bills', 'everyday', 'offset'] });
    expect(await cashIds()).toEqual(['bills', 'everyday', 'offset']);
  });

  it('cannot move past either end: the button is aria-disabled, keeps the focus and sends nothing', async () => {
    const order = vi.spyOn(server.api.forBudget(B), 'orderAccounts');
    await open('everyday');
    expect(up().getAttribute('aria-disabled')).toBe('true');
    expect(up().hasAttribute('disabled')).toBe(false);
    expect(down().getAttribute('aria-disabled')).toBeNull();
    up().focus();
    fireEvent.click(up());
    expect(document.activeElement).toBe(up());
    cleanup();

    await open('offset');
    expect(place()).toBe('Order: 3 of 3 in Cash');
    expect(down().getAttribute('aria-disabled')).toBe('true');
    fireEvent.click(down());
    await act(async () => { await Promise.resolve(); });
    expect(order).not.toHaveBeenCalled();
  });

  it('is aria-disabled while its write is on its way, a second press sends nothing, and the focus stays on the button', async () => {
    const sent: AccountOrderRequest[] = [];
    let release!: () => void;
    const real = server.api.forBudget(B).orderAccounts;
    server.budget.orderAccounts = async (body: AccountOrderRequest) => {
      sent.push(body);
      await new Promise<void>((r) => { release = r; });
      return real(body);
    };
    await open('bills');
    up().focus();

    fireEvent.click(up());
    await waitFor(() => expect(sent).toHaveLength(1));
    try {
      expect(up().getAttribute('aria-disabled')).toBe('true');
      expect(down().getAttribute('aria-disabled')).toBe('true');
      fireEvent.click(up());
      fireEvent.click(down());
      expect(sent).toHaveLength(1);
    } finally {
      release();
    }
    await waitFor(() => expect(place()).toBe('Order: 1 of 3 in Cash'));
    expect(document.activeElement).toBe(up());
    expect(sent).toEqual([{ group: 'cash', ids: ['bills', 'everyday', 'offset'] }]);
  });

  it('a held key’s repeat does nothing', async () => {
    const order = vi.spyOn(server.api.forBudget(B), 'orderAccounts');
    await open('bills');
    expect(fireEvent.keyDown(down(), { key: 'Enter', repeat: true })).toBe(false);
    expect(fireEvent.keyDown(down(), { key: ' ', repeat: true })).toBe(false);
    await act(async () => { await Promise.resolve(); });
    expect(order).not.toHaveBeenCalled();
  });

  it('shows a refusal in the server’s words and keeps the focus', async () => {
    server.budget.orderAccounts = () => Promise.reject(new ApiError(409, CHANGED, null, 'order_changed'));
    await open('bills');
    down().focus();

    fireEvent.click(down());

    expect((await screen.findByRole('alert')).textContent).toBe(CHANGED);
    expect(document.activeElement).toBe(down());
    expect(place()).toBe('Order: 2 of 3 in Cash');
  });

  it('the fixture refuses a list that is not exactly the group’s open accounts, with the server’s status, code and words', async () => {
    const b = server.api.forBudget(B);
    await expect(b.orderAccounts({ group: 'cash', ids: ['everyday', 'bills'] })).rejects.toMatchObject({ status: 409, code: 'order_changed', message: CHANGED });
    await expect(b.orderAccounts({ group: 'cash', ids: ['everyday', 'bills', 'offset', 'oldsave'] })).rejects.toMatchObject({ status: 409, code: 'order_changed' });
    await expect(b.orderAccounts({ group: 'cash', ids: ['everyday', 'bills', 'bills'] })).rejects.toMatchObject({ status: 409, code: 'order_changed' });
    await expect(b.orderAccounts({ group: 'cash', ids: [] })).rejects.toMatchObject({ status: 400 });
    // An unknown group word is the server's bind refusal (EnumWordsConverter, RequestLog.UnreadableDetail); case is ignored.
    await expect(b.orderAccounts({ group: 'savings' as AccountOrderRequest['group'], ids: ['everyday'] })).rejects.toMatchObject({
      status: 400, message: 'The request could not be read: something is missing, has the wrong type, or is not one of the choices its field takes.' });
    await expect(b.orderAccounts({ group: 'CASH' as AccountOrderRequest['group'], ids: ['everyday', 'bills', 'offset'] })).resolves.toBeUndefined();
  });

  it('has no Order line for a closed account or a new one', async () => {
    await open('oldsave');
    expect(screen.queryByText(/^Order: /)).toBeNull();
    expect(screen.queryByRole('button', { name: 'Move up' })).toBeNull();
    cleanup();

    qc = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 0 } } });
    qc.setQueryData(keys.accounts(B), await server.api.forBudget(B).listAccounts());
    render(
      <QueryClientProvider client={qc}>
        <ToastProvider>
          <MemoryRouter initialEntries={[`/b/${B}/budget`]}>
            <BudgetScope.Provider value={B}>
              <AccountDialog target={{ mode: 'add', budgetId: B }} onClose={() => {}} />
            </BudgetScope.Provider>
          </MemoryRouter>
        </ToastProvider>
      </QueryClientProvider>,
    );
    await screen.findByRole('heading', { name: 'Add an account' });
    expect(screen.queryByText(/^Order: /)).toBeNull();
  });

  it('refreshes the accounts and the reports after the write', async () => {
    await open('bills');
    const invalidate = vi.spyOn(qc, 'invalidateQueries');

    fireEvent.click(up());

    await waitFor(() => expect(place()).toBe('Order: 1 of 3 in Cash'));
    const invalidated = invalidate.mock.calls.map(([filters]) => JSON.stringify(filters?.queryKey));
    expect(invalidated).toContain(JSON.stringify(keys.accounts(B)));
    expect(invalidated).toContain(JSON.stringify(keys.reportsAll(B)));
  });
});
