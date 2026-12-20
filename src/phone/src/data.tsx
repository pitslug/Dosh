import { createContext, useContext, useEffect, useRef, useState } from 'react';
import { AppState } from 'react-native';
import { focusManager, QueryClient, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError, type Api } from '../../web/src/api/api';
import type { Budget, BudgetMonth, Id, IsoMonth, Me } from '../../web/src/api/types';
import { toIsoMonth } from '../../web/src/dates';
import { refreshAfterWrite } from '../../web/src/refresh';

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

/** Coming back to the app reads again what is on screen, when it is old. */
export function useReadOnReturn() {
  useEffect(() => {
    const heard = AppState.addEventListener('change', (state) => focusManager.setFocused(state === 'active'));
    return () => heard.remove();
  }, []);
}

export interface Said { text: string; undo?: { budgetId: Id; stepId: Id } }
export interface Signed {
  api: Api;
  me: Me;
  budget: Budget;
  /** Whether the person may change this budget (docs/SPEC.md 4.39): nothing that changes it is drawn otherwise. */
  mayEdit: boolean;
  say: (said: Said) => void;
}
export const SignedContext = createContext<Signed | null>(null);
export function useSigned(): Signed {
  const signed = useContext(SignedContext);
  if (!signed) throw new Error('no one is signed in here');
  return signed;
}

/** The phone's own month, as the website goes by its browser's day. Read afresh on every draw, so midnight moves it. */
export const thisMonth = (): IsoMonth => toIsoMonth(new Date());

export function useMonth() {
  const { api, budget } = useSigned();
  const month = thisMonth();
  return useQuery({ queryKey: keys.month(budget.id, month), queryFn: () => api.forBudget(budget.id).getBudget(month, 'month', 'now') });
}
export function useCategoryTransactions(categoryId: Id) {
  const { api, budget } = useSigned();
  return useQuery({ queryKey: keys.categoryTransactions(budget.id, categoryId), queryFn: () => api.forBudget(budget.id).categoryTransactions(categoryId, 50) });
}

export const NO_ANSWER = 'No answer from your server. Check your budget before trying again.';

/** What a write answered: the month as it now stands, when it gives one, the words for it, and its undo step. */
export interface Done { month?: BudgetMonth; words: string; stepId: Id | null }

/**
 * Sends a change of the budget on screen. One at a time; the sheet it came from closes only once the server has said yes. With
 * no answer the change may still have been saved (docs/SPEC.md 4.41): the figures are read again and nothing is sent twice.
 */
export function useWrite(budgetId: Id) {
  const qc = useQueryClient();
  const { say } = useSigned();
  const sending = useRef(false);
  const here = useRef(true);
  useEffect(() => { here.current = true; return () => { here.current = false; }; }, []);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  async function send(ask: () => Promise<Done>): Promise<boolean> {
    if (sending.current) return false;
    sending.current = true;
    setBusy(true);
    setProblem('');
    try {
      const done = await ask();
      const { month } = done;
      void refreshAfterWrite(qc, budgetId, [keys.all(budgetId)], month && (() => qc.setQueryData(keys.month(budgetId, month.month), { ...month, undoStepId: null }))).catch(() => undefined);
      say({ text: done.words, undo: done.stepId ? { budgetId, stepId: done.stepId } : undefined });
      return true;
    } catch (e) {
      if (!(e instanceof ApiError)) void refreshAfterWrite(qc, budgetId, [keys.all(budgetId)]).catch(() => undefined);
      if (here.current) setProblem(e instanceof ApiError ? e.message : NO_ANSWER);
      else say({ text: e instanceof ApiError ? e.message : NO_ANSWER });
      return false;
    } finally {
      sending.current = false;
      if (here.current) setBusy(false);
    }
  }
  return { send, busy, problem };
}

/** Undoes one step. A lost answer is asked again once: a repeat of an undo changes nothing (docs/SPEC.md 4.14). */
export async function undoStep(api: Api, qc: QueryClient, undo: { budgetId: Id; stepId: Id }): Promise<string> {
  const ask = () => api.forBudget(undo.budgetId).undoStep(undo.stepId);
  let words = 'Undone';
  try {
    await ask().catch((e: unknown) => { if (e instanceof ApiError) throw e; return ask(); });
  } catch (e) {
    words = e instanceof ApiError ? e.message : NO_ANSWER;
  }
  await refreshAfterWrite(qc, undo.budgetId, [keys.all(undo.budgetId)]).catch(() => undefined);
  return words;
}
