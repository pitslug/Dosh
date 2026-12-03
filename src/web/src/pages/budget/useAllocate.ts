import { useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../../api';
import type { BudgetCategory } from '../../api/types';
import { canAllocate } from '../../budget/logic';
import type { WriteTarget } from '../../budget/target';
import { monthName } from '../../dates';
import { UNDO_TEXT } from '../../labels';
import { formatMoney, parseAmountEntry } from '../../money';
import { keys, useInvalidateMoney } from '../../queries';
import { budgetUndoPage } from '../../register/undo';
import { useUndoHistory } from '../../shell/UndoProvider';
import { useToast } from '../../ui/Toast';

export interface Allocate {
  /** Where writes go: the month on screen, or null while another month loads (editing is then disabled). */
  target: WriteTarget | null;
  /** Which cell is being typed into, as "where:categoryId". */
  editing: string | null;
  setEditing: (key: string | null) => void;
  commit: (category: BudgetCategory, text: string) => void;
  /** Sets the allocation to an exact figure (a quick funding choice). */
  setTo: (category: BudgetCategory, cents: number) => void;
  /** Whether money may be allocated to a category, judged from the budget as the server sent it, hidden rows included. */
  mayAllocate: (category: BudgetCategory) => boolean;
}

/** Saves a typed allocation ("+23.15", "-10", "450") to the month on screen. */
export function useAllocate(target: WriteTarget | null, mayAllocate: (category: BudgetCategory) => boolean = canAllocate): Allocate {
  const [editing, setEditing] = useState<string | null>(null);
  const toast = useToast();
  const qc = useQueryClient();
  const invalidate = useInvalidateMoney();
  const history = useUndoHistory();

  function commit(c: BudgetCategory, text: string) {
    setEditing(null);
    if (!target) return toast('Wait for the month to load, then try again.');
    // An emptied box means nothing allocated, not an amount that cannot be read (owner, 3 December 2026).
    const next = text.trim() ? parseAmountEntry(text, c.figures.allocatedCents) : 0;
    if (next === null) return toast('Could not read that amount');
    setTo(c, next);
  }

  function setTo(c: BudgetCategory, next: number) {
    setEditing(null);
    if (!target) return toast('Wait for the month to load, then try again.');
    const delta = next - c.figures.allocatedCents;
    if (!delta) return;
    // The budget, month, scale and mode all come from the figures on screen, never the address (SPEC 4.10).
    const { budgetId, month, scale, mode } = target;
    // The step's words are the figure it was set to, in the month on screen (SPEC 4.14).
    history.track(budgetUndoPage(budgetId), () => api.forBudget(budgetId).setAllocation(month, c.id, next, scale, mode),
      (updated) => ({ id: updated.undoStepId, label: UNDO_TEXT.setTo(c.name, formatMoney(next), monthName(month)) }))
      .then((updated) => {
        // The answer is the month as it now stands: show it at once, so a second quick edit starts from the new figure.
        // Its step id stays out of the cache, as a GET's would (undo history lives only in UndoProvider).
        qc.setQueryData(keys.budget(updated.budgetId, updated.month, updated.scale, updated.mode), { ...updated, undoStepId: null });
        toast(`${c.name}: ${delta > 0 ? 'added ' + formatMoney(delta) : 'took back ' + formatMoney(-delta)}, now ${formatMoney(next)}`);
        return invalidate(updated.budgetId);
      })
      .catch((e: unknown) => toast(errorText(e)));
  }

  return { target, editing, setEditing, commit, setTo, mayAllocate };
}
