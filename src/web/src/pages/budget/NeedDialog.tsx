import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { api, ApiError, errorText } from '../../api';
import type { BudgetCategory, CategoryNeed, NeedByDate, NeedChoice, NeedMode, NeedPreview, NeedWrite, Priority } from '../../api/types';
import { loanNeedWarnings } from '../../budget/logic';
import { today } from '../../clock';
import { DATE_ENTRY_HELP, dayYearText, numericDate } from '../../dates';
import { L, PRIORITY_OPTION } from '../../labels';
import { formatMoney } from '../../money';
import { useInvalidatePlan } from '../../queries';
import { Dialog } from '../../ui/Dialog';
import { useToast } from '../../ui/Toast';
import { DateBox } from '../account/DateBox';
import { dropsStored, everyMonthsOf, initialValues, needBody, scheduleUntouched, type NeedFormValues, type Repeat } from './needForm';
import { Field } from './ScheduleFields';

const KIND_TEXT: Record<NeedChoice, string> = {
  none: 'Nothing', weekly: 'An amount each week', fortnightly: 'An amount each fortnight', monthly: 'An amount each month', byDate: 'An amount by a date',
};
const KINDS = Object.keys(KIND_TEXT) as NeedChoice[];
const AMOUNT_LABEL: Record<NeedChoice, string> = { none: '', weekly: 'Amount a week', fortnightly: 'Amount a fortnight', monthly: 'Amount a month', byDate: 'Amount' };

/** The two ways a need treats money left over, in the owner's words. */
const MODE_LABEL: Record<NeedMode, string> = { topUp: 'Top up to this amount', setAside: 'Set aside this much every time' };
const MODE_HINT: Record<'month' | 'cycle', Record<NeedMode, string>> = {
  month: { topUp: 'Money left over from last month counts towards it.', setAside: 'Adds the full amount whatever is left over. Builds a balance.' },
  // A need by a date (docs/SPEC.md 4.15): judged by what is assigned in each cycle of its dates.
  cycle: { topUp: 'Money left over when a new cycle starts counts towards it.', setAside: 'Asks for the full amount every cycle, whatever is left over.' },
};
const MODES: readonly NeedMode[] = ['topUp', 'setAside'];

const REPEATS: readonly [Repeat, string][] = [['m1', 'Every month'], ['m3', 'Every 3 months'], ['m6', 'Every 6 months'], ['m12', 'Every year'], ['custom', 'Custom…']];
const STALE = 'need_by_date_stale';

const ordinal = (n: number) => `${n}${n % 100 >= 11 && n % 100 <= 13 ? 'th' : ['th', 'st', 'nd', 'rd'][n % 10] ?? 'th'}`;
const daysWords = (n: number) => `${Math.abs(n)} ${Math.abs(n) === 1 ? 'day' : 'days'} ${n > 0 ? 'after' : 'before'}`;
const monthsWords = (n: number) => (n === 1 ? 'every month' : n === 12 ? 'every year' : `every ${n} months`);

/** What one opening of the window edits: read once when it opens and held, whatever a refresh brings. */
type Opening = { status: 'loading' } | { status: 'failed'; message: string } | { status: 'ready'; need: CategoryNeed; reading: number };

/**
 * "What X needs" (SPEC 4.9, "A category's need"; mockups/need-window.html). One read when it opens, `GET
 * /categories/{id}/need`, never a cached list; the form is built once from that answer and held, so nothing a refresh
 * brings replaces it. Save is one `PUT` built by `needBody` from the read and the form's values. The only time the form
 * is rebuilt is Read it again, after the server says the need by a date it was read with is gone.
 */
export function NeedDialog({ budgetId, category, onClose }: { budgetId: string; category: BudgetCategory; onClose: () => void }) {
  const [c] = useState(category);
  const [opening, setOpening] = useState<Opening>({ status: 'loading' });
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    let live = true;
    api.forBudget(budgetId).getNeed(c.id).then(
      (need) => { if (live) setOpening({ status: 'ready', need, reading: 0 }); },
      (e: unknown) => { if (live) setOpening({ status: 'failed', message: errorText(e) }); },
    );
    return () => { live = false; };
  }, [attempt, budgetId, c.id]);

  /** Read it again: the form is rebuilt from the new answer, or keeps everything and says why it could not be. */
  const reread = async (): Promise<string | null> => {
    try {
      const need = await api.forBudget(budgetId).getNeed(c.id);
      setOpening((o) => ({ status: 'ready', need, reading: o.status === 'ready' ? o.reading + 1 : 0 }));
      return null;
    } catch (e) {
      return errorText(e);
    }
  };

  if (opening.status === 'ready') {
    return <NeedForm key={opening.reading} budgetId={budgetId} category={c} read={opening.need} onClose={onClose} onReread={reread} />;
  }
  return (
    <Dialog label={`What ${c.name} needs`} onClose={onClose}>
      <h2>What {c.name} needs</h2>
      {opening.status === 'loading' ? <p aria-busy="true">Loading…</p> : <p className="err" role="alert">{opening.message}</p>}
      <div className="btnrow">
        {opening.status === 'failed' && (
          <button className="btn blue" type="button" onClick={() => { setOpening({ status: 'loading' }); setAttempt((n) => n + 1); }}>Try again</button>
        )}
        <button className="btn ghost" type="button" onClick={onClose}>Cancel</button>
      </div>
    </Dialog>
  );
}

/** The read's own stored repeat as a Repeats choice: its words, or its months and what else it keeps. */
function storedLabel(b: NeedByDate): string {
  if (!b.stored.offered) return b.stored.words ?? 'As stored';
  const words = monthsWords(b.everyMonths ?? 1);
  return [words.charAt(0).toUpperCase() + words.slice(1), b.stored.weekendRule ? 'moved off the weekend' : '', b.stored.daysAfter ? daysWords(b.stored.daysAfter) : '']
    .filter(Boolean).join(', ');
}

/** ", moved to the Monday after a weekend, 2 days after": what a kept schedule adds to the sentence. */
function keptTail(b: NeedByDate): string {
  const parts = [b.stored.daysAfter ? daysWords(b.stored.daysAfter) : '',
    b.stored.weekendRule === 'previousWeekday' ? 'moved to the Friday before a weekend' : b.stored.weekendRule === 'nextWeekday' ? 'moved to the Monday after a weekend' : ''];
  const shown = parts.filter(Boolean);
  return shown.length ? ', ' + shown.join(', ') : '';
}

/** The server's words for a stored repeat, after an amount: "every 2 weeks", "on the last day of the month". */
function storedPhrase(words: string): string {
  const lower = words.charAt(0).toLowerCase() + words.slice(1);
  if (words.startsWith('Every ')) return lower;
  if (words.startsWith('The ')) return 'on ' + lower;
  return 'on the ' + lower;
}

type Preview = { state: 'checking' } | { state: 'refused'; message: string } | { state: 'ready'; preview: NeedPreview };

/** The server's dates for the body the form would send: once on opening, then about 300 ms after the last change. */
function useNeedPreview(budgetId: string, categoryId: string, body: NeedWrite | { error: string } | null): Preview {
  const [preview, setPreview] = useState<Preview>({ state: 'checking' });
  const first = useRef(true);
  const key = JSON.stringify(body);
  useEffect(() => {
    if (body === null) return;
    if ('error' in body) { setPreview({ state: 'refused', message: body.error }); return; }
    let live = true;
    const ask = () => {
      api.forBudget(budgetId).previewNeed(categoryId, body).then(
        (p) => { if (live) setPreview({ state: 'ready', preview: p }); },
        (e: unknown) => { if (live) setPreview({ state: 'refused', message: e instanceof ApiError ? e.message : 'Could not reach the server to check the dates.' }); },
      );
    };
    if (first.current) { first.current = false; ask(); return () => { live = false; }; }
    const timer = window.setTimeout(ask, 300);
    return () => { live = false; window.clearTimeout(timer); };
    // The key covers every input that changes the request.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key, budgetId, categoryId]);
  return preview;
}

function NeedForm({ budgetId, category: c, read, onClose, onReread }: {
  budgetId: string; category: BudgetCategory; read: CategoryNeed; onClose: () => void; onReread: () => Promise<string | null>;
}) {
  const rb = read.byDate;
  const mayHold = read.mayHold !== false;
  const [opened] = useState(() => initialValues(read, today()));
  const [v, setV] = useState<NeedFormValues>(opened);
  /** Each handler sets the one field the person acted on, and nothing else. */
  const set = <K extends keyof NeedFormValues>(k: K, value: NeedFormValues[K]) => setV((f) => ({ ...f, [k]: value }));
  const [error, setError] = useState('');
  const [stale, setStale] = useState(false);
  const [warnings, setWarnings] = useState<string[]>([]);
  const [warned, setWarned] = useState('');
  const [busy, setBusy] = useState(false);
  const sending = useRef(false);
  const dueBox = useRef<HTMLInputElement>(null);
  const toast = useToast();
  const invalidate = useInvalidatePlan();

  const kind = v.kind;
  const body = needBody(read, v, today());
  const previewBody = kind === 'byDate' ? ('error' in body ? needBody(read, v, today(), 0) : body) : null;
  const preview = useNeedPreview(budgetId, c.id, previewBody);
  const sentRepeat = previewBody && !('error' in previewBody) ? previewBody.byDate?.repeat : undefined;
  const cents = 'error' in body ? 0 : body.amountCents ?? 0;
  // Worked out from the read and the form, never from the preview, so it shows before any answer.
  const drops = dropsStored(read, body);
  const storedChosen = !!rb && v.repeat === 'stored';
  const untouched = scheduleUntouched(read, v, today());

  /** While the PUT is out the window stays: Cancel and Escape wait for the answer. */
  const close = () => { if (!sending.current) onClose(); };

  async function save() {
    if (sending.current) return;
    setError('');
    setStale(false);
    if ('error' in body) return setError(body.error);
    // A loan's repayment can be lowered or removed, but only after a warning (brief 5.6). An unedited form warns of nothing.
    const changed = JSON.stringify(body) !== JSON.stringify(needBody(read, opened, today()));
    const repayment = read.loan.repaymentCents;
    const found = read.loan.isRepayment && repayment !== null && changed ? loanNeedWarnings({
      kind: body.kind, amountCents: body.amountCents ?? 0, active: body.byDate?.isActive ?? true, priority: v.priority, scheduleChanged: scheduleChanged(body),
    }, repayment) : [];
    setWarnings(found);
    const shown = found.join(' | ');
    if (found.length && shown !== warned) return setWarned(shown);
    sending.current = true;
    setBusy(true);
    try {
      await api.forBudget(budgetId).setNeed(c.id, body);
      toast(`${c.name}: ${body.kind === 'none' ? 'needs nothing now' : 'saved'}`);
      await invalidate(budgetId);
      sending.current = false;
      onClose();
    } catch (e) {
      // The server's words; the form and everything typed stay, and nothing else is sent.
      setError(errorText(e));
      setStale(e instanceof ApiError && e.code === STALE);
      sending.current = false;
      setBusy(false);
    }
  }

  /** Whether the schedule sent is not the loan's own: a kept one as the read says, a new one unless monthly every month. */
  function scheduleChanged(b: NeedWrite): boolean {
    if (b.kind !== 'byDate' || !b.byDate) return false;
    if (b.byDate.repeat === 'keep') return !read.loan.scheduleFollows;
    return !(read.loan.frequency === 'monthly' && b.byDate.everyMonths === 1);
  }

  async function readAgain() {
    const why = await onReread();
    if (why) setError(why);
  }

  function keyDown(e: KeyboardEvent<HTMLDivElement>) {
    // A key a control inside handled (the calendar taking a day, a list choosing) is not a save.
    if (e.key !== 'Enter' || e.defaultPrevented || e.shiftKey || e.altKey) return;
    if (!(e.target instanceof HTMLInputElement) || e.target.type === 'radio' || e.target.type === 'checkbox') return;
    e.preventDefault();
    if (!e.repeat) void save();
  }

  const kinds = mayHold ? KINDS : (['none'] as NeedChoice[]);
  const repeats: readonly [Repeat, string][] = rb && rb.repeat === 'keep' ? [['stored', storedLabel(rb)], ...REPEATS] : REPEATS;
  const legacyNote = storedChosen && rb && !rb.stored.offered
    ? (/^Every (\d+ )?weeks?$/.test(rb.stored.words ?? '') ? 'Weekly and fortnightly dates are no longer offered here. Use an amount each week or fortnight.'
      : 'This repeat is no longer offered. It keeps working until you change it.')
    : '';
  const quiet = [legacyNote, storedChosen ? 'Choose a repeat to change the date.' : ''].filter(Boolean).join(' ');
  const dropWords = [drops.weekendRule ? 'Saving this drops its weekend rule.' : '', drops.daysAfter ? `Saving this drops its ${daysWords(drops.daysAfter)}.` : '']
    .filter(Boolean).join(' ');

  /** The one-line sentence: the form's amount and Repeats, the preview's first date and day of the month. */
  function sentence(p: NeedPreview): string {
    const amt = formatMoney(cents);
    const first = p.nextDates[0];
    const next = first ? `, next on ${dayYearText(first)}` : '';
    if (storedChosen && rb && !rb.stored.offered) return `${amt} ${storedPhrase(rb.stored.words ?? '')}${keptTail(rb)}${next}.`;
    const kept = sentRepeat === 'keep' && rb;
    const tail = kept ? keptTail(rb) : '';
    const dom = p.schedule?.dayOfMonth ?? (kept ? rb.dayOfMonth : null);
    const n = p.schedule?.everyMonths ?? (kept ? rb.everyMonths : null) ?? everyMonthsOf(v) ?? 1;
    if (n === 12) return `${amt} every year${tail}${next}.`;
    if (n === 1) return `${amt}${dom === null ? '' : ` on the ${ordinal(dom)} of`} every month${tail}${next}.`;
    return `${amt} every ${n} months${dom === null ? '' : ` on the ${ordinal(dom)}`}${tail}${next}.`;
  }

  return (
    <Dialog label={`What ${c.name} needs`} onClose={close}>
      <div onKeyDown={keyDown} style={{ display: 'contents' }}>
        <h2>What {c.name} needs</h2>
        {!mayHold && <p className="warnbox">{read.mayHoldDetail ?? `${c.name} cannot hold a need. Choose Nothing to remove it.`}</p>}
        <Field id="nd-kind" label={L.needed}>
          <select id="nd-kind" value={kind} onChange={(e) => set('kind', e.target.value as NeedChoice)}>
            {kinds.map((k) => <option key={k} value={k}>{KIND_TEXT[k]}</option>)}
          </select>
        </Field>
        {kind !== 'none' && kind !== 'byDate' && (
          <Field id="nd-amount" label={AMOUNT_LABEL[kind]}>
            <input id="nd-amount" inputMode="decimal" placeholder="0.00" value={v.amount} onChange={(e) => set('amount', e.target.value)} />
          </Field>
        )}
        {kind === 'byDate' && (
          <>
            <div className="two">
              <Field id="nd-amount" label="Amount">
                <input id="nd-amount" inputMode="decimal" placeholder="0.00" value={v.amount} onChange={(e) => set('amount', e.target.value)} />
              </Field>
              <Field id="nd-due" label="Next due">
                <div className="datebox">
                  {storedChosen && rb ? (
                    // The stored repeat sends no date: the read's own date, shown and not editable.
                    <input id="nd-due" readOnly aria-readonly="true" value={numericDate(rb.nextDue)} />
                  ) : (
                    <>
                      <DateBox id="nd-due" ref={dueBox} value={v.due} today={today()} placeholder="dd/mm/yyyy" onType={(text) => set('due', text)}
                        onPicked={() => undefined} onUnreadable={() => setError(DATE_ENTRY_HELP)} />
                      <button type="button" className="calbtn" tabIndex={-1} aria-label="Choose the next due date" aria-haspopup="dialog"
                        onMouseDown={(e) => e.preventDefault()} onClick={() => { dueBox.current?.blur(); dueBox.current?.focus(); }}>
                        <svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true"><rect x="2" y="3" width="12" height="11" rx="2" fill="none" stroke="currentColor" strokeWidth="1.5" /><path d="M2 6.5h12M5.5 1.5v3M10.5 1.5v3" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" /></svg>
                      </button>
                    </>
                  )}
                </div>
              </Field>
            </div>
            {rb?.ended && untouched && <p className="quiet">This one has no more dates.</p>}
            <Field id="nd-repeat" label="Repeats">
              <select id="nd-repeat" value={v.repeat} onChange={(e) => set('repeat', e.target.value as Repeat)}>
                {repeats.map(([value, text]) => <option key={value} value={value}>{text}</option>)}
              </select>
            </Field>
            {quiet && <p className="quiet">{quiet}</p>}
            {v.repeat === 'custom' && (
              <div className="custom" role="group" aria-label="Custom repeat">
                Every
                <input id="nd-months" inputMode="numeric" value={v.months} onChange={(e) => set('months', e.target.value)} aria-label="Every how many months" />
                months
              </div>
            )}
            <div className="preview sayback" aria-live="polite">
              {preview.state === 'checking' && <small>Checking the dates…</small>}
              {preview.state === 'refused' && <span className="neg">{preview.message}</span>}
              {preview.state === 'ready' && (
                <>
                  <b>{sentence(preview.preview)}</b>
                  {preview.preview.nextDates.length > 1 && <small>Next dates: {preview.preview.nextDates.map((d) => dayYearText(d)).join(' · ')}</small>}
                </>
              )}
            </div>
          </>
        )}
        {kind !== 'none' && (
          <div className="field sm oneline">
            <label htmlFor="nd-priority">If money is short</label>
            <select id="nd-priority" value={v.priority} onChange={(e) => set('priority', e.target.value as Priority)}>
              {(Object.keys(PRIORITY_OPTION) as Priority[]).map((p) => <option key={p} value={p}>{PRIORITY_OPTION[p]}</option>)}
            </select>
          </div>
        )}
        {kind !== 'none' && (
          <fieldset className="modes">
            <legend>{kind === 'byDate' ? 'Money left over' : 'Money left over from last month'}</legend>
            {MODES.map((m) => (
              <label key={m} className="check">
                <input type="radio" name="nd-mode" value={m} checked={v.mode === m} onChange={() => set('mode', m)} aria-describedby={`nd-mode-${m}`} />
                <span><b>{MODE_LABEL[m]}</b><small id={`nd-mode-${m}`}>{MODE_HINT[kind === 'byDate' ? 'cycle' : 'month'][m]}</small></span>
              </label>
            ))}
          </fieldset>
        )}
        {kind === 'byDate' && (
          <label className="check"><input type="checkbox" checked={v.active} onChange={(e) => set('active', e.target.checked)} /> Active (an inactive need asks for nothing)</label>
        )}
        {dropWords && <p className="quiet">{dropWords}</p>}
        {error && <p className="err" role="alert">{error}</p>}
        {warnings.length > 0 && (
          <div className="warnbox" role="alert">
            {warnings.map((w) => <p key={w}>{w}</p>)}
          </div>
        )}
        <div className="btnrow">
          <button className="btn blue" type="button" disabled={busy} onClick={() => void save()}>{warnings.length > 0 ? 'Save anyway' : 'Save'}</button>
          {stale && <button className="btn" type="button" onClick={() => void readAgain()}>Read it again</button>}
          <button className="btn ghost" type="button" onClick={close}>Cancel</button>
        </div>
      </div>
    </Dialog>
  );
}
