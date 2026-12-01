import { useEffect, useRef } from 'react';
import { useLocation, useNavigate } from 'react-router-dom';
import { hashKey, useQueryClient } from '@tanstack/react-query';
import type { Budget } from '../api/types';
import { onBudgetGone } from '../api/budgetGone';
import { budgetIdOf, forgetBudget } from '../budgets/paths';
import { keys } from '../queries';
import { useToast } from '../ui/Toast';
import { useUndoHistory } from './UndoProvider';

/**
 * A budget answered `budget_not_found` (SPEC 4.10): it was deleted, or this person can no longer see it. Everything
 * cached under `['b', id]` is dropped, and so is its undo history, it is forgotten as the last-opened budget, the budget list is read again, and if
 * the page is one of that budget's the browser goes to `/` (which opens another budget, or says there is none). Any
 * other 404 is an ordinary missing row and never reaches here. Each budget is handled once per page address, until
 * `GET /budgets` lists it again (it was given back).
 */
export function useBudgetGone() {
  const qc = useQueryClient();
  const navigate = useNavigate();
  const toast = useToast();
  const { dropBudget } = useUndoHistory();
  const { pathname } = useLocation();
  const here = useRef(pathname);
  here.current = pathname;
  // Several requests can be refused at once: each budget is handled once, until the page changes.
  const handled = useRef(new Set<string>());
  useEffect(() => { handled.current.clear(); }, [pathname]);
  // A budget the list has again was given back, so a later refusal for it is a new removal, even on the same page.
  useEffect(() => qc.getQueryCache().subscribe((event) => {
    if (event.type !== 'updated' || event.action.type !== 'success' || !handled.current.size) return;
    if (event.query.queryHash !== hashKey(keys.budgets)) return;
    const listed = event.query.state.data as Budget[] | undefined;
    for (const b of listed ?? []) handled.current.delete(b.id);
  }), [qc]);

  useEffect(() => onBudgetGone((budgetId) => {
    if (handled.current.has(budgetId)) return;
    handled.current.add(budgetId);
    forgetBudget(budgetId);
    dropBudget(budgetId);
    const leaving = budgetIdOf(here.current) === budgetId;
    if (leaving) {
      navigate('/', { replace: true });
      toast('That budget is no longer there, or you no longer have access to it.');
    }
    void qc.invalidateQueries({ queryKey: keys.budgets });
    // After the page has left, so nothing still on screen asks for the budget again.
    setTimeout(() => qc.removeQueries({ queryKey: keys.b(budgetId) }), 0);
  }), [qc, navigate, toast, dropBudget]);
}
