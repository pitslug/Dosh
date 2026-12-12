import { useState } from 'react';
import type { BalancesReport } from '../api/types';
import { ACCOUNT_COLOURS, C } from './chartData';
import { StepChart, type Series } from './charts';
import { Legend, Nothing } from './parts';
import { REPORT_TEXT, wholeMoney } from './words';

/** At most this many accounts are drawn one line each; with more, the total alone. */
const MAX_LINES = 8;

/**
 * Balance over time (docs/SPEC.md 4.28): a stepped line per account, or the accounts' total (the server's `combined`) with the
 * Total switch or past 8 accounts. No table: the figures are in the register. `openIds` are the budget's open accounts in the
 * side panel's order, which give each account its colour whatever else is chosen.
 */
export function Balances({ r, openIds, span }: { r: BalancesReport; openIds: readonly string[]; span: string }) {
  const [total, setTotal] = useState(false);
  if (r.combined.points.every((p) => p.cents === 0) && r.accounts.every((a) => a.points.every((p) => p.cents === 0))) {
    return <Nothing>{REPORT_TEXT.nothing}</Nothing>;
  }
  const many = r.accounts.length > MAX_LINES, combinedOnly = many || total;
  const colourOf = (id: string) => { const i = openIds.indexOf(id); return i >= 0 && i < ACCOUNT_COLOURS.length ? ACCOUNT_COLOURS[i] ?? 'var(--muted)' : 'var(--muted)'; };
  const series: Series[] = combinedOnly
    ? [{ name: many ? `Total of ${r.accounts.length} accounts` : 'Total', color: C.net, points: r.combined.points }]
    : r.accounts.map((a) => ({ name: a.name, color: colourOf(a.accountId), points: a.points }));

  return (
    <section className="pane card">
      <div className="cardhead"><h2>Balance over time</h2>
        <div className="acts">
          <label className="onsw"><input type="checkbox" checked={combinedOnly} disabled={many} onChange={(e) => setTotal(e.target.checked)} />Total</label>
        </div>
      </div>
      {many && <p className="note" style={{ marginBottom: 8 }}>{REPORT_TEXT.manyLines(r.accounts.length)}</p>}
      <Legend testId="legend" items={series.map((s) => [s.color, s.name, 'line'])} />
      <StepChart height={320} from={r.from} to={r.to} series={series}
        label={`Balance over time, ${span}: ${series.map((s) => `${s.name} ${wholeMoney(s.points.at(-1)?.cents ?? 0)} at the end`).join(', ')}.`} />
      <p className="foot">Each account&apos;s balance at the end of each day it changed. The figures are in the register.</p>
    </section>
  );
}
