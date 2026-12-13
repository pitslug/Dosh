import type { BudgetMonth } from '../../api/types';
import { monthName, WEEKDAY_NAME, weekdayPlural } from '../../dates';
import { formatMoney } from '../../money';
import { InfoTip } from '../../ui/InfoTip';
import type { BudgetView } from './useBudgetView';

/**
 * Says which kind of figures the page is showing, so Now and Plan are never confused (brief 7). The table is the month
 * only (owner, 3 December 2026).
 */
export function ModeBar({ data, view }: { data: BudgetMonth; view: BudgetView }) {
  if (view.mode === 'now') {
    const month = monthName(data.month);
    const toPay = data.weeksToPay;
    // The figures stay in view; why weeks are counted sits behind the i (owner, 13 December 2026).
    return (
      <p className="modebar">
        <b>Now: actual figures.</b> {data.weeksInMonth} {weekdayPlural(data.weekCountWeekday)} in {month}.
        <InfoTip label="About weeks counted">
          <span>Weekly and fortnightly needs count one week of money for each {WEEKDAY_NAME[data.weekCountWeekday]}: {data.weeksInMonth} weeks in {month}.</span>
        </InfoTip>
        {toPay ? ` ${toPay.weeks} ${toPay.weeks === 1 ? 'week' : 'weeks'} until ${toPay.name} is paid.` : ''}
      </p>
    );
  }
  const pay = data.planPayCents, costs = data.planCostsCents;
  return (
    <p className="modebar">
      <b>Plan: averaged figures.</b>
      <InfoTip label="About Plan"><span>A year of pay and costs, averaged to a month.</span></InfoTip>
      {' '}Pay {formatMoney(pay, true)}, costs {formatMoney(costs, true)}, left over <b>{formatMoney(pay - costs, true)}</b> a month.
    </p>
  );
}
