import type { BudgetMonth, ScheduledItem } from '../../api/types';
import { planPayCents, weeksToMainPay } from '../../budget/logic';
import { today } from '../../clock';
import { monthName, periodLabel, weekdayPlural } from '../../dates';
import { formatMoney } from '../../money';
import type { BudgetView } from './useBudgetView';

const DIVISOR = { week: 52, fortnight: 26, month: 12, year: 1 } as const;

/** Says which kind of figures the page is showing, so Now and Plan are never confused (brief 7). */
export function ModeBar({ data, view, scheduledItems }: { data: BudgetMonth; view: BudgetView; scheduledItems: ScheduledItem[] }) {
  if (view.mode === 'now') {
    let extra = 'The whole year at each item’s real cadence.';
    if (view.scale !== 'year') {
      const days = weekdayPlural(data.weekCountWeekday);
      const toPay = weeksToMainPay(data.pays, today(), data.weekCountWeekday);
      extra = `${monthName(data.month)} has ${data.weeksInMonth} ${days}, so weekly categories need ${data.weeksInMonth} weeks of money.` +
        (toPay ? ` ${toPay.weeks} ${toPay.weeks === 1 ? 'week' : 'weeks'} until ${toPay.name} is paid.` : '');
    }
    return <p className="modebar"><b>Now: actual figures.</b> {periodLabel(view.scale, today(), data.month)}. {extra}</p>;
  }
  const per = view.scale;
  const pay = planPayCents(scheduledItems, view.scale);
  const costs = data.groups.reduce((t, g) => t + g.totals.planCents, 0);
  return (
    <p className="modebar">
      <b>Plan: averaged figures.</b> A year of pay and costs divided by {DIVISOR[view.scale]}.
      {' '}Pay {formatMoney(pay, true)}, costs {formatMoney(costs, true)}, left over <b>{formatMoney(pay - costs, true)}</b> a {per}. No real {per} looks exactly like this.
    </p>
  );
}
