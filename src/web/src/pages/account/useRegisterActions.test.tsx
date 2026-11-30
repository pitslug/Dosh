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
const { useRegisterActions } = await import('./useRegisterActions');
const { UndoProvider } = await import('../../shell/UndoProvider');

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
