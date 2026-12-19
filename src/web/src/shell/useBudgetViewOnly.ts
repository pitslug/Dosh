import { useCallback, useEffect, useRef } from 'react';
import { useLocation } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import type { Budget } from '../api/types';
import { onBudgetViewOnly } from '../api/budgetViewOnly';
import { budgetIdOf } from '../budgets/paths';
import { keys, useBudgets } from '../queries';
import { useToast } from '../ui/Toast';

/** The server's words (`budget_view_only`), for a reduction that a read of the list finds before any request is refused. */
export const VIEW_ONLY_WORDS = 'You can only view this budget.';

/**
 * The person's access to a budget reduced to view only while a page was open (SPEC 4.39), however it is found: a request refused
 * `budget_view_only`, or a read of the budget list that says so of the open budget. The words are said once for one reduction, as a
 * toast, since what was open closes with the page (`BudgetFrame`); again only after the list has said they may edit. A refusal also
 * turns the cached list view only at once, which redraws the page, and reads it again.
 */
export function useBudgetViewOnly() {
  const qc = useQueryClient();
  const toast = useToast();
  const { pathname } = useLocation();
  const { data: budgets } = useBudgets();
  const said = useRef(new Set<string>());
  const say = useCallback((budgetId: string, words: string) => {
    said.current.add(budgetId);
    toast(words);
  }, [toast]);

  useEffect(() => onBudgetViewOnly((budgetId, words) => {
    const editing = qc.getQueryData<Budget[]>(keys.budgets)?.some((b) => b.id === budgetId && b.canEdit) ?? false;
    if (said.current.has(budgetId) && !editing) return;
    say(budgetId, words);
    qc.setQueryData<Budget[]>(keys.budgets, (list) => list?.map((b) => (b.id === budgetId ? { ...b, canEdit: false } : b)));
    void qc.invalidateQueries({ queryKey: keys.budgets });
  }), [qc, say]);

  // The budgets the list last said could be edited, so a reduction is told from a budget only ever viewed.
  const could = useRef(new Set<string>());
  const open = useRef(pathname);
  open.current = pathname;
  useEffect(() => {
    const here = budgetIdOf(open.current);
    for (const b of budgets ?? []) {
      if (b.canEdit) { could.current.add(b.id); said.current.delete(b.id); }
      else if (could.current.delete(b.id) && b.id === here && !said.current.has(b.id)) say(b.id, VIEW_ONLY_WORDS);
    }
  }, [budgets, say]);
}
