import { useRef, type ReactNode } from 'react';
import type { SimulationResult } from '../api/types';
import { formatMoney } from '../money';
import type { ListKind, SimForm } from './form';
import { dateText, PERIOD } from './words';

export const MIN_NOTE = 'Your repayment in Loan details, taken as the minimum. If you pay more than the bank asks, put the bank’s minimum here.';
export const SIMPLE_NOTE = 'Advanced settings are kept but not counted while Simple is on.';

type TextKey = { [K in keyof SimForm]: SimForm[K] extends string ? K : never }[keyof SimForm];

const LIST_WHAT: Record<ListKind, string> = { lumps: 'Lump sum', redraws: 'Redraw', rates: 'Rate change' };

/**
 * The inputs pane (mockups/loan-simulator.html): Simple shows the loan, the offset account, your repayment, lump sums and
 * rate changes; Advanced adds growth, the bonus, redraws, property and debt recycling. The worked-out boxes and the
 * minimum's line read the answer to the inputs on screen (`answer`, null while there is none), never a sum of their own.
 */
export function SimInputs({ form, set, setList, loanName, answer, repaymentCents }: {
  form: SimForm;
  set: <K extends keyof SimForm>(k: K, v: SimForm[K]) => void;
  setList: (kind: ListKind, change: (list: SimForm[ListKind]) => SimForm[ListKind]) => void;
  /** The loan the scenario started from, for its note and its rate changes' tag; null for figures typed in. */
  loanName: string | null;
  answer: SimulationResult | null;
  /** Your repayment as sent with that answer. */
  repaymentCents: number | null;
}) {
  const adv = form.advanced, per = PERIOD[form.freq];
  const addRefs = useRef<Partial<Record<ListKind, HTMLButtonElement | null>>>({});
  const box = (k: TextKey, label: string, extra: { money?: boolean; numeric?: boolean; type?: 'date'; placeholder?: string } = {}) => (
    <div className="field sm">
      <label htmlFor={`i-${k}`}>{label}</label>
      <input id={`i-${k}`} value={form[k]} onChange={(e) => set(k, e.target.value)}
        {...(extra.type ? { type: extra.type } : { inputMode: extra.numeric ? 'numeric' : 'decimal', autoComplete: 'off' })}
        {...(extra.placeholder ? { placeholder: extra.placeholder } : {})} />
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
  const sec = (title: ReactNode, body: ReactNode) => <div className="sec"><h2>{title}</h2>{body}</div>;

  const minNow = answer?.tiles.minimumNowCents ?? null;
  const minHint = minNow === null ? ''
    : `Minimum now: ${formatMoney(minNow)} a ${per}.${repaymentCents !== null && repaymentCents < minNow ? ' Yours is below it, so the minimum is paid.' : ' Empty pays the minimum.'}`;

  return (
    <section className="pane inputs" aria-label="Inputs">
      <div className="modeswitch">
        <div className="seg" role="group" aria-label="Which settings are counted">
          <button type="button" aria-pressed={!adv} onClick={() => set('advanced', false)}>Simple</button>
          <button type="button" aria-pressed={adv} onClick={() => set('advanced', true)}>Advanced</button>
        </div>
        {!adv && <p className="note">{SIMPLE_NOTE}</p>}
      </div>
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
        <p className="note">Start date: the day the balance is as at. An empty first repayment is one {per} after it.</p>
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
      {sec('Offset account', <>
        <div className="two">{money('offset', 'Balance today')}{money('offsetMonthly', 'Added each month')}</div>
        {adv && box('offGrowth', 'Offset money growth, % a year')}
        <p className="note">Interest is charged on the balance less the offset. A negative amount each month takes money out.</p>
      </>)}
      {sec('Your repayment', <>
        {money('repayment', `What you pay, per ${per}`, 'The minimum')}
        {adv && box('repGrowth', 'Repayment growth, % a year')}
        <p className="note" id="minhint">{minHint}</p>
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
        <p className="note">Paid every year on that date until the loan is paid off.</p>
      </>)}
      {sec(<>Lump sums {add('lumps', 'lump sum')}</>, <>{entries('lumps')}<p className="note">Straight off the loan on the day.</p></>)}
      {adv && sec(<>Redraws {add('redraws', 'redraw')}</>, <>{entries('redraws')}
        <p className="note">Money taken back out, a renovation for example. The minimum is worked out again over the time left.</p></>)}
      {sec(<>Rate changes {add('rates', 'rate change')}</>, <>{entries('rates')}
        <p className="note">The new rate from that date, for both lines. The minimum is worked out again over the time left, as a bank does.</p></>)}
      {adv && sec('Property', <>
        <div className="two">{money('propValue', 'Value today', 'None')}{box('propGrowth', 'Growth, % a year')}</div>
        <p className="note">For equity and LVR. LVR is all the debt against the property over its value, offset not taken off, as a lender judges it.</p>
      </>)}
      {adv && sec(<>Debt recycling <label className="onsw"><input type="checkbox" id="i-drOn" checked={form.drOn} onChange={(e) => set('drOn', e.target.checked)} />On</label></>, <>
        <div className="two">{box('drShare', 'Share recycled, %')}{money('drFixed', 'Plus each year')}</div>
        <div className="two">{box('drLvr', 'Max LVR, %')}{box('drRate', 'Split rate, % a year', { placeholder: 'Home loan rate' })}</div>
        <div className="two">{box('drYield', 'Income yield, % a year')}{box('drGrowth', 'Portfolio growth, % a year')}</div>
        {box('drTax', 'Tax rate with the Medicare levy, %')}
        <p className="note">Once a year, that share of what you paid off above the minimum is borrowed back as an interest-only investment split and invested, kept under the max LVR. Investment income and any tax refund go onto the home loan.</p>
      </>)}
    </section>
  );
}
