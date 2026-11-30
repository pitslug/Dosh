import { afterEach, describe, expect, it, vi } from 'vitest';
import type { ReactNode } from 'react';
import { cleanup, renderHook, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { BudgetMonth } from './api/types';

// Each budget's month is answered when the test says so, to see what is on screen in between.
const pending = vi.hoisted(() => new Map<string, (m: unknown) => void>());
vi.mock('./api', async (importOriginal) => {
  const real = await importOriginal<typeof import('./api')>();
  const forBudget = (budgetId: string) => ({
    budgetId,
    getBudget: (month: string) => new Promise((resolve) => pending.set(`${budgetId}|${month}`, resolve)),
  });
  return { ...real, api: { forBudget } };
});

const { keys, useBudget, useInvalidateMoney, useInvalidatePlan } = await import('./queries');

const month = (budgetId: string, m: string) => ({ budgetId, month: m, scale: 'month', mode: 'now', groups: [] }) as unknown as BudgetMonth;

function setup() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={qc}>{children}</QueryClientProvider>;
  const hook = renderHook(({ b, m }: { b: string; m: string }) => useBudget(b, m, 'month', 'now'), { wrapper, initialProps: { b: 'home', m: '2026-12' } });
  return { qc, ...hook };
}

afterEach(() => { cleanup(); pending.clear(); });

describe('query keys', () => {
  it('start every budget-data key with the budget id, so a budget can be refreshed or dropped as a whole', () => {
    const q = { includeReconciled: false };
    const all = [
      keys.accounts('b1'), keys.categories('b1'), keys.scheduled('b1'), keys.settings('b1'), keys.budget('b1', '2026-12', 'month', 'now'),
      keys.budgetAll('b1'), keys.runway('b1', '2026-12', 'week'), keys.register('b1', 'a', q), keys.registerAll('b1'),
      keys.categoryTransactions('b1', 'c'), keys.categoryTransactionsAll('b1'), keys.valuations('b1', 'a'), keys.payees('b1', 'x'),
    ];
    for (const key of all) expect(key.slice(0, 2)).toEqual(['b', 'b1']);
    expect(keys.b('b1')).toEqual(['b', 'b1']);
    // The runway sits under the budget key, so refreshing the budget refreshes it too.
    expect(keys.runway('b1', '2026-12', 'week').slice(0, 3)).toEqual(keys.budgetAll('b1'));
    expect(keys.budget('b1', '2026-12', 'month', 'now')).not.toEqual(keys.budget('b2', '2026-12', 'month', 'now'));
  });

  it('refresh only the budget a change was made in', async () => {
    const qc = new QueryClient();
    for (const b of ['b1', 'b2']) {
      qc.setQueryData(keys.accounts(b), []);
      qc.setQueryData(keys.budget(b, '2026-12', 'month', 'now'), month(b, '2026-12'));
      qc.setQueryData(keys.categories(b), []);
    }
    const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={qc}>{children}</QueryClientProvider>;
    const { result } = renderHook(() => ({ money: useInvalidateMoney(), plan: useInvalidatePlan() }), { wrapper });
    await result.current.money('b1');
    await result.current.plan('b1');
    const stale = (key: readonly unknown[]) => qc.getQueryState(key)?.isInvalidated;
    expect(stale(keys.accounts('b1'))).toBe(true);
    expect(stale(keys.budget('b1', '2026-12', 'month', 'now'))).toBe(true);
    expect(stale(keys.categories('b1'))).toBe(true);
    expect(stale(keys.accounts('b2'))).toBe(false);
    expect(stale(keys.budget('b2', '2026-12', 'month', 'now'))).toBe(false);
    expect(stale(keys.categories('b2'))).toBe(false);
  });

  it('refresh the payee list and payee suggestions after a change to money, since a transaction may have used or made a payee', async () => {
    const qc = new QueryClient();
    for (const b of ['b1', 'b2']) {
      qc.setQueryData(keys.payeeList(b), []);
      qc.setQueryData(keys.payees(b, 'har'), []);
    }
    const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={qc}>{children}</QueryClientProvider>;
    const { result } = renderHook(() => useInvalidateMoney(), { wrapper });
    await result.current('b1');
    const stale = (key: readonly unknown[]) => qc.getQueryState(key)?.isInvalidated;
    expect(stale(keys.payeeList('b1'))).toBe(true);
    expect(stale(keys.payees('b1', 'har'))).toBe(true);
    expect(stale(keys.payeeList('b2'))).toBe(false);
    expect(stale(keys.payees('b2', 'har'))).toBe(false);
  });
});

describe('placeholder data', () => {
  it('keeps the previous month on screen while the next month of the same budget loads', async () => {
    const { result, rerender } = setup();
    await waitFor(() => expect(pending.has('home|2026-12')).toBe(true));
    pending.get('home|2026-12')?.(month('home', '2026-12'));
    await waitFor(() => expect(result.current.data?.month).toBe('2026-12'));
    rerender({ b: 'home', m: '2027-01' });
    expect(result.current.data?.month).toBe('2026-12');
    expect(result.current.isPlaceholderData).toBe(true);
  });

  it('never shows another budget’s figures while the new budget loads', async () => {
    const { result, rerender } = setup();
    await waitFor(() => expect(pending.has('home|2026-12')).toBe(true));
    pending.get('home|2026-12')?.(month('home', '2026-12'));
    await waitFor(() => expect(result.current.data?.budgetId).toBe('home'));
    rerender({ b: 'trial', m: '2026-12' });
    // Loading, with nothing from the household on screen.
    expect(result.current.data).toBeUndefined();
    expect(result.current.isPending).toBe(true);
    await waitFor(() => expect(pending.has('trial|2026-12')).toBe(true));
    pending.get('trial|2026-12')?.(month('trial', '2026-12'));
    await waitFor(() => expect(result.current.data?.budgetId).toBe('trial'));
  });
});
