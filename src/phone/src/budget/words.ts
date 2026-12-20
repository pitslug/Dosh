import type { BudgetCategory, BudgetMonth, IsoMonth } from '../../../web/src/api/types';
import { cadenceText, dueText } from '../../../web/src/budget/text';
import { addMonths, monthName, monthTitle } from '../../../web/src/dates';

/** A month beside the phone's own: its name, with the year from half a year away, where the name alone could be another's. */
export const monthBeside = (month: IsoMonth, own: IsoMonth): string => (month > addMonths(own, -6) && month < addMonths(own, 6) ? monthName(month) : monthTitle(month));

/** The line under a category's name: when it is due, for a need by a date; otherwise the website's own words for its need. */
export function underName(data: BudgetMonth, c: BudgetCategory): string {
  const due = c.need?.kind === 'bill' ? dueText(c) : '';
  return due || cadenceText(c, { month: data.month, weeksInMonth: data.weeksInMonth, weekCountWeekday: data.weekCountWeekday, scheduled: new Map(), accounts: [], buffer: data.buffer, mayEdit: false });
}
