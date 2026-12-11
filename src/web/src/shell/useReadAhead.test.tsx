import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { ApiError, type Api } from '../api/api';
import type { Account, Register, RegisterQuery } from '../api/types';

// Each open account's register is read quietly before its page opens (docs/SPEC.md 4.26). The whole app against the invented
// server, fresh each test; the browser is idle only when a test says so.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } = await import('../api/fixtures');
const { App } = await import('../App');
const { registerViewKey } = await import('../budgets/paths');

let reads: { budgetId: string; id: string; q: RegisterQuery }[] = [];
let answer: (id: string, real: () => Promise<Register>) => Promise<Register>;
let idle: (() => void)[] = [];

beforeEach(() => {
  sessionStorage.clear();
  reads = [];
  idle = [];
  answer = (_id, real) => real();
  window.requestIdleCallback = (go) => idle.push(() => go({ didTimeout: false, timeRemaining: () => 10 }));
  const real = createFixtureApi({ signedIn: true });
  server.api = new Proxy(real, {
    get: (t, key: string) => key !== 'forBudget' ? (t as unknown as Record<string, unknown>)[key] : (budgetId: string) => new Proxy(t.forBudget(budgetId), {
      get: (b, k: string) => k !== 'getRegister' ? (b as unknown as Record<string, unknown>)[k] : (id: string, q: RegisterQuery) => {
        reads.push({ budgetId, id, q });
        return answer(id, () => b.getRegister(id, q));
      },
    }),
  }) as Api;
});
afterEach(() => { cleanup(); localStorage.clear(); delete (window as Partial<Window>).requestIdleCallback; });

let qc: QueryClient;
function open(path = `/b/${FIXTURE_BUDGET_ID}/budget`) {
  qc = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000 } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[path]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
}
const openAccounts = async () => (await server.api.forBudget(FIXTURE_BUDGET_ID).listAccounts()).filter((a) => !a.isClosed && a.group !== 'tracking').map((a) => a.id);
/** Lets the browser be idle, over and over, until `done`. */
async function beIdleUntil(done: () => boolean) {
  await waitFor(() => {
    act(() => { for (const go of idle.splice(0)) go(); });
    expect(done()).toBe(true);
  }, { timeout: 8000, interval: 20 });
}
/** The browser idle for a while, after which anything that was to be read has been. */
async function beIdleAWhile() {
  for (let i = 0; i < 25; i++) {
    await act(async () => { for (const go of idle.splice(0)) go(); await new Promise((r) => setTimeout(r, 20)); });
  }
}
const ready = async () => { await screen.findByRole('link', { name: /Everyday/ }); await waitFor(() => expect(qc.isFetching()).toBe(0)); };
const gate = () => { let open = () => {}; const p = new Promise<void>((r) => { open = r; }); return { p, open }; };

describe('reading the accounts ahead', () => {
  it('reads each open account once, with its own filter, one at a time, and only while the browser is idle', async () => {
    localStorage.setItem(registerViewKey(FIXTURE_BUDGET_ID, 'offset'), JSON.stringify({ range: 'all', showRec: false }));
    open();
    await ready();
    expect(reads).toEqual([]);
    let running = 0, most = 0;
    answer = async (_id, real) => { most = Math.max(most, ++running); const r = await real(); running--; return r; };
    const ids = await openAccounts();
    await beIdleUntil(() => reads.length === ids.length && running === 0);
    await beIdleAWhile();
    expect(reads.map((r) => r.id)).toEqual(ids);
    expect(most).toBe(1);
    expect(reads.find((r) => r.id === 'offset')?.q.includeReconciled).toBe(false);
    expect(reads.find((r) => r.id === 'everyday')?.q.includeReconciled).toBe(true);
    // Opening one shows it at once, from what was read.
    fireEvent.click(screen.getByRole('link', { name: /Everyday/ }));
    expect(document.querySelector('.reg tbody button.st')).toBeTruthy();
    expect(reads).toHaveLength(ids.length);
  });

  it('does not read again what it read in the last five minutes, though a write has been made since', async () => {
    open();
    await ready();
    const ids = await openAccounts();
    await beIdleUntil(() => reads.length === ids.length);
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    const again = async () => {
      await act(() => qc.invalidateQueries({ queryKey: ['b', FIXTURE_BUDGET_ID, 'register'] }));
      fireEvent.click(screen.getByRole('link', { name: 'Settings' }));
      await waitFor(() => expect(document.querySelector('#accounts-panel')).toBeNull());
      fireEvent.click(screen.getByRole('link', { name: 'Budget' }));
      await ready();
    };
    await again();
    await beIdleAWhile();
    expect(reads).toHaveLength(ids.length);
    // One read longer ago is read again.
    const old = ['b', FIXTURE_BUDGET_ID, 'register', ids[0], { includeReconciled: true }];
    expect(qc.getQueryData(old)).toBeTruthy();
    qc.setQueryData(old, (d) => d, { updatedAt: Date.now() - 6 * 60_000 });
    await again();
    await beIdleUntil(() => reads.length === ids.length + 1);
    await beIdleAWhile();
    expect(reads.slice(ids.length).map((r) => r.id)).toEqual([ids[0]]);
  });

  it('a filter chosen on the page is not kept so long', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`);
    await ready();
    fireEvent.click(await screen.findByRole('button', { name: /^Filter/ }));
    fireEvent.click(screen.getByRole('checkbox', { name: 'Show reconciled transactions' }));
    await waitFor(() => expect(reads.map((r) => r.q.includeReconciled)).toEqual([true, false]));
    const kept = qc.getQueryCache().findAll({ queryKey: ['b', FIXTURE_BUDGET_ID, 'register', 'everyday'] }).map((q) => q.gcTime);
    expect(kept).toEqual([30 * 60_000, 5 * 60_000]);
  });

  it('keeps a register for half an hour', async () => {
    open();
    await ready();
    await beIdleUntil(() => reads.length > 0);
    await waitFor(() => expect(qc.getQueryCache().findAll({ queryKey: ['b', FIXTURE_BUDGET_ID, 'register'] })[0]?.gcTime).toBe(30 * 60_000));
  });

  it('does not read one already cached and fresh, the page’s own', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`);
    await ready();
    await waitFor(() => expect(reads.map((r) => r.id)).toEqual(['everyday']));
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    const ids = await openAccounts();
    await beIdleUntil(() => reads.length === ids.length);
    await beIdleAWhile();
    expect(reads.filter((r) => r.id === 'everyday')).toHaveLength(1);
  });

  it('a write’s refresh of the accounts does not start it again', async () => {
    open();
    await ready();
    const ids = await openAccounts();
    await beIdleUntil(() => reads.length === ids.length);
    const accounts = ['b', FIXTURE_BUDGET_ID, 'accounts'];
    await act(async () => {
      await qc.invalidateQueries({ queryKey: ['b', FIXTURE_BUDGET_ID, 'register'] });
      qc.setQueryData<Account[]>(accounts, (list) => list?.map((a) => ({ ...a, balanceCents: a.balanceCents + 100 })));
    });
    await beIdleAWhile();
    expect(reads).toHaveLength(ids.length);
  });

  it('gives way while the person’s own read runs', async () => {
    open();
    await ready();
    const g = gate();
    void qc.fetchQuery({ queryKey: ['theirs'], queryFn: () => g.p.then(() => 1) });
    try {
      await beIdleAWhile();
      expect(reads).toEqual([]);
    } finally { g.open(); }
    await beIdleUntil(() => reads.length > 0);
  });

  it('says nothing when one fails, and reads the rest', async () => {
    open();
    await ready();
    const ids = await openAccounts();
    answer = (id, real) => (id === ids[0] ? Promise.reject(new ApiError(500, 'Invented fault.', null, null, null)) : real());
    await beIdleUntil(() => reads.length === ids.length);
    expect(screen.queryByText(/Invented fault/)).toBeNull();
    expect(document.querySelector('#toast')?.textContent).toBe('');
  });

  it('stops when the budget changes', async () => {
    open();
    await ready();
    const g = gate();
    answer = async (_id, real) => { await g.p; return real(); };
    await beIdleUntil(() => reads.length === 1);
    answer = (_id, real) => real();
    fireEvent.click(screen.getByRole('button', { name: /budget menu$/ }));
    fireEvent.click(screen.getByRole('group', { name: 'Switch to' }).querySelector('a') as HTMLElement);
    await screen.findByRole('link', { name: /Spending/ });
    g.open();
    await beIdleAWhile();
    await beIdleUntil(() => reads.some((r) => r.budgetId === FIXTURE_SECOND_BUDGET_ID));
    await beIdleAWhile();
    expect(reads.filter((r) => r.budgetId === FIXTURE_BUDGET_ID)).toHaveLength(1);
  });

  it('stops at sign-out, and nothing it read stays', async () => {
    open();
    await ready();
    const ids = await openAccounts();
    const g = gate();
    await beIdleUntil(() => reads.length === 1);
    answer = async (_id, real) => { await g.p; return real(); };
    await beIdleUntil(() => reads.length === 2);
    expect(ids.length).toBeGreaterThan(2);
    fireEvent.click(screen.getByRole('button', { name: 'Sign out' }));
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Sign out' })).toBeNull());
    g.open();
    await beIdleAWhile();
    expect(reads).toHaveLength(2);
    expect(qc.getQueryCache().findAll({ queryKey: ['b'] })).toEqual([]);
  });
});
