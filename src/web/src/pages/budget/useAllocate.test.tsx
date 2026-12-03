import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { ReactNode } from 'react';
import { act, cleanup, renderHook, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { ApiError } from '../../api/api';
import type { BudgetCategory, BudgetMonth } from '../../api/types';
import { keys } from '../../queries';
import { ToastProvider } from '../../ui/Toast';
import { UndoProvider } from '../../shell/UndoProvider';

const setAllocation = vi.hoisted(() => vi.fn());
const forBudget = vi.hoisted(() => vi.fn());
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  return { ...real, api: { forBudget } };
});

const { useAllocate } = await import('./useAllocate');

const groceries = { id: 'groceries', name: 'Groceries', items: [], figures: { allocatedCents: 160000 } } as unknown as BudgetCategory;
const december = { budgetId: 'b-home', month: '2026-12', scale: 'month', mode: 'now', unallocatedCents: 34200, groups: [] } as unknown as BudgetMonth;
const target = { budgetId: 'b-home', month: '2026-12', scale: 'month', mode: 'now' } as const;

function setup() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  qc.setQueryData(keys.budget('b-home', '2026-12', 'month', 'now'), december);
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={qc}><ToastProvider><UndoProvider>{children}</UndoProvider></ToastProvider></QueryClientProvider>
  );
  return { qc, ...renderHook(() => useAllocate(target), { wrapper }) };
}

beforeEach(() => { forBudget.mockImplementation((budgetId: string) => ({ budgetId, setAllocation })); });
afterEach(() => { cleanup(); setAllocation.mockReset(); forBudget.mockReset(); });

describe('a refused allocation', () => {
  it('shows the server message, closes the box on the old figure and leaves the cache unchanged', async () => {
    setAllocation.mockRejectedValue(new ApiError(409, 'Groceries holds line items. Allocate to its line items instead.'));
    const { qc, result } = setup();
    act(() => result.current.setEditing('row:groceries'));
    act(() => result.current.commit(groceries, '+500'));
    expect(forBudget).toHaveBeenCalledWith('b-home');
    expect(setAllocation).toHaveBeenCalledWith('2026-12', 'groceries', 210000, 'month', 'now');
    expect(result.current.editing).toBeNull();
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe('Groceries holds line items. Allocate to its line items instead.'));
    expect(qc.getQueryData(keys.budget('b-home', '2026-12', 'month', 'now'))).toBe(december);
  });

  it('does not ask the server when the figure is unchanged', () => {
    const { result } = setup();
    expect(result.current.target).toEqual(target);
    act(() => result.current.commit(groceries, '1600'));
    expect(setAllocation).not.toHaveBeenCalled();
  });
});

describe('an emptied allocation box', () => {
  it('saves as nothing allocated: an empty box is 0, not an amount that cannot be read (owner, 3 December 2026)', () => {
    setAllocation.mockReturnValue(new Promise(() => {}));
    const { result } = setup();
    act(() => result.current.commit(groceries, ''));
    expect(setAllocation).toHaveBeenCalledWith('2026-12', 'groceries', 0, 'month', 'now');
    expect(document.getElementById('toast')?.textContent ?? '').not.toContain('Could not read');
  });

  it('reads a box of spaces the same way', () => {
    setAllocation.mockReturnValue(new Promise(() => {}));
    const { result } = setup();
    act(() => result.current.commit(groceries, '   '));
    expect(setAllocation).toHaveBeenCalledWith('2026-12', 'groceries', 0, 'month', 'now');
  });

  it('still refuses text that is not an amount', () => {
    const { result } = setup();
    act(() => result.current.commit(groceries, 'abc'));
    expect(setAllocation).not.toHaveBeenCalled();
  });
});
