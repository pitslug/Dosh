import type { BudgetMonth, Id, IsoMonth, Mode, Scale } from '../api/types';

/** Which budget, month, scale and mode a write on the budget page goes to. */
export interface WriteTarget { budgetId: Id; month: IsoMonth; scale: Scale; mode: Mode }

/**
 * The write target is the month on screen, never the URL. While the next month
 * loads, the previous one stays on screen as placeholder data; then there is no
 * target at all and every editing control is disabled, so a figure typed into
 * November can never be saved to December. The budget comes from the same data
 * (SPEC 4.10), so a write always goes to the budget whose figures are shown.
 */
export function writeTarget(data: BudgetMonth | undefined, isPlaceholder: boolean): WriteTarget | null {
  if (!data || isPlaceholder) return null;
  return { budgetId: data.budgetId, month: data.month, scale: data.scale, mode: data.mode };
}
