import { afterEach, describe, expect, it, vi } from 'vitest';
import type { ReactNode } from 'react';
import { act, cleanup, renderHook, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { CategoryMoves } from './api/types';

// The moves list's reads are answered when the test says so: the first is held after it has taken the server's answer.
const server = vi.hoisted(() => ({ calls: 0, release: null as null | (() => void), answers: [] as string[] }));
vi.mock('./api', async (importOriginal) => {
  const real = await importOriginal<typeof import('./api')>();
  const forBudget = (budgetId: string) => ({
    budgetId,
    categoryMoves: async (month: string, categoryId: string): Promise<CategoryMoves> => {
      server.calls++;
      // What the server holds when the read is made.
      const answer: CategoryMoves = { month, categoryId, allocatedCents: server.calls === 1 ? 10_000 : 25_000, lines: [] };
      if (server.calls === 1) await new Promise<void>((resolve) => { server.release = resolve; });
      return answer;
    },
  });
  return { ...real, api: { forBudget } };
});

const { keys, useCategoryMoves, useInvalidateMoney } = await import('./queries');

afterEach(() => { cleanup(); server.calls = 0; server.release = null; });

describe('the moves list query', () => {
  it('sits under the budget key, keyed by month and category', () => {
    expect(keys.moves('b1', '2026-12', 'c1')).toEqual(['b', 'b1', 'budget', 'moves', '2026-12', 'c1']);
    expect(keys.moves('b1', '2026-12', 'c1').slice(0, 3)).toEqual(keys.budgetAll('b1'));
    expect(keys.movesAll('b1')).toEqual(keys.moves('b1', '2026-12', 'c1').slice(0, 4));
  });

  it('never lands a read begun before a write as current, under the production stale time', async () => {
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000 } } });
    const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={qc}>{children}</QueryClientProvider>;
    const { result } = renderHook(() => ({ moves: useCategoryMoves('home', '2026-12', 'groceries'), refresh: useInvalidateMoney() }), { wrapper });
    await waitFor(() => expect(server.release).not.toBeNull());

    // A write lands while the first read (taken before it) is still on its way; its refresh runs.
    let refreshed: Promise<void> = Promise.resolve();
    act(() => { refreshed = result.current.refresh('home'); });
    // Released only once the refresh has reached this read, as when the write's answer comes first.
    // (it has: the read is marked invalid and joined, or a new read has begun)
    await waitFor(() => expect(server.calls > 1 || qc.getQueryState(keys.moves('home', '2026-12', 'groceries'))?.isInvalidated).toBe(true));
    await act(async () => { server.release?.(); await refreshed; });

    await waitFor(() => expect(result.current.moves.data?.allocatedCents).toBe(25_000));
    expect(server.calls).toBe(2);
  });
});
