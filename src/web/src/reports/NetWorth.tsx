import { Fragment, useState } from 'react';
import type { NetWorthAccount, NetWorthPoint, NetWorthReport } from '../api/types';
import { longDate, shortDate } from '../dates';
import { InfoTip } from '../ui/InfoTip';
import { C } from './chartData';
import { ColumnChart } from './charts';
import { Fig, Legend, Nothing } from './parts';
import { changeText, columnLabel, exact, monthWords, REPORT_TEXT, wholeMoney } from './words';

const PART_NAME = { cash: 'Cash', tracking: 'Tracking', closed: 'Closed' } as const;

/**
 * Net worth (docs/SPEC.md 4.28): assets above the axis and debts below, net worth as a line, and the table by account, its
 * sides and parts folding. Folding is display only, for this page view: Closed starts folded; Assets, Debts, Cash and Tracking
 * start open. A folded side keeps its total row, a folded part its own row; every figure on a part's row is the answer's.
 */
export function NetWorth({ r }: { r: NetWorthReport }) {
  const [shut, setShut] = useState<ReadonlySet<string>>(() => new Set(['assets-closed', 'debts-closed']));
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
  const byId = new Map(r.accounts.map((a) => [a.accountId, a]));
  const toggle = (id: string) => setShut((s) => { const next = new Set(s); if (next.has(id)) next.delete(id); else next.add(id); return next; });
  const twist = (id: string, open: boolean, what: string) => (
    <button type="button" className="twist" aria-expanded={open} aria-label={`${open ? 'Hide' : 'Show'} ${what}`} onClick={() => toggle(id)}>{open ? '▾' : '▸'}</button>
  );
  const row = (a: NetWorthAccount, indent: 'i1' | 'i2') => (
    <tr key={a.accountId}>
      <td className={indent}>{a.name}</td>
      {[a.openingCents, ...a.months].map((c, i) => <Fig key={i} c={c} />)}
    </tr>
  );
  const section = (side: 'assets' | 'debts', title: string, key: 'assetsCents' | 'debtsCents', words: string) => {
    if (!r.accounts.some((a) => a.side === side)) return null;
    const open = !shut.has(side);
    return (
      <>
        <tr className="rsec"><th colSpan={n + 2} scope="rowgroup">{twist(side, open, title.toLowerCase())}{title}</th></tr>
        {open && r.parts.filter((p) => p.side === side).map((p) => {
          const list = p.accountIds.flatMap((id) => byId.get(id) ?? []);
          if (p.part === 'open') return list.map((a) => row(a, 'i1'));
          const id = `${side}-${p.part}`, partOpen = !shut.has(id), name = PART_NAME[p.part];
          return (
            <Fragment key={id}>
              <tr className="rgrp nwpart">
                <td className="i1">{twist(id, partOpen, `${name.toLowerCase()} ${title.toLowerCase()}`)}{name}<small>{p.accountIds.length} account{p.accountIds.length === 1 ? '' : 's'}</small></td>
                {[p.openingCents, ...p.months].map((c, i) => <Fig key={i} c={c} />)}
              </tr>
              {partOpen && list.map((a) => row(a, 'i2'))}
            </Fragment>
          );
        })}
        <tr className="rtot"><td>{words}</td>{points.map((p, i) => <Fig key={i} c={p[key]} />)}</tr>
      </>
    );
  };

  return (
    <>
      <section className="pane card">
        <div className="headline"><b>Net worth {wholeMoney(last.netCents)}</b>, <span>{changeText(r.changeCents, r.opening.date)}</span></div>
      </section>
      <section className="pane card">
        <div className="cardhead"><h2>Assets and debts <InfoTip label="About assets and debts">
          <span>Assets: cash and tracking accounts, tracking at their latest valuation; an overdrawn account shows below zero.</span>
          <span>Debts: cards and loans, as amounts owed.</span>
        </InfoTip></h2><Legend items={[[C.in, 'Assets'], [C.out, 'Debts'], [C.net, 'Net worth', 'line']]} /></div>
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
        <div className="cardhead"><h2>By account</h2><small>Month-end balances</small></div>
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
              {section('assets', 'Assets', 'assetsCents', 'Total assets')}
              {section('debts', 'Debts', 'debtsCents', 'Total debts')}
              <tr className="rnet"><td>Net worth</td>{points.map((p, i) => <Fig key={i} c={p.netCents} />)}</tr>
            </tbody>
          </table>
        </div>
      </section>
    </>
  );
}
