import { useRef } from 'react';
import { api, errorText } from '../../api';
import type { BudgetCategory, FundPeriodRequest } from '../../api/types';
import type { WriteTarget } from '../../budget/target';
import { monthName } from '../../dates';
import { UNDO_TEXT } from '../../labels';
import { formatMoney } from '../../money';
import { useInvalidateMoney } from '../../queries';
import { budgetUndoPage } from '../../register/undo';
import { useUndoHistory } from '../../shell/UndoProvider';
import { useToast } from '../../ui/Toast';

/**
 * Funds the month on screen (SPEC 4.6, "Fund a period"): the Now box to Needed, the Plan box to Plan. The month and mode
 * come from the figures on screen; the server works out what to add. One undo step per press; a press while the
 * last one for that category is still on its way sends nothing.
 */
export function useFundPeriod(target: WriteTarget | null) {
  const toast = useToast();
  const invalidate = useInvalidateMoney();
  const history = useUndoHistory();
  const sending = useRef(new Set<string>());

  return function fund(c: BudgetCategory, to: FundPeriodRequest['to']) {
    if (!target) return toast('Wait for the month to load, then try again.');
    if (sending.current.has(c.id)) return;
    sending.current.add(c.id);
    // The read's own month, scale and mode (the table reads the month only, owner, 3 December 2026).
    const { budgetId, month, scale, mode } = target;
    history.track(budgetUndoPage(budgetId), () => api.forBudget(budgetId).fundPeriod(month, { categoryId: c.id, scale, to }, mode),
      (r) => ({ id: r.undoStepId, label: UNDO_TEXT.fundedPeriod(formatMoney(r.allocatedCents), c.name, monthName(month)) }))
      .then((r) => {
        toast(r.allocatedCents ? `${c.name}: added ${formatMoney(r.allocatedCents)}` : `${c.name}: nothing to add`);
        // As after an allocation: the refresh shows the month as it now stands.
        return invalidate(budgetId, r.month);
      })
      .catch((e: unknown) => toast(errorText(e)))
      .finally(() => sending.current.delete(c.id));
  };
}
