import { useRef, useState, type ReactNode } from 'react';
import { Link } from 'react-router-dom';
import type { Account, SimulationResult } from '../api/types';
import { formatMoney } from '../money';
import { InfoTip } from '../ui/InfoTip';
import type { ListKind, SimForm } from './form';
import { loadFolds, saveFolds, type SimFolds } from './simFolds';
import { detailsSummary, strategySummary } from './summaries';
import { dateText, PERIOD } from './words';

export const MIN_NOTE = 'From Loan details. If you pay extra, enter the bank’s minimum.';

type TextKey = { [K in keyof SimForm]: SimForm[K] extends string ? K : never }[keyof SimForm];

const LIST_WHAT: Record<ListKind, string> = { lumps: 'Lump sum', redraws: 'Redraw', rates: 'Rate change' };

const Arrow = ({ open }: { open: boolean }) => <span aria-hidden="true">{open ? '\u25BE' : '\u25B8'}</span>;

/**
 * The inputs pane (mockups/loan-simulator.html, docs/SPEC.md 4.27 "The inputs' layout"): two groups that fold, Loan details
 * (the loan, the offset's balance, rate changes, in Advanced the property) and Strategy (your repayment, into the offset, lump
 * sums, in Advanced the bonus, redraws and debt recycling, which folds on its own). A folded group says back what was typed. The worked-out boxes and the
 * minimum's line read the answer to the inputs on screen (`answer`, null while there is none), never a sum of their own.
 */
export function SimInputs({ form, set, setList, loanName, answer, repaymentCents, property }: {
  form: SimForm;
  set: <K extends keyof SimForm>(k: K, v: SimForm[K]) => void;
  setList: (kind: ListKind, change: (list: SimForm[ListKind]) => SimForm[ListKind]) => void;
  /** The loan the scenario started from, for its note and its rate changes' tag; null for figures typed in. */
  loanName: string | null;
  answer: SimulationResult | null;
  /** Your repayment as sent with that answer. */
  repaymentCents: number | null;
  /**
   * Property's Value from (SPEC 4.27): the open property tracking accounts, what choosing one does (the page reads its
   * valuations and fills the boxes), and, while one is chosen, the note from its valuations and the address of its page.
   */
  property: { accounts: Pick<Account, 'id' | 'name'>[]; choose: (id: string) => void; note: string; link: string | null };
}) {
  const adv = form.advanced, per = PERIOD[form.freq];
  const [folds, setFolds] = useState<SimFolds>(loadFolds);
  const toggle = (k: keyof SimFolds) => { const next = { ...folds, [k]: !folds[k] }; saveFolds(next); setFolds(next); };
  const addRefs = useRef<Partial<Record<ListKind, HTMLButtonElement | null>>>({});
  const box = (k: TextKey, label: string, extra: { money?: boolean; numeric?: boolean; type?: 'date'; placeholder?: string; readOnly?: boolean } = {}) => (
    <div className="field sm">
      <label htmlFor={`i-${k}`}>{label}</label>
      <input id={`i-${k}`} value={form[k]} onChange={(e) => set(k, e.target.value)}
        {...(extra.type ? { type: extra.type } : { inputMode: extra.numeric ? 'numeric' : 'decimal', autoComplete: 'off' })}
        {...(extra.placeholder ? { placeholder: extra.placeholder } : {})} {...(extra.readOnly ? { readOnly: true } : {})} />
    </div>
  );
  const money = (k: TextKey, label: string, placeholder?: string) => box(k, label, { money: true, ...(placeholder ? { placeholder } : {}) });

  const entries = (kind: ListKind) => {
    const rows = form[kind], what = LIST_WHAT[kind];
    if (!rows.length) return <p className="empty">None.</p>;
    return (
      <div className="entries">
        {rows.map((e, i) => {
          const isRate = kind === 'rates';
          const value = 'rate' in e ? e.rate : e.amount;
          return (
            <div className="entry" key={i}>
              <input type="date" id={`e-${kind}-${i}-d`} value={e.date} aria-label={`${what} ${i + 1}, date`}
                onChange={(ev) => setList(kind, (list) => list.map((x, j) => (j === i ? { ...x, date: ev.target.value } : x)) as SimForm[ListKind])} />
              <input id={`e-${kind}-${i}-v`} value={value} inputMode="decimal" autoComplete="off" placeholder={isRate ? '% a year' : '$'}
                aria-label={`${what} ${i + 1}, ${isRate ? 'rate, % a year' : 'amount'}`}
                onChange={(ev) => setList(kind, (list) => list.map((x, j) => (j === i ? (isRate ? { ...x, rate: ev.target.value } : { ...x, amount: ev.target.value }) : x)) as SimForm[ListKind])} />
              <button type="button" className="linkbtn" aria-label={`Remove ${what.toLowerCase()} ${i + 1}`}
                onClick={() => { setList(kind, (list) => list.filter((_, j) => j !== i) as SimForm[ListKind]); addRefs.current[kind]?.focus(); }}>Remove</button>
              {'fromLoan' in e && e.fromLoan && <span className="tag now">From {loanName ?? 'the loan'}</span>}
            </div>
          );
        })}
      </div>
    );
  };
  const add = (kind: ListKind, what: string) => (
    <button type="button" className="btn ghost sm" aria-label={`Add a ${what}`} ref={(el) => { addRefs.current[kind] = el; }}
      onClick={() => {
        setList(kind, (list) => [...list, kind === 'rates' ? { date: '', rate: '', fromLoan: false } : { date: '', amount: '' }] as SimForm[ListKind]);
        // The new row's date box, once drawn.
        const at = form[kind].length;
        setTimeout(() => document.getElementById(`e-${kind}-${at}-d`)?.focus());
      }}>+ Add</button>
  );
  const sec = (title: ReactNode, body: ReactNode) => <div className="sec"><h3>{title}</h3>{body}</div>;
  const group = (k: 'details' | 'strategy', name: string, summary: () => string, body: ReactNode) => (
    <div className="simgroup">
      <h2 className="ghead"><button type="button" aria-expanded={!folds[k]} onClick={() => toggle(k)}><Arrow open={!folds[k]} /> {name}</button></h2>
      {folds[k] ? (() => { const line = summary(); return <p className="gsum" title={line}>{line}</p>; })() : body}
    </div>
  );

  const minNow = answer?.tiles.minimumNowCents ?? null;
  const minHint = minNow === null ? ''
    : `The minimum is ${formatMoney(minNow)} a ${per} now.${repaymentCents !== null && repaymentCents < minNow ? ' Yours is below it, so the minimum is paid.' : ''}`;

  return (
    <section className="pane inputs" aria-label="Inputs">
      <div className="modeswitch">
        <div className="seg" role="group" aria-label="Which settings are counted">
          <button type="button" aria-pressed={!adv} onClick={() => set('advanced', false)}>Simple</button>
          <button type="button" aria-pressed={adv} onClick={() => set('advanced', true)}>Advanced</button>
        </div>
      </div>
      {group('details', 'Loan details', () => detailsSummary(form), <>
        {sec('Loan', <>
          {money('balance', 'Balance owing', '0.00')}
          <div className="two">
            {box('rate', 'Interest rate, % a year', { placeholder: '0.00' })}
            <div className="field sm">
              <label htmlFor="i-freq">How often</label>
              <select id="i-freq" value={form.freq} onChange={(e) => set('freq', e.target.value as SimForm['freq'])}>
                <option value="weekly">Weekly</option><option value="fortnightly">Fortnightly</option><option value="monthly">Monthly</option>
              </select>
            </div>
          </div>
          <div className="two">{box('start', 'Start date', { type: 'date' })}{box('first', 'First repayment', { type: 'date' })}</div>
          <p className="note">Empty first repayment: one {per} after the start.</p>
          <fieldset className="setby"><legend>Set the loan by</legend>
            <label className="check"><input type="radio" name="by" value="term" checked={form.by === 'term'} onChange={() => set('by', 'term')} />Remaining term</label>
            <label className="check"><input type="radio" name="by" value="minimum" checked={form.by === 'minimum'} onChange={() => set('by', 'minimum')} />Minimum repayment</label>
          </fieldset>
          {form.by === 'term' ? <>
            <div className="two">{box('termYears', 'Remaining term, years', { numeric: true })}{box('termMonths', 'and months', { numeric: true })}</div>
            <div className="field sm"><label htmlFor="i-minout">Minimum repayment, worked out</label>
              <input id="i-minout" readOnly value={answer ? `${formatMoney(answer.term.minimumCents)} a ${per}` : ''} /></div>
          </> : <>
            {money('minimum', `Minimum repayment, per ${per}`)}
            {loanName !== null && <p className="note">{MIN_NOTE}</p>}
            <div className="field sm"><label htmlFor="i-termout">Remaining term, worked out</label>
              <input id="i-termout" readOnly value={answer ? `${answer.term.periods} repayments, the last on ${dateText(answer.term.endDate)}` : ''} /></div>
          </>}
        </>)}
        {sec(<span>Offset account <InfoTip label="About the offset"><span>Interest is charged on the balance less the offset.</span></InfoTip></span>,
          money('offset', 'Balance today'))}
        {sec(<>Rate changes {add('rates', 'rate change')}</>, entries('rates'))}
        {adv && sec(<span>Property <InfoTip label="About LVR"><span>LVR is all debt on the property over its value; the offset is not taken off.</span></InfoTip></span>, <>
          <div className="field sm"><label htmlFor="i-propFrom">Value from</label>
            <select id="i-propFrom" value={form.propFrom} onChange={(e) => property.choose(e.target.value)}>
              <option value="">Typed in</option>
              {property.accounts.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
            </select></div>
          <div className="two">
            {form.propFrom ? box('propValue', 'Value today', { money: true, readOnly: true }) : money('propValue', 'Value today', 'None')}
            {box('propGrowth', 'Growth, % a year')}
          </div>
          {form.propFrom && property.link && <p className="note">{property.note ? `${property.note} ` : ''}<Link to={property.link}>See its valuations</Link></p>}
        </>)}
      </>)}
      {group('strategy', 'Strategy', () => strategySummary(form), <>
        {sec('What you choose to pay', <>
          {money('repayment', `Your repayment, per ${per}`, 'The minimum')}
          {adv && box('repGrowth', 'Repayment growth, % a year')}
          <p className="note" id="minhint">{minHint}</p>
        </>)}
        {sec('Into the offset', <>
          {money('offsetMonthly', 'Added each month')}
          {adv && box('offGrowth', 'Offset money growth, % a year')}
          <p className="note">A negative monthly amount takes money out.</p>
        </>)}
        {adv && sec('Yearly bonus', <>
          <div className="two">{money('bonus', 'Amount', 'None')}{box('bonusDate', 'First paid', { type: 'date' })}</div>
          <div className="two">
            {box('bonusGrowth', 'Growth, % a year')}
            <div className="field sm"><label htmlFor="i-bonusTo">Goes to</label>
              <select id="i-bonusTo" value={form.bonusTo} onChange={(e) => set('bonusTo', e.target.value as SimForm['bonusTo'])}>
                <option value="loan">The loan</option><option value="offset">The offset account</option>
              </select></div>
          </div>
        </>)}
        {sec(<>Lump sums {add('lumps', 'lump sum')}</>, entries('lumps'))}
        {adv && sec(<>Redraws {add('redraws', 'redraw')}</>, <>{entries('redraws')}
          <p className="note">Money taken back out of the loan.</p></>)}
        {adv && sec(<>
          <span>
            <button type="button" className="fold" aria-expanded={!folds.recycling} onClick={() => toggle('recycling')}><Arrow open={!folds.recycling} /> Debt recycling</button>
            {' '}<InfoTip label="About debt recycling">
              <span>Each year that share of what you paid above the minimum is borrowed back as an interest-only split and invested, within the max LVR.</span>
              <span>Income and tax refunds go onto the home loan.</span>
            </InfoTip>
          </span>
          <label className="onsw"><input type="checkbox" id="i-drOn" checked={form.drOn} onChange={(e) => set('drOn', e.target.checked)} />On</label>
        </>, !folds.recycling && <>
          <div className="two">{box('drShare', 'Share recycled, %')}{money('drFixed', 'Plus each year')}</div>
          <div className="two">{box('drLvr', 'Max LVR, %')}{box('drRate', 'Split rate, % a year', { placeholder: 'Home loan rate' })}</div>
          <div className="two">{box('drYield', 'Income yield, % a year')}{box('drGrowth', 'Portfolio growth, % a year')}</div>
          {box('drTax', 'Tax rate with the Medicare levy, %')}
        </>)}
      </>)}
    </section>
  );
}
