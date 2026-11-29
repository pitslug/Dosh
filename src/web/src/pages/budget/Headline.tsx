import { useState } from 'react';
import { api, ApiError } from '../../api';
import type { BudgetMonth, Mode, Scale } from '../../api/types';
import { nextPay, underfundedSummary } from '../../budget/logic';
import { dayText } from '../../dates';
import { L, SCALE_LABEL } from '../../labels';
import { formatMoney } from '../../money';
import { useInvalidateMoney } from '../../queries';
import { Seg } from '../../ui/Seg';
import { useToast } from '../../ui/Toast';
import { LAYOUTS, type BudgetView } from './useBudgetView';

const SCALES = (Object.keys(SCALE_LABEL) as Scale[]).map((s) => [s, SCALE_LABEL[s]] as const);
const MODES = [['now', L.now], ['plan', L.plan]] as const satisfies readonly (readonly [Mode, string])[];

function Underfunded({ data, monthData }: { data: BudgetMonth; monthData: BudgetMonth | undefined }) {
  const toast = useToast();
  const invalidate = useInvalidateMoney();
  const [busy, setBusy] = useState(false);
  if (!monthData) return null;
  const { totalCents, canFundCents } = underfundedSummary(monthData.groups, data.unallocatedCents);
  if (!totalCents) {
    return <div className="fact"><span>{L.underfunded}</span><b style={{ color: 'var(--ok)' }}>Nothing</b><span>every need is met</span></div>;
  }
  async function fund() {
    setBusy(true);
    try {
      const r = await api.fundUnderfunded(data.month);
      await invalidate();
      const n = r.funded.length;
      toast(r.allocatedCents ? `Allocated ${formatMoney(r.allocatedCents)} across ${n} ${n === 1 ? 'category' : 'categories'}` : 'Nothing left in Unallocated to give');
    } catch (e) {
      toast(e instanceof ApiError ? e.message : 'Could not fund them. Try again.');
    } finally {
      setBusy(false);
    }
  }
  return (
    <div className="fact">
      <span>{L.underfunded}</span><b>{formatMoney(totalCents)}</b>
      <button type="button" className="btn blue fund" disabled={!canFundCents || busy} onClick={() => void fund()}
        title={`Tops up every underfunded category from ${L.unallocated}, in list order`}>
        {canFundCents < totalCents ? `Fund ${formatMoney(canFundCents)} of it` : 'Fund it all'}
      </button>
    </div>
  );
}

export function Headline({ data, monthData, view, onView }: {
  data: BudgetMonth; monthData: BudgetMonth | undefined; view: BudgetView; onView: (patch: Partial<BudgetView>) => void;
}) {
  const u = data.unallocatedCents;
  const pay = nextPay(data.pays);
  return (
    <section className="headline" aria-label="Headline figures">
      <div className={'unalloc ' + (u === 0 ? 'zero' : u < 0 ? 'negv' : 'pos')}><span>{L.unallocated}</span><b>{formatMoney(u)}</b></div>
      <Underfunded data={data} monthData={monthData} />
      <div className="fact">
        <span>{L.fundedAhead}</span><b>{data.fundedAhead.weeks} {data.fundedAhead.weeks === 1 ? 'week' : 'weeks'}</b>
        {data.fundedAhead.until && <span>to {dayText(data.fundedAhead.until)}</span>}
      </div>
      {pay && (
        <div className="fact hide-s"><span>{L.nextPay}</span><b>{formatMoney(pay.amountCents, true)}</b><span>{pay.name}, {dayText(pay.nextDate)}</span></div>
      )}
      <div className="controls">
        <Seg label="Layout" options={LAYOUTS} value={view.layout} onChange={(layout) => onView({ layout })} />
        <Seg label="Scale" options={SCALES} value={view.scale} onChange={(scale) => onView({ scale })} />
        <Seg label="Mode" className="mode" options={MODES} value={view.mode} onChange={(mode) => onView({ mode })} />
      </div>
    </section>
  );
}
