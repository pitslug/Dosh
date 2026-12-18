import { useCallback, useEffect, useState } from 'react';
import type { GettingStarted } from '../../api/types';
import { gettingStartedKey } from '../../budgets/paths';

/** Why the card has gone for a budget in this browser: every step was done once, or Skip was pressed. */
export type StartGone = 'done' | 'hidden';

function load(key: string): StartGone | null {
  try {
    const v = localStorage.getItem(key);
    return v === 'done' || v === 'hidden' ? v : null;
  } catch {
    return null;
  }
}

/** Whether all five steps are done, from the server's facts alone. */
export const allStepsDone = (g: GettingStarted): boolean => g.accounts && g.pay && g.envelopes && g.everyDollarHasAJob && g.spending;

/**
 * Whether the Getting started card shows for a budget (SPEC 4.38): only while the server sends its facts (null for a budget
 * that is not new), until all five are done
 * once or Skip is pressed; either is kept in this browser per budget, so a later month with money unallocated never brings
 * it back. A stored value it does not know reads as nothing.
 */
export function useGettingStarted(budgetId: string, facts: GettingStarted | null | undefined): [show: boolean, skip: () => void] {
  const key = gettingStartedKey(budgetId);
  // What this page stored last; another budget's, or nothing yet, reads the browser's copy.
  const [stored, setStored] = useState<{ key: string; gone: StartGone } | null>(null);
  const gone = stored?.key === key ? stored.gone : load(key);
  const done = !!facts && allStepsDone(facts);
  const store = useCallback((value: StartGone) => {
    try { localStorage.setItem(key, value); } catch { /* private mode */ }
    setStored({ key, gone: value });
  }, [key]);
  useEffect(() => { if (done && !gone) store('done'); }, [done, gone, store]);
  const skip = useCallback(() => store('hidden'), [store]);
  return [!!facts && !done && !gone, skip];
}
