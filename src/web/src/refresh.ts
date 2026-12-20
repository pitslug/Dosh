// The refresh after a write, shared with the phone app (SPEC 4.41), so it names no package: a query client is what has these two.

export interface Reads {
  cancelQueries(filters: { queryKey: readonly unknown[] }): Promise<unknown>;
  invalidateQueries(filters: { queryKey: readonly unknown[] }): Promise<unknown>;
}

/** Each budget's latest refresh after a write, by query client: its number and the promise that ends when it lands. */
const refreshes = new WeakMap<Reads, Map<string, { generation: number; done: Promise<unknown> }>>();

/**
 * The one way data is refreshed after a write (owner, 3 December 2026), for the registers, the moves list and the budget
 * page alike. First every read still running under a key in `stale` is cancelled, so a read begun before the write can
 * neither be joined by the refresh nor land afterwards as if current: a cancelled read goes back to its state before it
 * began (`revert`: its data, or none, never an error), and the invalidation that follows reads an active key again from
 * the start. (TanStack joins, never restarts, a read in flight that has no data yet, such as a month never shown before.)
 * Then `answer` runs, if given: a write that answers with what now stands (the budget page's month, `useAllocate`,
 * `useMove`, `useFundPeriod`) puts it into the cache there, after the cancel, so no revert can put back figures from
 * before the write. Then `stale` is invalidated and its active reads awaited; the answer stays on screen meanwhile.
 *
 * The wait ends only when the LATEST refresh for the budget has landed: a later write's refresh cancels this one's reads
 * part way, so this one then waits for that one (a per-budget refresh generation), and a row never opens on rows from
 * before a write.
 */
export async function refreshAfterWrite(qc: Reads, budgetId: string, stale: readonly (readonly unknown[])[], answer?: () => void): Promise<void> {
  const byBudget = refreshes.get(qc) ?? new Map<string, { generation: number; done: Promise<unknown> }>();
  refreshes.set(qc, byBudget);
  const generation = (byBudget.get(budgetId)?.generation ?? 0) + 1;
  const done = (async () => {
    await Promise.all(stale.map((queryKey) => qc.cancelQueries({ queryKey })));
    answer?.();
    await Promise.all(stale.map((queryKey) => qc.invalidateQueries({ queryKey })));
  })();
  byBudget.set(budgetId, { generation, done });
  await done;
  for (let seen = generation; ;) {
    const latest = byBudget.get(budgetId);
    if (!latest || latest.generation === seen) return;
    seen = latest.generation;
    await latest.done;
  }
}
