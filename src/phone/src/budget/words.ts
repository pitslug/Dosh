import type { BudgetCategory, BudgetMonth } from '../../../web/src/api/types';
import { cadenceText, dueText } from '../../../web/src/budget/text';

/** The line under a category's name: when it is due, for a need by a date; otherwise the website's own words for its need. */
export function underName(data: BudgetMonth, c: BudgetCategory): string {
  const due = c.need?.kind === 'bill' ? dueText(c) : '';
  return due || cadenceText(c, { month: data.month, weeksInMonth: data.weeksInMonth, weekCountWeekday: data.weekCountWeekday, scheduled: new Map(), accounts: [], buffer: data.buffer, mayEdit: false });
}
