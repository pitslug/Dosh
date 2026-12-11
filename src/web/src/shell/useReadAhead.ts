import { useEffect } from 'react';
import { useQueryClient, type QueryClient } from '@tanstack/react-query';
import { keys, REGISTER_KEPT_MS, registerQuery, useAccounts } from '../queries';
import { storedRegisterQuery } from '../pages/account/useRegisterView';

/** How long to wait before reading, where the browser cannot say it is idle, and between looks while another read runs. */
export const QUIET_MS = 2000;
const LOOK_AGAIN_MS = 250;
/** An account read this lately is not read ahead again, though a write has made its rows stale: its page reads them again when opened. */
const READ_LATELY_MS = 5 * 60_000;

/** Waits for a quiet moment: the browser idle (or `QUIET_MS`), and no read of the person's running. */
async function quiet(qc: QueryClient, stopped: () => boolean): Promise<void> {
  do {
    await new Promise<void>((resolve) => {
      if (typeof window.requestIdleCallback === 'function') window.requestIdleCallback(() => resolve());
      else setTimeout(resolve, QUIET_MS);
    });
    if (stopped() || !qc.isFetching()) return;
    await new Promise((resolve) => setTimeout(resolve, LOOK_AGAIN_MS));
  } while (!stopped());
}

/**
 * Reads each open account's register before its page is opened (SPEC 4.26), so opening it shows its rows at once: one at a
 * time, under the key its page will use (its stored filter), only in a quiet moment, and only one not read in the last five minutes.
 * It stops when the budget's pages are left, as signing out does (the session has ended before the cache is cleared, so a read
 * caught between brings nothing back), and a read that fails says nothing. It starts again
 * only when the list of open accounts changes, never because a write refreshed their figures.
 */
export function useReadAhead(budgetId: string) {
  const qc = useQueryClient();
  const { data: accounts } = useAccounts(budgetId);
  // Tracking accounts have no register.
  const ids = (accounts ?? []).filter((a) => !a.isClosed && a.group !== 'tracking').map((a) => a.id).join(' ');
  useEffect(() => {
    if (!ids) return undefined;
    let left = false;
    const stopped = () => left;
    void (async () => {
      for (const id of ids.split(' ')) {
        await quiet(qc, stopped);
        if (stopped()) return;
        const query = storedRegisterQuery(budgetId, id);
        const read = qc.getQueryState(keys.register(budgetId, id, query))?.dataUpdatedAt ?? 0;
        if (Date.now() - read < READ_LATELY_MS) continue;
        await qc.prefetchQuery({ ...registerQuery(budgetId, id, query), gcTime: REGISTER_KEPT_MS });
      }
    })();
    return () => { left = true; };
  }, [qc, budgetId, ids]);
}
