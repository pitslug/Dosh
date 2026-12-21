import type { BudgetMonth } from '../../api/types';
import { formatMoney } from '../../money';
import { InfoTip } from '../../ui/InfoTip';
import type { BudgetView } from './useBudgetView';

/**
 * The mode band (SPEC 4.30): in Plan, and only in Plan, under the header's second row, so averaged figures are never taken
 * for actual ones (brief 7). Plan belongs to the List alone (owner, 21 December 2026), so `view` here is the mode shown. Now has no band: its weeks counted sit beside the month. The table is the
 * month only (owner, 3 December 2026).
 */
export function ModeBar({ data, view }: { data: BudgetMonth; view: BudgetView }) {
  if (view.mode !== 'plan') return null;
  const pay = data.planPayCents, costs = data.planCostsCents;
  return (
    <p className="modebar">
      <b>Plan: averaged figures.</b>
      <InfoTip label="About Plan"><span>A year of pay and costs, averaged to a month.</span></InfoTip>
      {' '}Pay {formatMoney(pay, true)}, costs {formatMoney(costs, true)}, left over <b>{formatMoney(pay - costs, true)}</b> a month.
    </p>
  );
}
