import type { SpendingReport } from '../api/types';
import { InfoTip } from '../ui/InfoTip';
import { C } from './chartData';
import { BarList, ColumnChart, type Bar } from './charts';
import { Fig, Legend, Nothing } from './parts';
import { columnLabel, columnTitle, exact, REPORT_TEXT, shareText, wholeMoney } from './words';

/** How many items the chart draws before "Everything else" (the server's restCents and restCount are the rest). */
const TOP = 15;

/**
 * Spending (docs/SPEC.md 4.28): bars for the 15 largest items above zero and one for everything else, the table of every item,
 * and the item chosen (its key is `focus` in the address) month by month with its average.
 */
export function Spending({ r, byPayee, onFocus }: { r: SpendingReport; byPayee: boolean; onFocus: (key: string | null) => void }) {
  if (!r.items.length) return <Nothing>{REPORT_TEXT.nothing}</Nothing>;
  const f = r.focus;
  const above = r.items.filter((x) => x.totalCents > 0);
  const bars: Bar[] = above.slice(0, TOP).map((x) => ({
    key: x.key, name: x.name, cents: x.totalCents, on: f?.key === x.key,
    tip: [{ key: 'Total', value: exact(x.totalCents) }, { key: 'Share', value: shareText(x.shareBp) }],
  }));
  if (r.restCount > 0) {
    bars.push({ key: null, name: `Everything else (${r.restCount})`, cents: r.restCents,
      tip: [{ key: 'Total', value: exact(r.restCents) }, { key: `${r.restCount} more`, value: 'listed in the table' }] });
  }
  const what = byPayee ? 'payee' : 'category';
  const n = f?.months.length ?? 0;

  return (
    <>
      <section className="pane card">
        <div className="cardhead"><h2>Spending by {what}</h2><small>Total {wholeMoney(r.totalCents)}. Choose one for its months.</small></div>
        <BarList items={bars} onPick={onFocus}
          label={`Spending by ${what}, the ${Math.min(TOP, above.length)} largest${r.restCount > 0 ? ' and everything else' : ''}. The table below lists every one.`} />
      </section>
      {f && (
        <section className="pane card" id="focuscard">
          <div className="cardhead"><h2>{f.name}, month by month</h2>
            <div className="acts">
              <span className="focusavg">{f.averageCents === null ? REPORT_TEXT.noWholeMonths : <>Average <b title={exact(f.averageCents)}>{wholeMoney(f.averageCents)}</b> a month</>}</span>
              <button type="button" className="btn ghost sm" onClick={() => onFocus(null)}>Close</button>
            </div>
          </div>
          <Legend items={[[C.out, 'Spent'], [C.net, 'Average (whole months)', 'dash']]} />
          <ColumnChart height={220} level={f.averageCents}
            cols={f.months.map((m, i) => ({ ...columnLabel(m.month, i), title: columnTitle(m, i, n, r.from, r.to) }))}
            label={`${f.name} month by month${f.averageCents !== null ? `, averaging ${wholeMoney(f.averageCents)}` : ''}.`}
            bars={[{ slot: 0, color: C.out, vals: f.months.map((m) => m.cents) }]}
            rows={(i) => [
              { key: 'Spent', value: exact(f.months[i]?.cents ?? 0), color: C.out },
              ...(f.averageCents !== null ? [{ key: 'Average', value: exact(f.averageCents), color: C.net, line: true }] : []),
            ]} />
        </section>
      )}
      <section className="pane card">
        <div className="rtbl">
          <table>
            <thead><tr><th scope="col">{byPayee ? 'Payee' : 'Category'}</th><th scope="col" className="num">Total</th><th scope="col" className="num">Share <InfoTip label="About shares">
              <span>Share is of spending above zero.</span>
              <span>{byPayee ? 'A transfer with no payee is named after the other account; anything else without a payee is No payee.' : 'A line item is named with its parent.'}</span>
            </InfoTip></th></tr></thead>
            <tbody>
              {r.items.map((x) => {
                const on = f?.key === x.key;
                return (
                  <tr key={x.key} className={[on ? 'picked' : '', x.totalCents <= 0 ? 'low' : ''].filter(Boolean).join(' ') || undefined}>
                    <td><button type="button" className="rowpick" aria-pressed={on} onClick={() => onFocus(x.key)}>{x.name}</button></td>
                    <Fig c={x.totalCents} />
                    <td>{x.totalCents > 0 ? shareText(x.shareBp) : '–'}</td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      </section>
    </>
  );
}
