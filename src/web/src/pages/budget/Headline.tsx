import { useState } from 'react';
import { Link } from 'react-router-dom';
import { api, errorText } from '../../api';
import type { BudgetMonth, IsoMonth, Mode, Scale } from '../../api/types';
import { nextPay, uncategorisedSpend, underfundedSummary } from '../../budget/logic';
import { addMonths, dayText, monthTitle } from '../../dates';
import { L, SCALE_LABEL } from '../../labels';
import { formatMoney } from '../../money';
import { useInvalidateMoney } from '../../queries';
import { Seg } from '../../ui/Seg';
import { useToast } from '../../ui/Toast';
import type { WriteTarget } from '../../budget/target';
import { LAYOUTS, type BudgetView } from './useBudgetView';

const SCALES = (Object.keys(SCALE_LABEL) as Scale[]).map((s) => [s, SCALE_LABEL[s]] as const);
const MODES = [['now', L.now], ['plan', L.plan]] as const satisfies readonly (readonly [Mode, string])[];

function Underfunded({ data, target }: { data: BudgetMonth; target: WriteTarget | null }) {
  const toast = useToast();
  const invalidate = useInvalidateMoney();
  const [busy, setBusy] = useState(false);
  const { totalCents, canFundCents } = underfundedSummary(data.groups, data.unallocatedCents);
  if (!totalCents) {
    return <div className="fact"><span>{L.underfunded}</span><b style={{ color: 'var(--ok)' }}>Nothing</b><span>every need is met</span></div>;
  }
  async function fund() {
    if (!target) return;
    setBusy(true);
    try {
      const r = await api.fundUnderfunded(target.month, undefined, target.scale, target.mode);
      await invalidate();
      const n = r.funded.length;
      toast(r.allocatedCents ? `Allocated ${formatMoney(r.allocatedCents)} across ${n} ${n === 1 ? 'category' : 'categories'}` : `Nothing left in ${L.unallocated} to give`);
    } catch (e) {
      toast(errorText(e));
    } finally {
      setBusy(false);
    }
  }
  return (
    <div className="fact">
      <span>{L.underfunded}</span><b>{formatMoney(totalCents)}</b>
      <button type="button" className="btn blue fund" disabled={!canFundCents || busy || !target} onClick={() => void fund()}
        title={`Tops up every underfunded category from ${L.unallocated}, in list order`}>
        {canFundCents < totalCents ? `Fund ${formatMoney(canFundCents)} of it` : 'Fund it all'}
      </button>
    </div>
  );
}

/** Spending (or money in) that has no category yet. Shown only when it is not zero. */
function Uncategorised({ cents }: { cents: number }) {
  if (!cents) return null;
  const spent = uncategorisedSpend(cents);
  return (
    <div className="fact">
      <span>{L.uncategorised}</span><b className={spent ? 'neg' : undefined}>{formatMoney(spent || cents)}</b>
      <Link to="/accounts?todo=1">{spent ? 'Spent with no category. Choose them' : 'Money in with no category. Choose them'}</Link>
    </div>
  );
}

/**
 * Previous and next month, and back to this month: beside the scale toggle, in
 * the same style. It steps from the month asked for (the URL), not the month
 * still on screen while the next loads, so two quick clicks move two months.
 */
function MonthNav({ month, current, onMonth }: { month: IsoMonth; current: IsoMonth; onMonth: (m: IsoMonth) => void }) {
  return (
    <div className="seg monthnav" role="group" aria-label="Month">
      <button type="button" aria-label="Previous month" onClick={() => onMonth(addMonths(month, -1))}>‹</button>
      <span className="m" aria-live="polite">{monthTitle(month)}</span>
      <button type="button" aria-label="Next month" onClick={() => onMonth(addMonths(month, 1))}>›</button>
      {month !== current && <button type="button" onClick={() => onMonth(current)}>This month</button>}
    </div>
  );
}

export function Headline({ data, target, month, view, onView, currentMonth, onMonth, onPay }: {
  data: BudgetMonth; target: WriteTarget | null; month: IsoMonth; view: BudgetView; onView: (patch: Partial<BudgetView>) => void;
  currentMonth: IsoMonth; onMonth: (m: IsoMonth) => void; onPay: () => void;
}) {
  const u = data.unallocatedCents;
  const pay = nextPay(data.pays);
  return (
    <section className="headline" aria-label="Headline figures">
      <div className={'unalloc ' + (u === 0 ? 'zero' : u < 0 ? 'negv' : 'pos')}><span>{L.unallocated}</span><b>{formatMoney(u)}</b></div>
      <Underfunded data={data} target={target} />
      <Uncategorised cents={data.uncategorisedCents} />
      <div className="fact">
        <span>{L.fundedAhead}</span>
        {data.fundedAhead ? (
          <><b>{data.fundedAhead.weeks} {data.fundedAhead.weeks === 1 ? 'week' : 'weeks'}</b><span>to {dayText(data.fundedAhead.until)}</span></>
        ) : (
          // No category has a need yet, so there is nothing to count weeks against.
          <><b aria-label="No figure">–</b><span>set what your categories need</span></>
        )}
      </div>
      <div className="fact">
        <span>{L.nextPay}</span>
        {pay ? <><b>{formatMoney(pay.amountCents, true)}</b><span className="hide-s">{pay.name}, {dayText(pay.nextDate)}</span></> : <b>None set</b>}
        <button type="button" className="btn ghost fund" onClick={onPay}>{pay ? 'Pay' : 'Set up pay'}</button>
      </div>
      <div className="controls">
        <MonthNav month={month} current={currentMonth} onMonth={onMonth} />
        <Seg label="Layout" options={LAYOUTS} value={view.layout} onChange={(layout) => onView({ layout })} />
        <Seg label="Scale" options={SCALES} value={view.scale} onChange={(scale) => onView({ scale })} />
        <Seg label="Mode" className="mode" options={MODES} value={view.mode} onChange={(mode) => onView({ mode })} />
      </div>
    </section>
  );
}
