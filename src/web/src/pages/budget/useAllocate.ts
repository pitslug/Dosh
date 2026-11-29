import { useState } from 'react';
import { api, errorText } from '../../api';
import type { BudgetCategory, IsoMonth, Mode, Scale } from '../../api/types';
import { formatMoney, parseAmountEntry } from '../../money';
import { useInvalidateMoney } from '../../queries';
import { useToast } from '../../ui/Toast';

export interface Allocate {
  /** Which cell is being typed into, as "where:categoryId". */
  editing: string | null;
  setEditing: (key: string | null) => void;
  commit: (category: BudgetCategory, text: string) => void;
}

/** Saves a typed allocation ("+23.15", "-10", "450") for the month. Allocated is always the month's figure. */
export function useAllocate(month: IsoMonth, scale: Scale, mode: Mode): Allocate {
  const [editing, setEditing] = useState<string | null>(null);
  const toast = useToast();
  const invalidate = useInvalidateMoney();

  function commit(c: BudgetCategory, text: string) {
    setEditing(null);
    const current = c.figures.allocatedCents;
    const next = parseAmountEntry(text, current);
    if (next === null) return toast('Could not read that amount');
    const delta = next - current;
    if (!delta) return;
    api.setAllocation(month, c.id, next, scale, mode)
      .then(() => invalidate())
      .then(() => toast(`${c.name}: ${delta > 0 ? 'added ' + formatMoney(delta) : 'took back ' + formatMoney(-delta)}, now ${formatMoney(next)}`))
      .catch((e: unknown) => toast(errorText(e)));
  }

  return { editing, setEditing, commit };
}
