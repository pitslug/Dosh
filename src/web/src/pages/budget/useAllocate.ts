import { useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../../api';
import type { BudgetCategory } from '../../api/types';
import type { WriteTarget } from '../../budget/target';
import { formatMoney, parseAmountEntry } from '../../money';
import { keys, useInvalidateMoney } from '../../queries';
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
}

/** Saves a typed allocation ("+23.15", "-10", "450") to the month on screen. */
export function useAllocate(target: WriteTarget | null): Allocate {
  const [editing, setEditing] = useState<string | null>(null);
  const toast = useToast();
  const qc = useQueryClient();
  const invalidate = useInvalidateMoney();

  function commit(c: BudgetCategory, text: string) {
    setEditing(null);
    if (!target) return toast('Wait for the month to load, then try again.');
    const next = parseAmountEntry(text, c.figures.allocatedCents);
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
    api.forBudget(budgetId).setAllocation(month, c.id, next, scale, mode)
      .then((updated) => {
        // The answer is the month as it now stands: show it at once, so a second quick edit starts from the new figure.
        qc.setQueryData(keys.budget(updated.budgetId, updated.month, updated.scale, updated.mode), updated);
        toast(`${c.name}: ${delta > 0 ? 'added ' + formatMoney(delta) : 'took back ' + formatMoney(-delta)}, now ${formatMoney(next)}`);
        return invalidate(updated.budgetId);
      })
      .catch((e: unknown) => toast(errorText(e)));
  }

  return { target, editing, setEditing, commit, setTo };
}
