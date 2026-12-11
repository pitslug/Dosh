import type { ReactNode } from 'react';
import type { SimPoint, SimulationInputs, SimulationResult } from '../api/types';
import { formatMoney } from '../money';
import type { SimForm } from './form';
import { pointAt } from './pointAt';
import { SimChart } from './SimChart';
import { dateText, durationText, growthText, isZero, monthText, pctOne, PERIOD, signedWholeMoney, wholeMoney } from './words';

/** Every figure below comes from the run (`result`); the words read the inputs that run answered (`body`). */
interface Shown { body: SimulationInputs; result: SimulationResult }

const C = { min: 'var(--plan)', you: 'var(--now)', split: 'var(--plan)', port: 'var(--short)', target: 'var(--ink)' };
export const NOT_ADVICE = 'This is a projection, not financial or tax advice.';

function Legend({ items }: { items: [string, string, boolean?][] }) {
  return (
    <div className="simlegend">
      {items.map(([color, text, dash]) => <span key={text}><i className={'sw' + (dash ? ' dash' : '')} style={{ borderColor: color }} />{text}</span>)}
    </div>
  );
}
function Tile({ label, figure, note, warn }: { label: string; figure: string; note: ReactNode; warn?: boolean }) {
  return <div className="simtile"><span className="lbl">{label}</span><b>{figure}</b><small className={warn ? 'warn' : undefined}>{note}</small></div>;
}
function Rows({ rows }: { rows: [string, ReactNode][] }) {
  return <dl className="ms">{rows.map(([k, v]) => <div key={k}><dt>{k}</dt><dd>{v}</dd></div>)}</dl>;
}
const lvrText = (bp: number | null) => (bp === null ? '–' : pctOne(bp));

function Tiles({ body, result: { tiles: t } }: Shown) {
  const per = PERIOD[body.frequency ?? 'monthly'];
  const extras = [
    body.advanced && body.repaymentGrowthBp ? `grows ${growthText(body.repaymentGrowthBp)} a year` : '',
    body.advanced && body.bonus?.cents ? `plus a ${wholeMoney(body.bonus.cents)} bonus a year` : '',
  ].filter(Boolean);
  const paid = t.cleared ? t.paidOff : null;
  return (
    <div className="simtiles">
      <Tile label="Paid off" figure={paid ? monthText(paid) : 'Not paid off'} warn={!paid}
        note={paid ? `${t.paidOffIn ? durationText(t.paidOffIn) : ''} from the start · minimum only: ${t.minimumPaidOff ? monthText(t.minimumPaidOff) : 'not paid off'}`
          : 'Not paid off within the term plus 10 years.'} />
      <Tile label="Time saved" figure={durationText(t.timeSaved)} note="Against minimum repayments only" />
      <Tile label="Interest saved" figure={wholeMoney(t.interestSavedCents)}
        note={`Total interest ${wholeMoney(t.totalInterestCents)} against ${wholeMoney(t.minimumTotalInterestCents)}`} />
      <Tile label="Repayment" figure={formatMoney(t.repaymentNowCents)}
        note={`A ${per} now · minimum ${formatMoney(t.minimumNowCents)}${t.aboveMinimumCents > 0 ? ` (+${wholeMoney(t.aboveMinimumCents)})` : ''}${extras.length ? ' · ' + extras.join(' · ') : ''}`} />
    </div>
  );
}

function BalanceChart({ result: { series, tiles } }: Shown) {
  const label = `Loan balance over time. Minimum repayments only: ${tiles.minimumPaidOff ? 'paid off ' + monthText(tiles.minimumPaidOff) : 'not paid off'}. `
    + `Your strategy: ${tiles.paidOff ? 'paid off ' + monthText(tiles.paidOff) : 'not paid off'}${tiles.effectivelyPaidOff ? ', effectively paid off ' + monthText(tiles.effectivelyPaidOff) : ''}.`;
  const bal = (p: SimPoint) => p.balanceCents;
  return (
    <section className="pane card out">
      <div className="cardhead"><h2>Loan balance over time</h2>
        <Legend items={[[C.min, 'Minimum repayments only'], [C.you, 'Your strategy'], [C.you, 'Your strategy, less the offset', true]]} /></div>
      <SimChart label={label} height={300}
        lines={[
          { points: series.strategy, value: bal, color: C.you, area: true },
          { points: series.minimum, value: bal, color: C.min, end: true },
          { points: series.strategy, value: bal, color: C.you, end: true },
          { points: series.strategy, value: (p) => p.netOwingCents, color: C.you, dash: true },
        ]}
        tip={(iso) => {
          // The strategy's point while it runs, minimum only's after it ends; the other line is read on that point's date.
          const last = series.strategy.at(-1);
          const s0 = last && last.date >= iso ? pointAt(series.strategy, iso) : pointAt(series.minimum, iso);
          if (!s0) return null;
          const b = pointAt(series.minimum, s0.date), s = pointAt(series.strategy, s0.date);
          return { date: s0.date, rows: [['Minimum only', wholeMoney(b?.balanceCents ?? 0)], ['Your strategy', wholeMoney(s?.balanceCents ?? 0)], ['Offset', wholeMoney(s?.offsetCents ?? 0)],
            ['Less the offset', wholeMoney(s?.netOwingCents ?? 0)], ['Interest so far', wholeMoney(s?.interestToDateCents ?? 0)]] };
        }} />
    </section>
  );
}

function PropertyCard({ shown, current, form, set, onAddRedraw }: {
  shown: Shown; current: boolean; form: SimForm; set: <K extends keyof SimForm>(k: K, v: SimForm[K]) => void; onAddRedraw: (date: string, cents: number) => void;
}) {
  const { body, result } = shown;
  const p = result.property, h = result.headroom;
  if (!p) {
    return <section className="pane card"><div className="cardhead"><h2>Property and equity</h2></div>
      <p className="note">Enter the property’s value under Property to see equity, LVR and how much you could borrow back.</p></section>;
  }
  const amount = body.headroom?.cents ?? 0, lvr = body.headroom?.maxLvrBp ?? 8000;
  const fits = h && amount > 0 && h.fitsOn ? h.fitsOn : null;
  const atStart = fits !== null && fits === body.startDate;
  const held = result.series.holdingBack ?? result.series.strategy;
  const finderBox = (k: 'wdAmt' | 'wdLvr' | 'wdDate', label: string, type?: 'date') => (
    <div className="field sm"><label htmlFor={`i-${k}`}>{label}</label>
      <input id={`i-${k}`} value={form[k]} onChange={(e) => set(k, e.target.value)} {...(type ? { type } : { inputMode: 'decimal' as const, autoComplete: 'off' })} /></div>
  );
  return (
    <section className="pane card" id="propcard">
      <div className="cardhead"><h2>Property and equity</h2><small>80% LVR is the usual ceiling before mortgage insurance</small></div>
      <Rows rows={[
        ['Value today → at payoff', `${wholeMoney(p.today.valueCents)} → ${wholeMoney(p.atPayoff.valueCents)}`],
        ['LVR today → in 5 years → at payoff', `${pctOne(p.today.lvrBp)} → ${pctOne(p.in5Years.lvrBp)} → ${pctOne(p.atPayoff.lvrBp)}`],
        ['Equity today → at payoff', `${wholeMoney(p.today.equityCents)} → ${wholeMoney(p.atPayoff.equityCents)}`],
        ['Usable equity at 80% LVR, today → in 5 years', `${wholeMoney(p.usableTodayCents)} → ${wholeMoney(p.usableIn5YearsCents)}`],
        ['Growth assumed', `${growthText(body.property?.growthBp ?? 0)} a year`],
        ['Value at payoff against total interest', `${wholeMoney(p.atPayoff.valueCents)} against ${wholeMoney(result.tiles.totalInterestCents)}`],
      ]} />
      <h3 style={{ fontSize: 15, marginTop: 16 }}>How much could you borrow back?</h3>
      <div className="finder">{finderBox('wdAmt', 'Amount to take out')}{finderBox('wdLvr', 'Max LVR, %')}{finderBox('wdDate', '…or by this date', 'date')}</div>
      {h && <>
        <p className="finder-out">{amount <= 0 ? 'Enter an amount to find when it fits.'
          : fits ? <>{fits === body.startDate ? <b>Available now</b> : <><b>Fits on {dateText(fits)}</b> ({h.fitsIn ? durationText(h.fitsIn) : ''} from the start)</>}
            : headroom then {wholeMoney(h.headroomThenCents ?? 0)}, LVR after taking it out {lvrText(h.lvrAfterBp)}.</>
          : `Not reachable before the loan is paid off. The most headroom is ${wholeMoney(h.bestCents)}, in ${monthText(h.bestOn)}.`}</p>
        <p className="finder-out">{h.byDate && h.byDateCents !== null
          ? <>By {monthText(h.byDate)}: up to <b>{wholeMoney(h.byDateCents)}</b> (value {wholeMoney(h.byDateValueCents ?? 0)}, debt {wholeMoney(h.byDateDebtCents ?? 0)}, LVR {lvrText(h.byDateLvrBp)}).</> : ''}</p>
        <div className="finder-row">
          {/* Only from the answer to what is on screen; a redraw dated on the start is left out of the sums, so not then. */}
          <button type="button" className="btn sm" disabled={!fits || atStart || !current}
            onClick={() => fits && !atStart && current && onAddRedraw(fits, amount)}>Add as a redraw on that date</button>
          <span className="note">{atStart ? 'Available now. Add it as a redraw on the date you want.' : 'It goes into Redraws, so the loan, LVR and recycling all count it.'}</span>
        </div>
        <Legend items={[[C.you, 'Headroom under the max LVR'], [C.target, 'Amount to take out', true]]} />
        <SimChart label={`Borrowing headroom under ${growthText(lvr)} LVR over time${fits ? `; ${wholeMoney(amount)} fits from ${monthText(fits)}` : ''}.`} height={220}
          lines={[
            { points: h.series, value: (q) => q.headroomCents, color: C.you, area: true,
              marks: fits ? [{ date: fits, value: h.headroomThenCents ?? 0, label: `${wholeMoney(amount)} fits · ${monthText(fits)}` }] : [] },
            ...(amount > 0 ? [{ points: [h.series[0], h.series.at(-1)].filter((q) => q !== undefined), value: () => amount, color: C.target, dash: true }] : []),
          ]}
          tip={(iso) => {
            const q = pointAt(h.series, iso);
            if (!q) return null;
            const s = pointAt(held, q.date);
            return { date: q.date, rows: [[`Headroom at ${growthText(lvr)} LVR`, wholeMoney(q?.headroomCents ?? 0)], ['Property value', wholeMoney(s?.propertyCents ?? 0)],
              ['Home loan', wholeMoney(s?.balanceCents ?? 0)], ['Investment split', wholeMoney(s?.splitCents ?? 0)], ['LVR', lvrText(s?.lvrBp ?? null)]] };
          }} />
      </>}
      <p className="note" style={{ marginTop: 8 }}>Headroom is the max LVR times the value, less the home loan and the investment split. With recycling on, the amount is held back from recycling until it is taken out. Lenders also look at what you can repay, so headroom is needed but not enough on its own.</p>
    </section>
  );
}

function RecyclingCard({ body, result }: Shown) {
  const r = result.recycling;
  if (!r) return null;
  const t = result.tiles, s = r.sellDown, change = r.paidOffChange;
  const strat = result.series.strategy;
  const tax = body.recycling?.taxBp ?? 0;
  const gap = r.splitInterestCents > r.incomeCents
    ? `The split’s interest (${wholeMoney(r.splitInterestCents)}) was more than the investment income (${wholeMoney(r.incomeCents)}); the gap came out of your repayments above the minimum${r.outOfPocketCents > 0 ? `, ${wholeMoney(r.outOfPocketCents)} of it from elsewhere where the minimum was reached` : ''}. `
    : r.incomeCents > r.splitInterestCents ? `Investment income (${wholeMoney(r.incomeCents)}) was more than the split’s interest (${wholeMoney(r.splitInterestCents)}), paid onto the home loan. `
      : 'Investment income matched the split’s interest. ';
  return (
    <section className="pane card">
      <div className="cardhead"><h2>Debt recycling, when the home loan is paid off</h2>
        <Legend items={[[C.you, 'Home loan'], [C.split, 'Investment split'], [C.port, 'Portfolio']]} /></div>
      <div className="simtiles">
        <Tile label="Home loan paid off" figure={t.paidOff ? monthText(t.paidOff) : 'Not paid off'} warn={change.later && !isZero(change)}
          note={isZero(change) ? 'The same as without recycling' : `${durationText(change)} ${change.later ? 'later' : 'sooner'} than without recycling`} />
        <Tile label="Portfolio at payoff" figure={wholeMoney(r.portfolioCents)} note={`${wholeMoney(r.recycledCents)} recycled in · ${wholeMoney(r.incomeCents)} income`} />
        <Tile label="Investment split at payoff" figure={wholeMoney(r.splitCents)}
          note={`Interest-only · ${wholeMoney(r.splitInterestCents)} interest · ${wholeMoney(r.refundsCents)} refunded`} />
        <Tile label="Net position against no recycling" figure={signedWholeMoney(r.netPositionVsWithoutCents)} warn={r.netPositionVsWithoutCents < 0}
          note="Property, portfolio and offset less all loans, on that date" />
      </div>
      <SimChart height={260}
        label={`Debt recycling: home loan paid off ${t.paidOff ? monthText(t.paidOff) : 'never'}, investment split ${wholeMoney(r.splitCents)} and portfolio ${wholeMoney(r.portfolioCents)} then.`}
        lines={[
          { points: strat, value: (p) => p.balanceCents, color: C.you, end: true },
          { points: strat, value: (p) => p.splitCents, color: C.split, end: true },
          { points: strat, value: (p) => p.portfolioCents, color: C.port, end: true },
        ]}
        tip={(iso) => {
          const q = pointAt(strat, iso);
          if (!q) return null;
          return { date: q.date, rows: [['Home loan', wholeMoney(q?.balanceCents ?? 0)], ['Investment split', wholeMoney(q?.splitCents ?? 0)], ['Portfolio', wholeMoney(q?.portfolioCents ?? 0)],
            ['LVR', lvrText(q.lvrBp)], ['Property value', wholeMoney(q.propertyCents)]] };
        }} />
      <p className="sell">{s ? <><b>Debt-free by selling: {monthText(s.date)}</b>, {durationText(s.in)} from the start
        {s.change.earlier && !isZero(s.change) ? `, ${durationText(s.change)} sooner than the offset reaches the balance without recycling (${monthText(s.comparedWith)})` : ''}.
        {' '}The portfolio of {wholeMoney(s.portfolioCents)}, less {wholeMoney(s.cgtCents)} capital gains tax (50% discount at {growthText(tax)}), repays the {wholeMoney(s.splitCents)} split
        and clears the {wholeMoney(s.netHomeLoanCents)} left on the home loan after the offset. Selling ends the strategy: the split is repaid from the sale.</>
        : 'Selling the portfolio would not clear all the debt before the home loan is paid off anyway.'}</p>
      <p className="note" style={{ marginTop: 8 }}>{gap}{r.taxPaidCents > 0 ? `Tax to pay on the investment income: ${wholeMoney(r.taxPaidCents)}.` : ''}</p>
    </section>
  );
}

function Milestones({ result: { milestones: m } }: Shown) {
  return (
    <section className="pane card"><div className="cardhead"><h2>Milestones</h2></div>
      <Rows rows={[
        ['Effectively paid off (offset reaches the balance)', m.effectivelyPaidOff ? dateText(m.effectivelyPaidOff) : '–'],
        ['Paid off', m.paidOff ? dateText(m.paidOff) : 'Not within the term plus 10 years'],
        ['Balance under 75% of today’s', m.below75 ? monthText(m.below75) : '–'],
        ['Balance under 50% of today’s', m.below50 ? monthText(m.below50) : '–'],
        ['Balance under 25% of today’s', m.below25 ? monthText(m.below25) : '–'],
        ['Offset covers half the loan', m.offsetHalf ? monthText(m.offsetHalf) : '–'],
        ['Total repaid', wholeMoney(m.totalRepaidCents)],
        ['Interest as a share of repayments', m.totalRepaidCents ? pctOne(m.interestShareBp) : '–'],
      ]} />
    </section>
  );
}

function Years({ body, result: { years } }: Shown) {
  const adv = !!body.advanced;
  const head = ['Year', 'Repaid', 'Interest', 'Principal', 'Closing balance', 'Offset', 'Net owing', ...(adv ? ['Property', 'LVR', 'Investment split', 'Portfolio'] : [])];
  return (
    <section className="pane card">
      <div className="cardhead"><h2>Year by year, your strategy</h2><small>Financial years ending 30 June</small></div>
      <div className="tbl"><table>
        <thead><tr>{head.map((h) => <th key={h}>{h}</th>)}</tr></thead>
        <tbody>{years.map((y) => (
          <tr key={y.fy} className={y.closingCents <= 0 ? 'paid' : undefined}>
            <td>FY{String(y.fy).slice(2)}</td><td>{wholeMoney(y.repaidCents)}</td><td>{wholeMoney(y.interestCents)}</td><td>{wholeMoney(y.principalCents)}</td>
            <td>{wholeMoney(y.closingCents)}</td><td>{wholeMoney(y.offsetCents)}</td><td>{wholeMoney(y.netOwingCents)}</td>
            {adv && <><td>{y.propertyCents ? wholeMoney(y.propertyCents) : '–'}</td><td>{lvrText(y.lvrBp)}</td><td>{wholeMoney(y.splitCents)}</td><td>{wholeMoney(y.portfolioCents)}</td></>}
          </tr>
        ))}</tbody>
      </table></div>
    </section>
  );
}

function Notes({ advanced }: { advanced: boolean }) {
  return (
    <section className="pane card notes"><h2>How this is worked out</h2>
      <p>Interest is worked out each day on the balance less the offset, at the rate on that day, and charged with each repayment. Your bank rounds a little differently, so its figures may differ by a few dollars.</p>
      <p>Each repayment is the larger of the minimum and what you pay, and never more than is owing. The minimum is the standard repayment that clears the balance over the term at the rate; a rate change or a redraw works it out again over the time left, as a bank does, and does not change what you pay. Minimum only pays the minimum with no offset, lump sums{advanced ? ', redraws or bonus' : ''}; rate changes count for both lines.</p>
      {advanced && <p>Growth applies on each anniversary of the start date. The bonus is paid each year on its date; into the offset it lowers the interest and stays yours to use. Property and the portfolio grow a little each period.</p>}
      {advanced && <p>Debt recycling: on each anniversary the year’s tax on the split is settled first (a refund goes onto the home loan, tax to pay comes from elsewhere), then the share of what was paid off above the minimum is borrowed back as an interest-only split and invested, kept under the max LVR with room left for redraws still to come. Where the split’s interest is more than the income, the gap comes out of your repayments above the minimum. Franking credits, fees and capital gains tax before a sale are left out; check the structure with an accountant first.</p>}
      <p>Effectively paid off is the first repayment date the offset reaches the balance: from then on no interest is charged. Fees, fixed-rate periods and interest-only periods are left out.</p>
      <p>{NOT_ADVICE}</p>
    </section>
  );
}

/** The results, as the owner's simulator draws them (mockups/loan-simulator.html), from one answer and the body it answered. */
export function SimResults({ shown, current, form, set, onAddRedraw }: {
  /** Whether `shown` answers the body now on screen (not dimmed). */
  shown: Shown; current: boolean; form: SimForm; set: <K extends keyof SimForm>(k: K, v: SimForm[K]) => void; onAddRedraw: (date: string, cents: number) => void;
}) {
  // Only these two, never the rest of what the page stores with an answer (its key among them).
  const one: Shown = { body: shown.body, result: shown.result };
  const adv = !!one.body.advanced;
  return (
    <>
      <div className="out"><Tiles {...one} /></div>
      <BalanceChart {...one} />
      {adv && <div className="out"><PropertyCard shown={one} current={current} form={form} set={set} onAddRedraw={onAddRedraw} /></div>}
      {adv && one.result.recycling && <div className="out"><RecyclingCard {...one} /></div>}
      <div className="out"><Milestones {...one} /></div>
      <div className="out"><Years {...one} /></div>
      <Notes advanced={adv} />
    </>
  );
}
