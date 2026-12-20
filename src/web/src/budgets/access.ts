import { createContext, useContext } from 'react';
import { useQuery } from '@tanstack/react-query';
import type { Budget } from '../api/types';
import { budgetsQuery } from '../queries';
import { useMaybeBudgetId } from './scope';

/** Whether the person may change the budget in the address. `unknown`: the budget list has not answered, or does not hold it. */
export type CanEdit = 'yes' | 'no' | 'unknown';

/** What the budget list says of one budget. */
export function canEditIn(budgets: readonly Budget[] | undefined, budgetId: string | null): CanEdit {
  const canEdit = budgets?.find((b) => b.id === budgetId)?.canEdit;
  return canEdit === true ? 'yes' : canEdit === false ? 'no' : 'unknown';
}

/** The open budget's answer, read once by `BudgetFrame` for every component in its pages. Null outside the frame. */
export const CanEditScope = createContext<CanEdit | null>(null);

/**
 * Whether the person may change the open budget (SPEC 4.39), from the cached `GET /budgets` alone. The server is the guard;
 * this only leaves out what it would refuse. While it is not known nothing that changes the budget is drawn, but nothing says
 * View only and nobody is sent elsewhere: only `no` does that.
 *
 * In a budget's pages it is the frame's one answer, so asking costs no read of the list; a component drawn without the frame
 * watches the list itself. Something repeated for every row takes `mayEdit` from its parent all the same.
 */
export function useCanEdit(): CanEdit {
  const framed = useContext(CanEditScope);
  const budgetId = useMaybeBudgetId();
  const { data } = useQuery({ ...budgetsQuery, enabled: framed === null, subscribed: framed === null });
  return framed ?? canEditIn(data, budgetId);
}

/** Whether to draw what changes the open budget: only when it is known that the person may. */
export const useMayEdit = (): boolean => useCanEdit() === 'yes';
