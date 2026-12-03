import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { ReactNode } from 'react';
import { act, cleanup, renderHook, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';

// The register's writes go to the invented server, fresh for each test; the accounts list is read back from it.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { useAccounts } = await import('../../queries');
const { useRegisterActions, UNALLOCATED_OPTION } = await import('./useRegisterActions');
const { UndoProvider, useUndoHistory } = await import('../../shell/UndoProvider');
const { registerUndoPage } = await import('../../register/undo');

beforeEach(() => { cleanup(); server.api = createFixtureApi({ signedIn: true }); });

function setup() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={qc}><UndoProvider>{children}</UndoProvider></QueryClientProvider>;
  return renderHook(() => ({ accounts: useAccounts(FIXTURE_BUDGET_ID), actions: useRegisterActions(FIXTURE_BUDGET_ID, 'everyday') }), { wrapper });
}
function must<T>(v: T | undefined): T {
  if (v === undefined) throw new Error('missing fixture row');
  return v;
}
const everydayCount = (r: ReturnType<typeof setup>['result']) => r.current.accounts.data?.find((a) => a.id === 'everyday')?.attentionCount;

describe('the attention count after a change in the register', () => {
  it('is fetched again after a row is categorised and approved, so the side panel dot follows', async () => {
    const { result } = setup();
    await waitFor(() => expect(everydayCount(result)).toBe(3));
    const { transactions } = await server.api.forBudget(FIXTURE_BUDGET_ID).getRegister('everyday', {});
    const grocer = must(transactions.find((t) => t.payeeName === 'Harvest Lane Grocer'));

    act(() => result.current.actions.setCategory(grocer, 'groceries', 'Groceries'));
    await waitFor(async () => expect((await server.api.forBudget(FIXTURE_BUDGET_ID).getRegister('everyday', {}))
      .transactions.find((t) => t.id === grocer.id)?.categoryId).toBe('groceries'));
    const categorised = must((await server.api.forBudget(FIXTURE_BUDGET_ID).getRegister('everyday', {})).transactions.find((t) => t.id === grocer.id));

    act(() => result.current.actions.toggle(categorised));
    await waitFor(() => expect(everydayCount(result)).toBe(2));

    const evergas = must(transactions.find((t) => t.payeeName === 'Evergas'));
    act(() => result.current.actions.approve([evergas]));
    await waitFor(() => expect(everydayCount(result)).toBe(1));
  });
});

describe('the register’s undo steps', () => {
  function onAccount(first: string) {
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={qc}><UndoProvider>{children}</UndoProvider></QueryClientProvider>;
    return renderHook(({ accountId }) => ({ actions: useRegisterActions(FIXTURE_BUDGET_ID, accountId), history: useUndoHistory() }),
      { wrapper, initialProps: { accountId: first } });
  }

  it('land on the stack of the account the write was sent from, after moving to another account', async () => {
    const { result, rerender } = onAccount('everyday');
    const { transactions } = await server.api.forBudget(FIXTURE_BUDGET_ID).getRegister('everyday', {});
    const fruit = must(transactions.find((t) => t.payeeName === 'Corner Fruit Shop'));
    act(() => result.current.actions.toggle(fruit));
    rerender({ accountId: 'bills' });
    const everyday = registerUndoPage(FIXTURE_BUDGET_ID, 'everyday'), bills = registerUndoPage(FIXTURE_BUDGET_ID, 'bills');
    await waitFor(() => expect(result.current.history.page(everyday).pair.undo.map((s) => s.label)).toEqual(['marked Corner Fruit Shop, $34.60 cleared']));
    expect(result.current.history.page(bills).pair.undo).toEqual([]);
  });

  it('name a transfer between cash and a card a payment, from the accounts the page gives (owner, 3 December 2026)', () => {
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={qc}><UndoProvider>{children}</UndoProvider></QueryClientProvider>;
    const names = (id: string) => ({ cash: 'Daily', card: 'Rewards card' }[id]);
    const groups = (id: string) => ({ cash: 'cash', card: 'credit' } as const)[id];
    const { result } = renderHook(() => useRegisterActions(FIXTURE_BUDGET_ID, 'cash', names, groups), { wrapper });
    expect(result.current.about({ accountId: 'card', transferAccountId: 'cash', payeeName: null, amountCents: -1200 })).toBe('a payment to Daily, $12.00');
  });

  it('name choosing Unallocated in the list as marking it income', async () => {
    const { result } = onAccount('everyday');
    const { transactions } = await server.api.forBudget(FIXTURE_BUDGET_ID).getRegister('everyday', {});
    const grocer = must(transactions.find((t) => t.payeeName === 'Harvest Lane Grocer' && t.needsCategory));
    act(() => result.current.actions.setCategory(grocer, UNALLOCATED_OPTION, 'Unallocated'));
    const page = registerUndoPage(FIXTURE_BUDGET_ID, 'everyday');
    await waitFor(() => expect(result.current.history.page(page).pair.undo.map((s) => s.label)).toEqual(['marked Harvest Lane Grocer, $167.30 as income']));
  });
});