import { afterEach, describe, expect, it, vi } from 'vitest';
import type { ReactNode } from 'react';
import { act, cleanup, renderHook } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Budget } from '../api/types';

const toast = vi.hoisted(() => vi.fn());
const listBudgets = vi.hoisted(() => vi.fn<() => Promise<Budget[]>>());
vi.mock('../ui/Toast', async (importOriginal) => ({ ...(await importOriginal<typeof import('../ui/Toast')>()), useToast: () => toast }));
vi.mock('../api', async (importOriginal) => ({ ...(await importOriginal<typeof import('../api')>()), api: { listBudgets } }));

const { reportBudgetViewOnly } = await import('../api/budgetViewOnly');
const { useBudgetViewOnly } = await import('./useBudgetViewOnly');
const { keys, useBudgets } = await import('../queries');

const WORDS = 'You can only view this budget.';
const budget = (id: string, canEdit: boolean): Budget => ({ id, name: id, weekCountWeekday: 'friday', createdAt: '2026-01-01T00:00:00Z', canEdit });
const canEdit = (qc: QueryClient) => qc.getQueryData<Budget[]>(keys.budgets)?.map((b) => [b.id, b.canEdit]);

function setup(page = '/b/home/budget') {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000 } } });
  qc.setQueryData(keys.budgets, [budget('home', true), budget('other', true)]);
  const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={qc}><MemoryRouter initialEntries={[page]}>{children}</MemoryRouter></QueryClientProvider>;
  renderHook(() => { useBudgetViewOnly(); useBudgets(); }, { wrapper });
  return qc;
}
afterEach(() => { cleanup(); toast.mockReset(); listBudgets.mockReset(); });

describe('useBudgetViewOnly', () => {
  it('says the server’s words once however many requests are refused, turns that budget view only at once and reads the list again', async () => {
    listBudgets.mockResolvedValue([budget('home', false), budget('other', true)]);
    const qc = setup();
    act(() => { reportBudgetViewOnly('home', WORDS); reportBudgetViewOnly('home', WORDS); });
    expect(canEdit(qc)).toEqual([['home', false], ['other', true]]);
    expect(toast.mock.calls).toEqual([[WORDS]]);
    await vi.waitFor(() => expect(listBudgets).toHaveBeenCalledTimes(1));
    act(() => reportBudgetViewOnly('home', WORDS));
    expect(toast).toHaveBeenCalledTimes(1);
  });

  it('turns the budget view only even when the list cannot be read again', async () => {
    listBudgets.mockRejectedValue(new Error('offline'));
    const qc = setup();
    act(() => reportBudgetViewOnly('home', WORDS));
    await vi.waitFor(() => expect(qc.getQueryState(keys.budgets)?.status).toBe('error'));
    expect(canEdit(qc)).toEqual([['home', false], ['other', true]]);
  });

  it('says them again when access was given back and reduced again', () => {
    listBudgets.mockReturnValue(new Promise(() => undefined));
    const qc = setup();
    act(() => reportBudgetViewOnly('home', WORDS));
    act(() => { qc.setQueryData(keys.budgets, [budget('home', true)]); });
    act(() => reportBudgetViewOnly('home', WORDS));
    expect(toast).toHaveBeenCalledTimes(2);
  });

  it('says them once when a read of the list finds the open budget reduced, and not again for a refusal that follows', async () => {
    listBudgets.mockReturnValue(new Promise(() => undefined));
    const qc = setup();
    act(() => { qc.setQueryData(keys.budgets, [budget('home', false), budget('other', true)]); });
    await vi.waitFor(() => expect(toast.mock.calls).toEqual([[WORDS]]));
    act(() => reportBudgetViewOnly('home', WORDS));
    expect(toast).toHaveBeenCalledTimes(1);
    // Given back and reduced again: a new reduction.
    act(() => { qc.setQueryData(keys.budgets, [budget('home', true)]); });
    await act(() => new Promise((r) => { setTimeout(r, 0); }));
    act(() => { qc.setQueryData(keys.budgets, [budget('home', false)]); });
    await vi.waitFor(() => expect(toast).toHaveBeenCalledTimes(2));
  });

  it('says nothing of a budget that is not open, nor of one only ever viewed; a later refusal still says it', async () => {
    listBudgets.mockReturnValue(new Promise(() => undefined));
    const qc = setup('/b/other/budget');
    act(() => { qc.setQueryData(keys.budgets, [budget('home', false), budget('other', true), budget('viewed', false)]); });
    await act(() => new Promise((r) => { setTimeout(r, 0); }));
    expect(toast).not.toHaveBeenCalled();
    act(() => reportBudgetViewOnly('home', WORDS));
    expect(toast.mock.calls).toEqual([[WORDS]]);
  });
});
