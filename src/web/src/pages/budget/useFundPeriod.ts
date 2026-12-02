import { useRef } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../../api';
import type { BudgetCategory, FundPeriodRequest, PeriodPart } from '../../api/types';
import type { WriteTarget } from '../../budget/target';
import { monthName } from '../../dates';
import { UNDO_TEXT } from '../../labels';
import { formatMoney } from '../../money';
import { keys, useInvalidateMoney } from '../../queries';
import { budgetUndoPage } from '../../register/undo';
import { useUndoHistory } from '../../shell/UndoProvider';
import { useToast } from '../../ui/Toast';
import { partsText } from '../../budget/logic';

/** "December and January": the months a period's parts went to, from the server's answer. */
const monthsOf = (parts: PeriodPart[]) => parts.map((p) => monthName(p.month)).join(' and ');

/**
 * Funds the period on screen (SPEC 4.6, "Fund a period"): the Now box to Needed, the Plan box to Plan. The month, scale and
 * mode come from the figures on screen; the server works out what to add. One undo step per press; a press while the
 * last one for that category is still on its way sends nothing.
 */
export function useFundPeriod(target: WriteTarget | null) {
  const toast = useToast();
  const qc = useQueryClient();
  const invalidate = useInvalidateMoney();
  const history = useUndoHistory();
  const sending = useRef(new Set<string>());

  return function fund(c: BudgetCategory, to: FundPeriodRequest['to']) {
    if (!target) return toast('Wait for the month to load, then try again.');
    if (sending.current.has(c.id)) return;
    sending.current.add(c.id);
    const { budgetId, month, scale, mode } = target;
    history.track(budgetUndoPage(budgetId), () => api.forBudget(budgetId).fundPeriod(month, { categoryId: c.id, scale, to }, mode),
      (r) => ({ id: r.undoStepId, label: UNDO_TEXT.fundedPeriod(formatMoney(r.allocatedCents), c.name, monthsOf(r.parts)) }))
      .then((r) => {
        // As after an allocation: the month as it now stands, its step id kept out of the cache.
        qc.setQueryData(keys.budget(r.month.budgetId, r.month.month, r.month.scale, r.month.mode), { ...r.month, undoStepId: null });
        const across = r.parts.length > 1 ? ` (${partsText(r.parts)})` : '';
        toast(r.allocatedCents ? `${c.name}: added ${formatMoney(r.allocatedCents)}${across}` : `${c.name}: nothing to add`);
        return invalidate(budgetId);
      })
      .catch((e: unknown) => toast(errorText(e)))
      .finally(() => sending.current.delete(c.id));
  };
}
