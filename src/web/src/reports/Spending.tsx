import { Link } from 'react-router-dom';
import type { SpendingFocus, SpendingReport } from '../api/types';
import { accountPath } from '../budgets/paths';
import { useBudgetId } from '../budgets/scope';
import { longDate } from '../dates';
import { InfoTip } from '../ui/InfoTip';
import { useFocusTarget } from '../ui/useFocusTarget';
import { C } from './chartData';
import { BarList, ColumnChart, type Bar } from './charts';
import { Fig, Legend, Nothing } from './parts';
import { columnLabel, columnTitle, exact, monthWords, REPORT_TEXT, shareText, wholeMoney } from './words';

/** How many items the chart draws before "Everything else" (the server's restCents and restCount are the rest). */
const TOP = 15;
/** The chosen item's heading, where the focus goes when the table it was chosen from goes. */
const FOCUS_HEADING = 'focus-head';

/**
 * Spending (docs/SPEC.md 4.28): bars for the 15 largest items above zero and one for everything else, the table of every item,
 * and the item chosen (its key is `focus` in the address) month by month with its average and its transactions, in place of the
 * table. A month (`month` in the address) is chosen from the Month box or a column of the month chart.
 */
export function Spending({ r, byPayee, onFocus, onMonth, onSetMonth }: {
  r: SpendingReport; byPayee: boolean; onFocus: (key: string | null) => void;
  /** A column of the month chart: the same month again takes it out. */
  onMonth: (month: string | null) => void;
  /** The Month box: sets the month it names, or takes it out for Every month. */
  onSetMonth: (month: string | null) => void;
}) {
  const focusTo = useFocusTarget();
  if (!r.items.length) return <Nothing>{REPORT_TEXT.nothing}</Nothing>;
  const f = r.focus;
  // Choosing an item hides the table it may have been chosen from, so the focus goes to the item's heading; Close, or the
  // same item again, puts the table back with the focus on that item's row. Held until the element is drawn by the next read.
  const choose = (key: string | null) => {
    const back = key === null || key === f?.key ? (key ?? f?.key) : null;
    focusTo(back != null
      ? () => Array.from(document.querySelectorAll<HTMLButtonElement>('button.rowpick')).find((b) => b.dataset.key === back) ?? null
      : FOCUS_HEADING);
    onFocus(key);
  };
  const above = r.items.filter((x) => x.totalCents > 0);
  const bars: Bar[] = above.slice(0, TOP).map((x) => ({
    key: x.key, name: x.name, cents: x.totalCents, on: f?.key === x.key,
    tip: [{ key: 'Total', value: exact(x.totalCents) }, { key: 'Share', value: shareText(x.shareBp) }],
  }));
  if (r.restCount > 0) {
    bars.push({ key: null, name: `Everything else (${r.restCount})`, cents: r.restCents,
      tip: [{ key: 'Total', value: exact(r.restCents) }, { key: `${r.restCount} more`, value: f ? `listed when you close ${f.name}` : 'listed in the table' }] });
  }
  const what = byPayee ? 'payee' : 'category';
  const n = f?.months.length ?? 0;

  return (
    <>
      <section className="pane card">
        <div className="cardhead"><h2>Spending by {what}</h2><small>Total {wholeMoney(r.totalCents)}. {f ? 'Choose another, or the same one again to see the list.' : 'Choose one for its months and transactions.'}</small></div>
        <BarList items={bars} onPick={choose}
          label={`Spending by ${what}, the ${Math.min(TOP, above.length)} largest${r.restCount > 0 ? ' and everything else' : ''}. ${f ? `Close ${f.name} to list every one.` : 'The table below lists every one.'}`} />
      </section>
      {f && (
        <section className="pane card" id="focuscard">
          <div className="cardhead"><h2 id={FOCUS_HEADING} tabIndex={-1}>{f.name}, month by month</h2>
            <div className="acts">
              <span className="focusavg">{f.averageCents === null ? REPORT_TEXT.noWholeMonths : <>Average <b title={exact(f.averageCents)}>{wholeMoney(f.averageCents)}</b> a month</>}</span>
              <button type="button" className="btn ghost sm" onClick={() => choose(null)}>Close</button>
            </div>
          </div>
          <Legend items={[[C.out, 'Spent'], [C.net, 'Average (whole months)', 'dash']]} />
          <ColumnChart height={220} level={f.averageCents}
            cols={f.months.map((m, i) => ({ ...columnLabel(m.month, i), title: columnTitle(m, i, n, r.from, r.to) }))}
            label={`${f.name} month by month${f.averageCents !== null ? `, averaging ${wholeMoney(f.averageCents)}` : ''}.`}
            bars={[{ slot: 0, color: C.out, vals: f.months.map((m) => m.cents) }]}
            on={f.months.findIndex((m) => m.month === f.transactions.month)}
            onPick={(i) => { const m = f.months[i]; if (m) onMonth(m.month); }}
            rows={(i) => [
              { key: 'Spent', value: exact(f.months[i]?.cents ?? 0), color: C.out },
              ...(f.averageCents !== null ? [{ key: 'Average', value: exact(f.averageCents), color: C.net, line: true }] : []),
            ]} />
        </section>
      )}
      {f ? <Transactions r={r} f={f} byPayee={byPayee} onSetMonth={onSetMonth} /> : (
      <section className="pane card">
        <div className="rtbl">
          <table>
            <thead><tr><th scope="col">{byPayee ? 'Payee' : 'Category'}</th><th scope="col" className="num">Total</th><th scope="col" className="num">Share <InfoTip label="About shares">
              <span>Share is of spending above zero.</span>
              <span>{byPayee ? 'A transfer with no payee is named after the other account; anything else without a payee is No payee.' : 'A line item is named with its parent.'}</span>
            </InfoTip></th></tr></thead>
            <tbody>
              {r.items.map((x) => {
                // The table is drawn only while no item is chosen.
                return (
                  <tr key={x.key} className={x.totalCents <= 0 ? 'low' : undefined}>
                    <td><button type="button" className="rowpick" data-key={x.key} aria-pressed={false} onClick={() => choose(x.key)}>{x.name}</button></td>
                    <Fig c={x.totalCents} />
                    <td>{x.totalCents > 0 ? shareText(x.shareBp) : '–'}</td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      </section>
      )}
    </>
  );
}

/**
 * The chosen item's transactions (docs/SPEC.md 4.28): every figure and count is the answer's, and nothing is added up here; the
 * rows are the newest the server lists, so a count above their number says the list is cut (and then there is no total row).
 * Each Payee (or Category) opens the row's account register.
 */
function Transactions({ r, f, byPayee, onSetMonth }: { r: SpendingReport; f: SpendingFocus; byPayee: boolean; onSetMonth: (month: string | null) => void }) {
  const budgetId = useBudgetId();
  const t = f.transactions;
  const cut = t.count > t.rows.length;
  const where = t.month ? ` in ${monthWords(t.month)}` : '';
  const n = f.months.length;
  return (
    <section className="pane card" id="txncard">
      <div className="cardhead"><h2>Transactions{where}</h2>
        <div className="acts">
          <label className="onsw" htmlFor="f-month">Month
            <select id="f-month" value={t.month ?? ''} onChange={(e) => onSetMonth(e.target.value || null)}>
              <option value="">Every month</option>
              {f.months.map((m, i) => <option key={m.month} value={m.month}>{columnTitle(m, i, n, r.from, r.to)}</option>)}
            </select>
          </label>
        </div>
      </div>
      <p className="txnsum">{t.count
        ? <><b>{t.count}</b> transaction{t.count === 1 ? '' : 's'}{where}, <b>{exact(t.totalCents)}</b> spent{cut ? `. The newest ${t.rows.length} are listed; choose a month to see the rest.` : '.'}</>
        : `Nothing${where}.`}</p>
      {t.count > 0 && (
        <div className="rtbl">
          <table className="txns">
            <thead><tr>
              <th scope="col" className="t">Date</th><th scope="col" className="t">{byPayee ? 'Category' : 'Payee'}</th>
              <th scope="col" className="t">Account</th><th scope="col" className="t">Memo</th><th scope="col" className="num">Spent</th>
            </tr></thead>
            <tbody>
              {t.rows.map((x, i) => (
                <tr key={`${x.transactionId}-${i}`} className={x.cents < 0 ? 'refund' : undefined}>
                  <td className="t">{longDate(x.date)}</td>
                  <td className="t"><Link to={accountPath(budgetId, x.accountId)} title={`Open in ${x.accountName}`}>{byPayee ? x.categoryName : x.payeeName}</Link></td>
                  <td className="t">{x.accountName}</td>
                  <td className="t memo" title={x.memo}>{x.memo}</td>
                  <td className="amt">{x.cents < 0 ? `Refund ${exact(-x.cents)}` : exact(x.cents)}</td>
                </tr>
              ))}
            </tbody>
            {!cut && <tfoot><tr><td className="t" colSpan={4}>Total{where}</td><td>{exact(t.totalCents)}</td></tr></tfoot>}
          </table>
        </div>
      )}
    </section>
  );
}
