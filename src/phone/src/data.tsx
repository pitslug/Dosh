import { createContext, useContext, useEffect, useRef, useState } from 'react';
import { AppState } from 'react-native';
import { focusManager, QueryClient, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError, type Api } from '../../web/src/api/api';
import type { Budget, BudgetMonth, Id, IsoMonth, Me } from '../../web/src/api/types';
import { toIsoMonth } from '../../web/src/dates';
import { refreshAfterWrite } from '../../web/src/refresh';
import { wasRefused } from './refused';

/**
 * Figures are held in memory only (docs/SPEC.md 4.41): nothing here is written to the phone. Every key of a budget's data
 * starts with that budget, so one refresh after a write reads them all again.
 */
export const keys = {
  budgets: ['budgets'] as const,
  all: (budgetId: Id) => ['b', budgetId] as const,
  month: (budgetId: Id, month: IsoMonth) => ['b', budgetId, 'month', month] as const,
  categoryTransactions: (budgetId: Id, categoryId: Id) => ['b', budgetId, 'categoryTransactions', categoryId] as const,
};

export const makeClient = () => new QueryClient({
  defaultOptions: { queries: { staleTime: 30_000, networkMode: 'always', retry: (failures, e) => !(e instanceof ApiError) && failures < 1, retryDelay: 500 } },
});

const thisMonth = (): IsoMonth => toIsoMonth(new Date());

/**
 * The phone's own month, as the website goes by its browser's day. Looked at each minute, and on coming back to the app, which
 * also reads again what is on screen when it is old.
 */
export function useThisMonth(): IsoMonth {
  const [month, setMonth] = useState(thisMonth);
  useEffect(() => {
    const look = () => setMonth(thisMonth());
    const heard = AppState.addEventListener('change', (state) => { focusManager.setFocused(state === 'active'); look(); });
    const timer = setInterval(look, 60_000);
    return () => { heard.remove(); clearInterval(timer); };
  }, []);
  return month;
}

export interface Said { text: string; undo?: { budgetId: Id; stepId: Id } }
export interface Signed {
  api: Api;
  me: Me;
  budget: Budget;
  /** Whether the person may change this budget (docs/SPEC.md 4.39): nothing that changes it is drawn otherwise. */
  mayEdit: boolean;
  month: IsoMonth;
  say: (said: Said) => void;
  /**
   * Takes the one place for a change on its way, or answers false while another holds it; `free` gives it back. It belongs to
   * the person, not to a sheet. While it is held (`saving`) no sheet that moves money opens, so none is left holding the same
   * change ready to send again when the first is done.
   */
  saving: boolean;
  hold: () => boolean;
  free: () => void;
}
export const SignedContext = createContext<Signed | null>(null);
export function useSigned(): Signed {
  const signed = useContext(SignedContext);
  if (!signed) throw new Error('no one is signed in here');
  return signed;
}

export function useMonth() {
  const { api, budget, month } = useSigned();
  return useQuery({ queryKey: keys.month(budget.id, month), queryFn: () => api.forBudget(budget.id).getBudget(month, 'month', 'now') });
}
export function useCategoryTransactions(categoryId: Id) {
  const { api, budget } = useSigned();
  return useQuery({ queryKey: keys.categoryTransactions(budget.id, categoryId), queryFn: () => api.forBudget(budget.id).categoryTransactions(categoryId, 50) });
}

export const NO_ANSWER = 'No answer from your server. Check your budget before trying again.';
export const STILL_SAVING = 'Your last change is still being saved.';

/** What a write answered: the month as it now stands, when it gives one, the words for it, and its undo step. */
export interface Done { month?: BudgetMonth; words: string; stepId: Id | null }

/**
 * Sends a change of the budget on screen. One at a time for the person, whatever sheets come and go; the sheet it came from
 * closes only once the server has said yes, and only if it is still the one open (`send` answers true). With no answer the
 * change may still have been saved (docs/SPEC.md 4.41): the figures are read again and nothing is sent twice.
 */
export function useWrite(budgetId: Id) {
  const qc = useQueryClient();
  const { say, hold, free } = useSigned();
  const here = useRef(true);
  useEffect(() => { here.current = true; return () => { here.current = false; }; }, []);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  async function send(ask: () => Promise<Done>): Promise<boolean> {
    if (!hold()) return false; // a second press of this sheet's own button: `busy` already shows
    setBusy(true);
    setProblem('');
    try {
      const done = await ask();
      const { month } = done;
      void refreshAfterWrite(qc, budgetId, [keys.all(budgetId)], month && (() => qc.setQueryData(keys.month(budgetId, month.month), { ...month, undoStepId: null }))).catch(() => undefined);
      say({ text: done.words, undo: done.stepId ? { budgetId, stepId: done.stepId } : undefined });
      return here.current;
    } catch (e) {
      const refused = wasRefused(e);
      if (!refused) void refreshAfterWrite(qc, budgetId, [keys.all(budgetId)]).catch(() => undefined);
      const words = refused ? e.message : NO_ANSWER;
      if (here.current) setProblem(words); else say({ text: words });
      return false;
    } finally {
      free();
      if (here.current) setBusy(false);
    }
  }
  return { send, busy, problem };
}

/** Undoes one step, answering the words for it. A lost answer is asked again once: a repeat of an undo changes nothing (docs/SPEC.md 4.14). */
export async function undoStep(api: Api, qc: QueryClient, undo: { budgetId: Id; stepId: Id }): Promise<string> {
  const ask = () => api.forBudget(undo.budgetId).undoStep(undo.stepId);
  let words = 'Undone';
  try {
    await ask().catch((e: unknown) => { if (wasRefused(e)) throw e; return ask(); });
  } catch (e) {
    words = wasRefused(e) ? e.message : NO_ANSWER;
  }
  void refreshAfterWrite(qc, undo.budgetId, [keys.all(undo.budgetId)]).catch(() => undefined);
  return words;
}
