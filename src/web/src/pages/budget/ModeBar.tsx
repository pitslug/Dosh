import type { BudgetMonth } from '../../api/types';
import { monthName, monthTitle, weekdayPlural } from '../../dates';
import { formatMoney } from '../../money';
import type { BudgetView } from './useBudgetView';

/**
 * Says which kind of figures the page is showing, so Now and Plan are never confused (brief 7). The table is the month
 * only (owner, 3 December 2026).
 */
export function ModeBar({ data, view }: { data: BudgetMonth; view: BudgetView }) {
  if (view.mode === 'now') {
    const days = weekdayPlural(data.weekCountWeekday);
    const toPay = data.weeksToPay;
    const extra = `${monthName(data.month)} has ${data.weeksInMonth} ${days}, so weekly and fortnightly categories need ${data.weeksInMonth} weeks of money.` +
      (toPay ? ` ${toPay.weeks} ${toPay.weeks === 1 ? 'week' : 'weeks'} until ${toPay.name} is paid.` : '');
    return <p className="modebar"><b>Now: actual figures.</b> {monthTitle(data.month)}. {extra}</p>;
  }
  const pay = data.planPayCents, costs = data.planCostsCents;
  return (
    <p className="modebar">
      <b>Plan: averaged figures.</b> A year of pay and costs divided by 12.
      {' '}Pay {formatMoney(pay, true)}, costs {formatMoney(costs, true)}, left over <b>{formatMoney(pay - costs, true)}</b> a month. No real month looks exactly like this.
    </p>
  );
}
