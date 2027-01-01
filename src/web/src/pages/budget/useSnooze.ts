import { useRef } from 'react';
import { api, errorText } from '../../api';
import type { BudgetCategory } from '../../api/types';
import { isSnoozed } from '../../budget/logic';
import type { WriteTarget } from '../../budget/target';
import { monthName } from '../../dates';
import { SNOOZE_TEXT } from '../../labels';
import { useInvalidateMoney } from '../../queries';
import { useToast } from '../../ui/Toast';

/**
 * Snoozes a category's need for the month on screen, or ends its snooze (SPEC 4.47): whichever it is not now. No undo step:
 * it moves no money, and the control that did it undoes it. A press while the last one for that category and month is still on
 * its way sends nothing and says so.
 */
export function useSnooze(target: WriteTarget | null) {
  const toast = useToast();
  const invalidate = useInvalidateMoney();
  const sending = useRef(new Set<string>());

  return function snooze(c: BudgetCategory) {
    if (!target) return toast('Wait for the month to load, then try again.');
    const { budgetId, month, scale, mode } = target, to = !isSnoozed(c), key = `${budgetId}|${month}|${c.id}`;
    if (sending.current.has(key)) return toast(SNOOZE_TEXT.onWay(c.name));
    sending.current.add(key);
    api.forBudget(budgetId).snoozeNeed(month, c.id, to, scale, mode)
      // Free from the answer on, not the refresh: Unsnooze straight after Snooze is a press of its own.
      .finally(() => sending.current.delete(key))
      .then((updated) => {
        toast(to ? SNOOZE_TEXT.snoozed(c.name, monthName(month)) : SNOOZE_TEXT.unsnoozed(c.name));
        return invalidate(budgetId, updated);
      })
      .catch((e: unknown) => toast(errorText(e)));
  };
}
