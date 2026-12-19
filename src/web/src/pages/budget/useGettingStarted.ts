import { useCallback, useEffect, useState } from 'react';
import { useLocation, useNavigate } from 'react-router-dom';
import type { GettingStarted } from '../../api/types';
import { gettingStartedKey, reopensGettingStarted } from '../../budgets/paths';

/** Why the card has gone for a budget in this browser: every step was done once, or it was skipped or closed. */
export type StartGone = 'done' | 'hidden';

function load(key: string): StartGone | null {
  try {
    const v = localStorage.getItem(key);
    return v === 'done' || v === 'hidden' ? v : null;
  } catch {
    return null;
  }
}

/** Whether all six steps are done, from the server's facts alone. */
export const allStepsDone = (g: GettingStarted): boolean => g.accounts && g.pay && g.envelopes && g.needs && g.allocated && g.spending;

export interface GettingStartedState {
  show: boolean;
  /** Above zero while the card was brought back from the budget menu: how many times it was asked for, so each moves the focus. */
  reopened: number;
  /** Skip, or Close on a card brought back: it does not come back by itself in this browser. */
  putAway: () => void;
}

/**
 * Whether the Getting started card shows for a budget (SPEC 4.38): on any budget until all six steps are done once or it is
 * put away, both kept in this browser per budget, so nothing undone later brings it back by itself; and whenever Getting
 * started in the budget menu asks for it, done or not, until it is closed or the page is left (with steps still to do it then
 * suggests itself as before). A stored value it does not know reads as nothing.
 */
export function useGettingStarted(budgetId: string, facts: GettingStarted | undefined): GettingStartedState {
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

  // The menu's link carries the ask in the history entry; it is taken once and cleared, so a reload or Back does not repeat it.
  const { pathname, search, state } = useLocation();
  const navigate = useNavigate();
  const [asked, setAsked] = useState<{ budgetId: string; times: number } | null>(null);
  const asks = reopensGettingStarted(state);
  useEffect(() => {
    if (!asks) return;
    // Wanted again after Skip: with steps left it stays through a visit to another page, until Close or Skip.
    if (load(key) === 'hidden') {
      try { localStorage.removeItem(key); } catch { /* private mode */ }
      setStored(null);
    }
    setAsked((a) => ({ budgetId, times: (a?.times ?? 0) + 1 }));
    navigate(pathname + search, { replace: true, state: null });
  }, [asks, budgetId, key, navigate, pathname, search]);
  const reopened = asked?.budgetId === budgetId ? asked.times : 0;

  const putAway = useCallback(() => {
    setAsked(null);
    if (!gone) store('hidden');
  }, [gone, store]);
  return { show: !!facts && (reopened > 0 || (!done && !gone)), reopened, putAway };
}
