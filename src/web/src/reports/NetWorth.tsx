import type { NetWorthAccount, NetWorthPoint, NetWorthReport } from '../api/types';
import { longDate, shortDate } from '../dates';
import { C } from './chartData';
import { ColumnChart } from './charts';
import { Fig, Legend, Nothing } from './parts';
import { changeText, columnLabel, exact, monthWords, REPORT_TEXT, wholeMoney } from './words';

/** Net worth (docs/SPEC.md 4.28): assets above the axis and debts below, net worth as a line, and the table by account. */
export function NetWorth({ r }: { r: NetWorthReport }) {
  const points: NetWorthPoint[] = [r.opening, ...r.months];
  if (points.every((p) => !p.assetsCents && !p.debtsCents) && r.accounts.every((a) => !a.openingCents && a.months.every((v) => !v))) {
    return <Nothing>{REPORT_TEXT.nothing}</Nothing>;
  }
  const last = r.months.at(-1) ?? r.opening;
  const n = r.months.length;
  const cols = [
    { label: 'Start', year: '', title: <>{longDate(r.opening.date)} <span className="k">(start)</span></> },
    ...r.months.map((m, i) => ({ ...columnLabel(m.month, i), title: i === n - 1 ? longDate(r.to) : `End of ${monthWords(m.month)}` })),
  ];
  const assets = r.accounts.filter((a) => a.side === 'assets'), debts = r.accounts.filter((a) => a.side === 'debts');
  const row = (a: NetWorthAccount) => (
    <tr key={a.accountId}>
      <td className="i1">{a.name}{a.isClosed && <span className="tag">Closed</span>}</td>
      {[a.openingCents, ...a.months].map((c, i) => <Fig key={i} c={c} />)}
    </tr>
  );
  const section = (title: string, list: NetWorthAccount[], key: 'assetsCents' | 'debtsCents', words: string) => list.length > 0 && (
    <>
      <tr className="rsec"><th colSpan={n + 2} scope="rowgroup">{title}</th></tr>
      {list.map(row)}
      <tr className="rtot"><td>{words}</td>{points.map((p, i) => <Fig key={i} c={p[key]} />)}</tr>
    </>
  );

  return (
    <>
      <section className="pane card">
        <div className="headline"><b>Net worth {wholeMoney(last.netCents)}</b>, <span>{changeText(r.changeCents, r.opening.date)}</span></div>
      </section>
      <section className="pane card">
        <div className="cardhead"><h2>Assets and debts</h2><Legend items={[[C.in, 'Assets'], [C.out, 'Debts'], [C.net, 'Net worth', 'line']]} /></div>
        <ColumnChart height={300} cols={cols}
          label={`Net worth at each month's end, from ${wholeMoney(r.opening.netCents)} at the start to ${wholeMoney(last.netCents)}. Assets above the axis, debts below. The table below has every figure.`}
          bars={[{ slot: 0, color: C.in, vals: points.map((p) => p.assetsCents) }, { slot: 0, color: C.out, vals: points.map((p) => -p.debtsCents) }]}
          line={{ color: C.net, vals: points.map((p) => p.netCents) }}
          rows={(i) => [
            { key: 'Assets', value: exact(points[i]?.assetsCents ?? 0), color: C.in },
            { key: 'Debts', value: exact(points[i]?.debtsCents ?? 0), color: C.out },
            { key: 'Net worth', value: exact(points[i]?.netCents ?? 0), color: C.net, line: true },
          ]} />
      </section>
      <section className="pane card">
        <div className="cardhead"><h2>By account</h2><small>Each month's balance at its end</small></div>
        <div className="rtbl">
          <table>
            <thead>
              <tr>
                <th scope="col"><span className="sr-only">Account</span></th>
                <th scope="col" className="num">Start<small>{shortDate(r.opening.date)}</small></th>
                {r.months.map((m, i) => <th key={m.month} scope="col" className="num">{cols[i + 1]?.label}{cols[i + 1]?.year ? ` ${cols[i + 1]?.year}` : ''}</th>)}
              </tr>
            </thead>
            <tbody>
              {section('Assets', assets, 'assetsCents', 'Total assets')}
              {section('Debts', debts, 'debtsCents', 'Total debts')}
              <tr className="rnet"><td>Net worth</td>{points.map((p, i) => <Fig key={i} c={p.netCents} />)}</tr>
            </tbody>
          </table>
        </div>
        <p className="foot">
          Assets are cash and tracking accounts (an overdrawn account shows below zero); debts are cards and loans, as amounts owed. A tracking account counts at its latest valuation. Start is the balance at the end of {longDate(r.opening.date)}.
        </p>
      </section>
    </>
  );
}
