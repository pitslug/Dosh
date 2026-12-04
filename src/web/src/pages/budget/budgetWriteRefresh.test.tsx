import { afterEach, describe, expect, it, vi } from 'vitest';
import type { ReactNode } from 'react';
import { act, cleanup, renderHook, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { BudgetCategory, BudgetMonth, IsoMonth } from '../../api/types';
import { ToastProvider } from '../../ui/Toast';
import { UndoProvider } from '../../shell/UndoProvider';

// A server holding one allocation. A read takes the server's answer when it is made, then is held if the test says so;
// a write is held until the test releases it, and only then changes what the server holds.
const server = vi.hoisted(() => {
  const monthOf = (month: string, allocated: number) =>
    ({ budgetId: 'home', month, scale: 'month', mode: 'now', unallocatedCents: 100_000 - allocated, groups: [] });
  return {
    monthOf,
    allocated: 1_000,
    reads: [] as { month: string; release: (() => void) | null }[],
    hold: (() => false) as (month: string, n: number) => boolean,
    releaseWrite: null as null | (() => void),
  };
});
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  async function write<T>(next: number, answer: (allocatedBefore: number) => T): Promise<T> {
    await new Promise<void>((resolve) => { server.releaseWrite = resolve; });
    const before = server.allocated;
    server.allocated = next;
    return answer(before);
  }
  const forBudget = (budgetId: string) => ({
    budgetId,
    getBudget: async (month: string) => {
      const answer = server.monthOf(month, server.allocated);
      const read = { month, release: null as (() => void) | null };
      server.reads.push(read);
      const n = server.reads.filter((r) => r.month === month).length;
      if (server.hold(month, n)) await new Promise<void>((resolve) => { read.release = resolve; });
      return answer;
    },
    setAllocation: (month: string, _id: string, next: number) => write(next, () => ({ ...server.monthOf(month, next), undoStepId: 'step' })),
    moveMoney: (month: string, body: { amountCents: number }) =>
      write(server.allocated + body.amountCents, (before) => ({ ...server.monthOf(month, before + body.amountCents), undoStepId: 'step' })),
    fundPeriod: (month: string) =>
      write(5_000, (before) => ({ month: server.monthOf(month, 5_000), allocatedCents: 5_000 - before, undoStepId: 'step' })),
    hideCategory: (month: string) =>
      write(5_000, (before) => ({ month: server.monthOf(month, 5_000), returnedCents: before - 5_000, laterCents: 0, undoStepId: 'step' })),
  });
  return { ...real, api: { forBudget } };
});

const { keys, useBudget, useInvalidateMoney, useInvalidatePlan } = await import('../../queries');
const { useAllocate } = await import('./useAllocate');
const { useMove, UNALLOCATED_SIDE } = await import('./useMove');
const { useFundPeriod } = await import('./useFundPeriod');
const { useHide } = await import('./useHide');

const DEC: IsoMonth = '2026-12';
const JAN: IsoMonth = '2027-01';
const target = { budgetId: 'home', month: DEC, scale: 'month', mode: 'now' } as const;
const groceries = { id: 'groceries', name: 'Groceries', items: [], figures: { allocatedCents: 1_000 } } as unknown as BudgetCategory;
const BEFORE = 99_000;
const AFTER = 95_000;

type Seen = { month: string | undefined; unallocated: number | undefined; placeholder: boolean };

function setup(staleTime: number) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime } } });
  const seen: Seen[] = [];
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={qc}><ToastProvider><UndoProvider>{children}</UndoProvider></ToastProvider></QueryClientProvider>
  );
  const hook = renderHook(({ m }: { m: IsoMonth }) => {
    const view = useBudget('home', m, 'month', 'now');
    seen.push({ month: view.data?.month, unallocated: view.data?.unallocatedCents, placeholder: view.isPlaceholderData });
    return {
      view,
      allocate: useAllocate(target),
      move: useMove(target, () => true),
      fund: useFundPeriod(target),
      hide: useHide(),
      money: useInvalidateMoney(),
      plan: useInvalidatePlan(),
    };
  }, { wrapper, initialProps: { m: DEC } });
  return { qc, seen, ...hook };
}

type Hook = ReturnType<typeof setup>['result']['current'];
const readsOf = (month: string) => server.reads.filter((r) => r.month === month).length;
/** A month's nth read (from 1), which must have begun. */
function readOf(month: string, n: number) {
  const read = server.reads.filter((r) => r.month === month)[n - 1];
  if (!read) throw new Error(`no read ${n} of ${month}`);
  return read;
}
/** A month's figures from before the write, shown as that month's own (not borrowed while it loads). */
const landedStale = (seen: Seen[], month: string) => seen.some((s) => s.month === month && !s.placeholder && s.unallocated === BEFORE);

afterEach(() => {
  cleanup();
  server.allocated = 1_000;
  server.reads = [];
  server.hold = () => false;
  server.releaseWrite = null;
});

// Each budget-page write that answers with the month and puts that answer into the cache before it refreshes.
const writers: [string, (h: Hook) => void][] = [
  ['an allocation', (h) => h.allocate.setTo(groceries, 5_000)],
  ['a move', (h) => void h.move.send(UNALLOCATED_SIDE, { id: 'groceries', name: 'Groceries' }, 4_000)],
  ['funding a period', (h) => h.fund(groceries, 'needed')],
  // A hide (SPEC 4.6, "Hide"): the clear-out and the hide in one write, from the budget page or the Categories window.
  ['a hide', (h) => void h.hide(target, { id: 'groceries', name: 'Groceries' })],
];

describe('a budget read begun before a write', () => {
  for (const staleTime of [0, 30_000]) {
    for (const [name, send] of writers) {
      it(`never lands as current after ${name} in one month while the next month loads (stale time ${staleTime})`, async () => {
        // Only the next month's first read is held: it is taken before the write commits.
        server.hold = (month, n) => month === JAN && n === 1;
        const { qc, seen, result, rerender } = setup(staleTime);
        await waitFor(() => expect(result.current.view.data?.unallocatedCents).toBe(BEFORE));

        act(() => send(result.current));
        await waitFor(() => expect(server.releaseWrite).not.toBeNull());
        // The person moves on to January while the write is on its way: January's read begins before the commit.
        rerender({ m: JAN });
        await waitFor(() => expect(readsOf(JAN)).toBe(1));
        const held = readOf(JAN, 1);
        try {
          await act(async () => { server.releaseWrite?.(); });
          // Released only once the refresh has reached January's read (it is marked invalid, or a new read has begun).
          await waitFor(() => expect(readsOf(JAN) > 1 || qc.getQueryState(keys.budget('home', JAN, 'month', 'now'))?.isInvalidated).toBe(true));
          // The write's own answer is in the cache for the month it was made in.
          expect(qc.getQueryData<BudgetMonth>(keys.budget('home', DEC, 'month', 'now'))?.unallocatedCents).toBe(AFTER);
        } finally {
          await act(async () => { held.release?.(); });
        }

        await waitFor(() => expect(result.current.view.isPlaceholderData).toBe(false));
        await waitFor(() => expect(result.current.view.data).toMatchObject({ month: JAN, unallocatedCents: AFTER }));
        expect(landedStale(seen, JAN)).toBe(false);
        expect(readsOf(JAN)).toBe(2);
        expect(qc.getQueryData<BudgetMonth>(keys.budget('home', DEC, 'month', 'now'))?.unallocatedCents).toBe(AFTER);
      });
    }
  }

  for (const [name, send] of writers) {
    it(`never takes the place of ${name}'s own answer, which stays on screen while the refresh is on its way`, async () => {
      // December's second read (begun before the write) and third (the write's refresh) are held.
      server.hold = (month, n) => month === DEC && n >= 2;
      const { qc, seen, result } = setup(0);
      await waitFor(() => expect(result.current.view.data?.unallocatedCents).toBe(BEFORE));
      act(() => { void qc.invalidateQueries({ queryKey: keys.budget('home', DEC, 'month', 'now') }); });
      await waitFor(() => expect(readsOf(DEC)).toBe(2));
      const before = readOf(DEC, 2);

      act(() => send(result.current));
      await waitFor(() => expect(server.releaseWrite).not.toBeNull());
      try {
        await act(async () => { server.releaseWrite?.(); });
        await waitFor(() => expect(readsOf(DEC)).toBe(3));
        // The refresh is on its way and the write's answer is what the page shows.
        await waitFor(() => expect(result.current.view.data?.unallocatedCents).toBe(AFTER));
        const shown = seen.length;
        await act(async () => { before.release?.(); });
        expect(result.current.view.data?.unallocatedCents).toBe(AFTER);
        expect(seen.slice(shown).some((s) => s.unallocated === BEFORE)).toBe(false);
      } finally {
        await act(async () => { before.release?.(); });
        await act(async () => { server.reads.filter((r) => r.month === DEC)[2]?.release?.(); });
      }
      await waitFor(() => expect(qc.getQueryState(keys.budget('home', DEC, 'month', 'now'))?.fetchStatus).toBe('idle'));
      expect(result.current.view.data?.unallocatedCents).toBe(AFTER);
    });
  }

  // Writers that answer with no month to put in the cache (Fund it, undo and redo, plan changes) refresh the same way.
  for (const kind of ['money', 'plan'] as const) {
    it(`never lands as current after a ${kind} refresh with no answer of its own`, async () => {
      server.hold = (month, n) => month === JAN && n === 1;
      const { qc, seen, result, rerender } = setup(30_000);
      await waitFor(() => expect(result.current.view.data?.unallocatedCents).toBe(BEFORE));
      rerender({ m: JAN });
      await waitFor(() => expect(readsOf(JAN)).toBe(1));
      const held = readOf(JAN, 1);
      // The write commits on the server after January's read was taken.
      server.allocated = 5_000;
      let refreshed: Promise<void> = Promise.resolve();
      try {
        act(() => { refreshed = result.current[kind]('home'); });
        await waitFor(() => expect(readsOf(JAN) > 1 || qc.getQueryState(keys.budget('home', JAN, 'month', 'now'))?.isInvalidated).toBe(true));
      } finally {
        await act(async () => { held.release?.(); await refreshed; });
      }
      await waitFor(() => expect(result.current.view.data).toMatchObject({ month: JAN, unallocatedCents: AFTER }));
      expect(result.current.view.isPlaceholderData).toBe(false);
      expect(landedStale(seen, JAN)).toBe(false);
      expect(readsOf(JAN)).toBe(2);
    });
  }

  it('reads a fresh cached month again after a write, under the production stale time', async () => {
    const { qc, result, rerender } = setup(30_000);
    await waitFor(() => expect(result.current.view.data?.unallocatedCents).toBe(BEFORE));
    // January was visited a moment ago: cached and fresh, so going back to it reads nothing.
    rerender({ m: JAN });
    await waitFor(() => expect(result.current.view.data).toMatchObject({ month: JAN, unallocatedCents: BEFORE }));
    rerender({ m: DEC });
    await waitFor(() => expect(result.current.view.data?.month).toBe(DEC));
    act(() => result.current.allocate.setTo(groceries, 5_000));
    await waitFor(() => expect(server.releaseWrite).not.toBeNull());
    rerender({ m: JAN });
    expect(readsOf(JAN)).toBe(1);
    await act(async () => { server.releaseWrite?.(); });
    await waitFor(() => expect(result.current.view.data).toMatchObject({ month: JAN, unallocatedCents: AFTER }));
    expect(readsOf(JAN)).toBe(2);
    expect(qc.getQueryData<BudgetMonth>(keys.budget('home', DEC, 'month', 'now'))?.unallocatedCents).toBe(AFTER);
  });
});
