import { useState } from 'react';
import type { ProfitLossReport, ReportFigures } from '../api/types';
import { useToast } from '../ui/Toast';
import { C } from './chartData';
import { ColumnChart } from './charts';
import { profitLossCsv } from './csv';
import { Fig, Legend, Nothing } from './parts';
import { columnLabel, columnTitle, exact, monthWords, partText, REPORT_TEXT, wholeMoney } from './words';

/** The cells of a row: a figure per month, the total and the average, as the answer has them. */
function Figs({ f }: { f: ReportFigures }) {
  return <>{f.months.map((c, i) => <Fig key={i} c={c} />)}<Fig c={f.totalCents} /><Fig c={f.averageCents} /></>;
}

/** The byte order mark, so a spreadsheet on Windows reads the file as UTF-8 (names with accents or other scripts). */
const BOM = String.fromCharCode(0xfeff);
/** How long a downloaded file's address is kept: a browser may still be reading it after the click returns. */
const KEEP_FILE_MS = 60_000;

/** Writes the CSV through a link the browser downloads; the file is built from the answer by `profitLossCsv`. */
function download(text: string, name: string) {
  const a = document.createElement('a');
  const href = URL.createObjectURL(new Blob([BOM, text], { type: 'text/csv;charset=utf-8' }));
  a.href = href;
  a.download = name;
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(href), KEEP_FILE_MS);
}

/** Profit and loss (docs/SPEC.md 4.28): income by payee, spending by group and category, net; bars per month and the table. */
export function ProfitLoss({ r }: { r: ProfitLossReport }) {
  const toast = useToast();
  // Collapsed groups: display only, for this page view.
  const [shut, setShut] = useState<ReadonlySet<string>>(new Set());
  if (!r.income.rows.length && !r.spending.groups.length && !r.spending.uncategorised) return <Nothing>{REPORT_TEXT.nothing}</Nothing>;
  const n = r.months.length;
  const cols = r.months.map((m, i) => ({ ...columnLabel(m.month, i), title: columnTitle(m, i, n, r.from, r.to) }));
  const partial = r.months.filter((m) => !m.whole);
  const span = n + 3;
  const toggle = (id: string) => setShut((s) => { const next = new Set(s); if (!next.delete(id)) next.add(id); return next; });

  return (
    <>
      <section className="pane card">
        <div className="cardhead"><h2>Profit and loss</h2><Legend items={[[C.in, 'Income'], [C.out, 'Spending'], [C.net, 'Net', 'line']]} /></div>
        <ColumnChart height={280} cols={cols}
          label={`Profit and loss by month. Total income ${wholeMoney(r.income.totalCents)}, total spending ${wholeMoney(r.spending.totalCents)}, net ${wholeMoney(r.net.totalCents)}. The table below has every figure.`}
          bars={[{ slot: 0, color: C.in, vals: r.income.months }, { slot: 1, color: C.out, vals: r.spending.months }]} line={{ color: C.net, vals: r.net.months }}
          rows={(i) => [
            { key: 'Income', value: exact(r.income.months[i] ?? 0), color: C.in },
            { key: 'Spending', value: exact(r.spending.months[i] ?? 0), color: C.out },
            { key: 'Net', value: exact(r.net.months[i] ?? 0), color: C.net, line: true },
          ]} />
      </section>
      <section className="pane card">
        <div className="cardhead"><h2>By month</h2>
          <div className="acts">
            <button type="button" className="btn ghost sm" onClick={() => {
              download(profitLossCsv(r), `profit-and-loss-${r.from}-to-${r.to}.csv`);
              toast('Profit and loss downloaded as CSV');
            }}>Download CSV</button>
          </div>
        </div>
        <div className="rtbl">
          <table>
            <thead>
              <tr>
                <th scope="col"><span className="sr-only">Row</span></th>
                {r.months.map((m, i) => (
                  <th key={m.month} scope="col" className="num">
                    {cols[i]?.label}{cols[i]?.year ? ` ${cols[i]?.year}` : ''}{!m.whole && <small>{partText(i, n, r.from, r.to)}</small>}
                  </th>
                ))}
                <th scope="col" className="num">Total</th>
                <th scope="col" className="num">Average <small>(whole months)</small></th>
              </tr>
            </thead>
            <tbody>
              <tr className="rsec"><th colSpan={span} scope="rowgroup">Income</th></tr>
              {r.income.rows.map((row) => <tr key={row.key}><td className="i1">{row.name}</td><Figs f={row} /></tr>)}
              <tr className="rtot"><td>Total income</td><Figs f={r.income} /></tr>
              <tr className="rsec"><th colSpan={span} scope="rowgroup">Spending</th></tr>
              {r.spending.groups.map((g) => {
                const open = !shut.has(g.groupId);
                return [
                  <tr key={g.groupId} className="rgrp">
                    <td>
                      <button type="button" className="twist" aria-expanded={open} aria-label={`${open ? 'Hide' : 'Show'} categories in ${g.name}`} onClick={() => toggle(g.groupId)}>{open ? '▾' : '▸'}</button>
                      {g.name}
                    </td>
                    <Figs f={g} />
                  </tr>,
                  ...(open ? g.categories.flatMap((c) => [
                    <tr key={c.key}><td className="i1">{c.name}</td><Figs f={c} /></tr>,
                    ...(c.items ?? []).map((it) => <tr key={it.key}><td className="i2">{it.name}</td><Figs f={it} /></tr>),
                  ]) : []),
                ];
              })}
              {r.spending.uncategorised && (
                <tr className="rgrp"><td><span className="twist" aria-hidden="true" />Uncategorised</td><Figs f={r.spending.uncategorised} /></tr>
              )}
              <tr className="rtot"><td>Total spending</td><Figs f={r.spending} /></tr>
              <tr className="rnet"><td>Net</td><Figs f={r.net} /></tr>
            </tbody>
          </table>
        </div>
        <p className="foot">
          Whole dollars; hover a figure for the cents. Spending is money out, less refunds. A card counts when you spend on it, not when you pay it; a loan repayment counts in full.
          {partial.length > 0 && ` ${partial.map((m) => monthWords(m.month)).join(' and ')} ${partial.length > 1 ? 'are' : 'is'} part of a month, so the average leaves ${partial.length > 1 ? 'them' : 'it'} out.`}
        </p>
      </section>
    </>
  );
}
