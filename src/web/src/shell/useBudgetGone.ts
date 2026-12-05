import { useEffect, useRef } from 'react';
import { useLocation, useNavigate } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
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
 * `GET /budgets` lists it again (it was given back). Whether it is listed is read from the cached budget list, the one
 * source: handling takes the budget out of it at once (the re-read it starts then says the same, or gives it back), so a
 * refusal while it is out of the list, on the page that handled it, is the same one.
 */
export function useBudgetGone() {
  const qc = useQueryClient();
  const navigate = useNavigate();
  const toast = useToast();
  const { dropBudget } = useUndoHistory();
  const { pathname } = useLocation();
  const here = useRef(pathname);
  here.current = pathname;
  // Several requests can be refused at once: each budget is handled once on a page, while the budget list lacks it.
  const handledHere = useRef(new Set<string>());
  useEffect(() => { handledHere.current.clear(); }, [pathname]);

  useEffect(() => onBudgetGone((budgetId) => {
    // A budget the list has again was given back, so a refusal for it is a new removal, even on the same page.
    const listed = qc.getQueryData<Budget[]>(keys.budgets)?.some((b) => b.id === budgetId) ?? false;
    if (handledHere.current.has(budgetId) && !listed) return;
    handledHere.current.add(budgetId);
    if (listed) qc.setQueryData<Budget[]>(keys.budgets, (list) => list?.filter((b) => b.id !== budgetId));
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
