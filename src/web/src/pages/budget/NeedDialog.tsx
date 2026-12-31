import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { api, ApiError, errorText } from '../../api';
import type { BudgetCategory, CategoryNeed, NeedByDate, NeedChoice, NeedMode, NeedPreview, NeedPreviewRepeat, NeedWrite, SavingsPriority, SpendingPriority } from '../../api/types';
import { isSavings, loanNeedWarnings } from '../../budget/logic';
import { today } from '../../clock';
import { DATE_ENTRY_HELP, dayYearText, numericDate, parseDateEntry } from '../../dates';
import { L, PRIORITY_LINE, PRIORITY_OPTION, SAVINGS_OPTION } from '../../labels';
import { formatMoney, parseAmountEntry } from '../../money';
import { useInvalidatePlan } from '../../queries';
import { Dialog } from '../../ui/Dialog';
import { Seg } from '../../ui/Seg';
import { useToast } from '../../ui/Toast';
import { DateBox } from '../account/DateBox';
import { dropsStored, everyMonthsOf, initialValues, needBody, removesStored, saveFromMonths, scheduleUntouched, type NeedFormValues, type Repeat, type SaveKind } from './needForm';
import { Field } from './ScheduleFields';

const KIND_TEXT: Record<NeedChoice, string> = {
  none: 'Nothing', weekly: 'Each week', fortnightly: 'Each fortnight', monthly: 'Each month', byDate: 'By a date',
};
const KINDS = Object.keys(KIND_TEXT) as NeedChoice[];
const SIDES = [['spend', 'Spending'], ['save', 'Savings']] as const;
const SAVE_KINDS: readonly SaveKind[] = ['weekly', 'fortnightly', 'monthly', 'none'];

/** The two ways a need treats money left over, in the owner's words. */
const MODE_LABEL: Record<NeedMode, string> = { topUp: 'Top up to this amount', setAside: 'Set aside this much every time' };
const MODE_HINT: Record<'month' | 'cycle', Record<NeedMode, string>> = {
  month: { topUp: 'Left-over money counts towards it.', setAside: 'Left-over money is kept and a balance builds.' },
  // A need by a date repeating every month or more often (docs/SPEC.md 4.15): top up counts what is left over.
  cycle: { topUp: 'Left-over money counts towards it.', setAside: 'Left-over money is kept; every cycle asks for the full amount.' },
};
/** Top up on a need by a date that does not repeat: the money on its line counts (no half-way date, SPEC 2.2). */
const ONE_OFF_TOP_UP = 'Money on this line counts towards it.';
/** Top up on a repeat longer than a month: it turns half-way between its dates (SPEC 2.2, "The half-way date"). */
const LONG_TOP_UP = "Money on this line counts towards it. If it leaves early on, it's asked for again.";
/** Shown with {@link LONG_TOP_UP} only, beneath the modes (owner, 21 December 2026). */
const LONG_TOP_UP_WARNING = "Top up works when it's paid regularly, close to its date. If it isn't, choose Set aside or set the date to when you pay it.";
const MODES: readonly NeedMode[] = ['topUp', 'setAside'];

const REPEATS: readonly [Repeat, string][] = [['once', 'Does not repeat'], ['m1', 'Every month'], ['m3', 'Every 3 months'], ['m6', 'Every 6 months'], ['m12', 'Every year'], ['custom', 'Custom…']];
const MONTH_NAMES = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'];
/** "January 2027" for 2027-01. */
const monthWords = (ym: string) => `${MONTH_NAMES[Number(ym.slice(5, 7)) - 1] ?? ''} ${ym.slice(0, 4)}`;
const STALE = 'need_by_date_stale';
/** The need was changed after the window read it: the PUT carried a stamp that is no longer the stored need's. */
const CHANGED = 'need_changed';
const isStale = (e: unknown) => e instanceof ApiError && (e.code === STALE || e.code === CHANGED);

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

/** "Keeps its weekend rule. Keeps its 2 days after.": said under Repeats while the stored repeat is chosen. */
function keptWords(b: NeedByDate): string {
  return [b.stored.weekendRule ? 'Keeps its weekend rule.' : '', b.stored.daysAfter ? `Keeps its ${daysWords(b.stored.daysAfter)}.` : ''].filter(Boolean).join(' ');
}

/** The stored repeat in words for the removal line: the server's words, or the read's months and day. */
function storedRepeatWords(b: NeedByDate): string {
  if (b.repeat === 'once') return 'does not repeat';
  if (!b.stored.offered) return b.stored.words ?? 'as stored';
  const months = monthsWords(b.everyMonths ?? 1);
  return [`${months}${b.dayOfMonth === null ? '' : ` on the ${ordinal(b.dayOfMonth)}`}`, b.stored.weekendRule ? 'moved off the weekend' : '',
    b.stored.daysAfter ? daysWords(b.stored.daysAfter) : ''].filter(Boolean).join(', ');
}

/** ", 2 days after, moved to the Monday after a weekend": what the answer's offset and weekend rule add to the sentence. */
function ruleTail(r: NeedPreviewRepeat): string {
  const parts = [r.daysAfter ? daysWords(r.daysAfter) : '',
    r.weekendRule === 'previousWeekday' ? 'moved to the Friday before a weekend' : r.weekendRule === 'nextWeekday' ? 'moved to the Monday after a weekend' : ''];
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

/**
 * The server's answer for the body the form would send: once on opening, then about 300 ms after the last change. An
 * answer is kept with the whole body it answered, and is returned only while the form would still send exactly that body:
 * otherwise the window says it is checking, so nothing it says back mixes what is on screen now with an answer to
 * something else. Everything the sentence and dates say is in the answer (its amount, repeat and dates), so the window
 * composes nothing from the form or the read. `coversFor` is the server's word on whether a body covers a loan's
 * repayments, only for an answer to exactly that body (undefined otherwise).
 */
function useNeedPreview(budgetId: string, categoryId: string, body: NeedWrite | { error: string } | null) {
  const [answer, setAnswer] = useState<{ whole: string; preview: Preview } | null>(null);
  const first = useRef(true);
  const sentKey = JSON.stringify(body);
  useEffect(() => {
    if (body === null || 'error' in body) return;
    let live = true;
    const ask = () => {
      api.forBudget(budgetId).previewNeed(categoryId, body).then(
        (p) => { if (live) setAnswer({ whole: sentKey, preview: { state: 'ready', preview: p } }); },
        (e: unknown) => {
          if (live) setAnswer({ whole: sentKey, preview: { state: 'refused', message: e instanceof ApiError ? e.message : 'Could not reach the server to check the dates.' } });
        },
      );
    };
    if (first.current) { first.current = false; ask(); return () => { live = false; }; }
    const timer = window.setTimeout(ask, 300);
    return () => { live = false; window.clearTimeout(timer); };
    // The key covers every input that changes the request.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [sentKey, budgetId, categoryId]);
  const coversFor = (b: NeedWrite): boolean | null | undefined =>
    answer && answer.whole === JSON.stringify(b) && answer.preview.state === 'ready' ? answer.preview.preview.coversLoan : undefined;
  const shown: Preview = body !== null && 'error' in body ? { state: 'refused', message: body.error }
    : answer && answer.whole === sentKey ? answer.preview : { state: 'checking' };
  return { shown, coversFor };
}

/** A button's click fires again on key repeat: a held Enter or Space is refused on the button's own keydown. */
const refuseHeld = (e: KeyboardEvent<HTMLButtonElement>) => { if (e.repeat && (e.key === 'Enter' || e.key === ' ')) e.preventDefault(); };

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
  /**
   * A loan warning: its own state, for the one body it was drawn for, confirmed only by its own Save anyway (below the
   * buttons, so nothing above Save moves). Save never confirms it, so no press aimed at Save lands on the confirm.
   */
  const [warning, setWarning] = useState<{ body: string; words: string[] } | null>(null);
  const [busy, setBusy] = useState(false);
  const sending = useRef(false);
  const dueBox = useRef<HTMLInputElement>(null);
  const toast = useToast();
  const invalidate = useInvalidatePlan();

  // On the savings side the need is what savings says: never by a date, so nothing below asks about dates.
  const saves = v.side === 'save';
  const kind: NeedChoice = saves ? v.saveKind : v.kind;
  const body = needBody(read, v, today());
  // The body with the amount set aside: what the schedule would be whatever the amount box holds.
  const shape = needBody(read, v, today(), 0);
  // An amount kind is asked too on a loan's repayment, for the server's word on whether it covers the repayments.
  const previewBody = kind === 'byDate' || (read.loan.isRepayment && kind !== 'none') ? ('error' in body ? shape : body) : null;
  const { shown: preview, coversFor } = useNeedPreview(budgetId, c.id, previewBody);
  // The body as the form would send it now, for a save that waited on the server to see whether the form moved meanwhile.
  const current = useRef('');
  current.current = JSON.stringify(body);
  const checking = useRef(false);
  const cents = kind === 'none' ? 0 : parseAmountEntry(v.amount, read.amountCents);
  const amountReadable = cents !== null && cents >= 0;
  // Worked out from the read and the form, never from the preview, so they show before any answer.
  const drops = dropsStored(read, shape);
  const removes = removesStored(read, shape);
  const storedChosen = !!rb && v.repeat === 'stored';
  const untouched = scheduleUntouched(read, v, today());

  /** While the PUT is out the window stays: Cancel and Escape wait for the answer. */
  const close = () => { if (!sending.current) onClose(); };

  /** Save: sends the body, unless a loan warning applies to it; then the warning is shown, and only its Save anyway sends. */
  async function save() {
    if (sending.current || checking.current) return;
    setError('');
    setStale(false);
    if ('error' in body) return setError(body.error);
    // A loan's repayment can be lowered or removed, but only after a warning (brief 5.6). An unedited form warns of nothing.
    const changed = JSON.stringify(body) !== JSON.stringify(needBody(read, opened, today()));
    const { repaymentCents, frequency } = read.loan;
    let found: string[] = [];
    if (read.loan.isRepayment && repaymentCents !== null && frequency !== null && changed) {
      // Whether it covers the repayments over a year is the server's word for exactly this body: the answer already in, or
      // asked now. Nothing or an inactive need asks for nothing, so needs no word.
      const asks = body.kind !== 'none' && body.byDate?.isActive !== false;
      let covers = asks ? coversFor(body) : null;
      if (covers === undefined) {
        checking.current = true;
        try {
          covers = (await api.forBudget(budgetId).previewNeed(c.id, body)).coversLoan;
        } catch (e) {
          // The PUT would be refused the same way: its words, and Read it again when the need changed meanwhile.
          setError(errorText(e));
          setStale(isStale(e));
          return;
        } finally {
          checking.current = false;
        }
        // The form moved while the server was asked: this answer is about a body no longer on screen, so nothing is saved.
        if (current.current !== JSON.stringify(body)) return;
      }
      found = loanNeedWarnings({ kind: body.kind, active: body.byDate?.isActive ?? true, priority: v.priority, covers: covers ?? null }, { repaymentCents, frequency });
    }
    // A warning confirms only the body it was drawn for: the same words after an edit are a new question.
    if (found.length) return setWarning({ body: JSON.stringify(body), words: found });
    setWarning(null);
    await send(body);
  }

  /** Save anyway: sends the body the warning was drawn for, only while the form still sends it. */
  async function confirmWarning() {
    if (sending.current || checking.current || 'error' in body || warning?.body !== JSON.stringify(body)) return;
    // A refusal of an earlier press, and its Read it again, go: this press gets its own answer.
    setError('');
    setStale(false);
    await send(body);
  }

  async function send(sent: NeedWrite) {
    sending.current = true;
    setBusy(true);
    try {
      await api.forBudget(budgetId).setNeed(c.id, sent);
      // Saved: the window closes at once and the page behind refreshes on its own.
      toast(`${c.name}: ${sent.kind === 'none' && !(sent.priority && isSavings(sent.priority)) ? 'needs nothing now' : 'saved'}`);
      sending.current = false;
      onClose();
      void invalidate(budgetId);
    } catch (e) {
      // The server's words; the form and everything typed stay, and nothing else is sent.
      setError(errorText(e));
      setStale(isStale(e));
      sending.current = false;
      setBusy(false);
    }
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

  // Only an ordinary category that may hold a need can be savings (SPEC 4.46).
  const mayBeSavings = mayHold && c.kind === 'normal';
  const kinds = mayHold ? KINDS : (['none'] as NeedChoice[]);
  // Months between dates, for the top up hint only (display): a kept stored repeat says it with its read's everyMonths.
  const monthsApart = v.repeat === 'stored' ? rb?.everyMonths ?? 1 : everyMonthsOf(v) ?? 1;
  const longRepeat = v.repeat !== 'once' && monthsApart > 1;
  const byDateTopUp = v.repeat === 'once' ? ONE_OFF_TOP_UP : longRepeat ? LONG_TOP_UP : MODE_HINT.cycle.topUp;
  const repeats: readonly [Repeat, string][] = rb && rb.repeat === 'keep' ? [['stored', storedLabel(rb)], ...REPEATS] : REPEATS;
  const legacyNote = storedChosen && rb && !rb.stored.offered
    ? (/^Every (\d+ )?weeks?$/.test(rb.stored.words ?? '') ? 'Weekly and fortnightly dates are no longer offered here. Use an amount each week or fortnight.'
      : 'This repeat is no longer offered. It keeps working until you change it.')
    : '';
  const quiet = [legacyNote, storedChosen && rb?.stored.offered ? keptWords(rb) : '', storedChosen ? 'Choose a repeat to change the date.' : ''].filter(Boolean).join(' ');
  const removeWords = removes && rb ? `Saving this removes the amount by a date (${storedRepeatWords(rb)}, ${rb.ended ? 'no more dates' : `next ${dayYearText(rb.nextDue)}`}).` : '';
  const dropWords = [drops.weekendRule ? 'Saving this drops its weekend rule.' : '', drops.daysAfter ? `Saving this drops its ${daysWords(drops.daysAfter)}.` : '']
    .filter(Boolean).join(' ');

  /**
   * The one-line sentence, formatted from an answer to the body the form sends now and nothing else: its amount, its repeat
   * (months and day, or the server's words), its offset and weekend rule, then its first date. Null with no repeat.
   */
  function sentence(p: NeedPreview): string | null {
    const r = p.repeats;
    if (!r) return null;
    const amt = formatMoney(p.amountCents);
    const first = p.nextDates[0];
    const next = first ? `, next on ${dayYearText(first)}` : '';
    // A one-off: its one date and the month saving starts, both from the answer.
    if (r.saveFrom) return `${amt} once${first ? `, on ${dayYearText(first)}` : ''}, saving from ${monthWords(r.saveFrom)}.`;
    const tail = ruleTail(r);
    if (r.everyMonths === null) return `${amt} ${storedPhrase(r.words ?? '')}${tail}${next}.`;
    const n = r.everyMonths, dom = r.dayOfMonth;
    if (n === 12) return `${amt} every year${tail}${next}.`;
    if (n === 1) return `${amt}${dom === null ? '' : ` on the ${ordinal(dom)} of`} every month${tail}${next}.`;
    return `${amt} every ${n} months${dom === null ? '' : ` on the ${ordinal(dom)}`}${tail}${next}.`;
  }
  const said = preview.state === 'ready' ? sentence(preview.preview) : null;
  const warned = warning && warning.body === JSON.stringify(body) ? warning.words : null;

  const title = saves ? `What ${c.name} saves` : `What ${c.name} needs`;

  return (
    <Dialog label={title} onClose={close}>
      <div onKeyDown={keyDown} style={{ display: 'contents' }}>
        <h2>{title}</h2>
        {!mayHold && <p className="warnbox">{read.mayHoldDetail ?? `${c.name} cannot hold a need. Choose Nothing to remove it.`}</p>}
        {read.unreadable && <p className="warnbox">This need could not be read; set it again.</p>}
        {mayBeSavings && (
          <div className="field sm">
            <span className="lbl" aria-hidden="true">For</span>
            <Seg label="For" options={SIDES} value={v.side} onChange={(side) => { setError(''); set('side', side); }} />
          </div>
        )}
        {saves && (
          <>
            <div className="two">
              {kind !== 'none' && (
                <Field id="nd-save" label="Save">
                  <input id="nd-save" inputMode="decimal" placeholder="0.00" value={v.saveAmount} onChange={(e) => set('saveAmount', e.target.value)} />
                </Field>
              )}
              <Field id="nd-often" label="How often">
                <select id="nd-often" value={v.saveKind} onChange={(e) => set('saveKind', e.target.value as SaveKind)}>
                  {SAVE_KINDS.map((k) => <option key={k} value={k}>{k === 'none' ? 'No set amount' : KIND_TEXT[k]}</option>)}
                </select>
              </Field>
            </div>
            {/* With no set amount there is nothing to be critical about: it is flexible. */}
            {kind !== 'none' && (
              <div className="field sm oneline">
                <label htmlFor="nd-save-priority">If money is short</label>
                <select id="nd-save-priority" value={v.savePriority} onChange={(e) => set('savePriority', e.target.value as SavingsPriority)}>
                  {(Object.keys(SAVINGS_OPTION) as SavingsPriority[]).map((p) => <option key={p} value={p}>{SAVINGS_OPTION[p]}</option>)}
                </select>
              </div>
            )}
            <p className="quiet">{PRIORITY_LINE[kind === 'none' ? 'savings' : v.savePriority].about}</p>
          </>
        )}
        {!saves && <Field id="nd-kind" label={L.needed}>
          <select id="nd-kind" value={kind} onChange={(e) => set('kind', e.target.value as NeedChoice)}>
            {kinds.map((k) => <option key={k} value={k}>{KIND_TEXT[k]}</option>)}
          </select>
        </Field>}
        {!saves && kind !== 'none' && kind !== 'byDate' && (
          <Field id="nd-amount" label="Amount">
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
                <input id="nd-months" inputMode="numeric" value={v.months} onChange={(e) => set('months', e.target.value)} aria-label="Months apart" />
                months
              </div>
            )}
            {v.repeat === 'once' && (
              <div className="field sm oneline">
                <label htmlFor="nd-save-from">Save from</label>
                <select id="nd-save-from" value={v.saveFrom} onChange={(e) => set('saveFrom', e.target.value)}>
                  {saveFromMonths(read, parseDateEntry(v.due, today()), v.saveFrom).map((m) => <option key={m} value={m}>{monthWords(m)}</option>)}
                </select>
              </div>
            )}
            <div className="preview sayback" aria-live="polite">
              {preview.state === 'checking' && <small>Checking the dates…</small>}
              {preview.state === 'refused' && <span className="neg">{preview.message}</span>}
              {preview.state === 'ready' && (
                <>
                  {amountReadable && said && <b>{said}</b>}
                  {preview.preview.nextDates.length > 1 && <small>Next dates: {preview.preview.nextDates.map((d) => dayYearText(d)).join(' · ')}</small>}
                </>
              )}
            </div>
          </>
        )}
        {!saves && kind !== 'none' && (
          <div className="field sm oneline">
            <label htmlFor="nd-priority">If money is short</label>
            <select id="nd-priority" value={v.priority} onChange={(e) => set('priority', e.target.value as SpendingPriority)}>
              {(Object.keys(PRIORITY_OPTION) as SpendingPriority[]).map((p) => <option key={p} value={p}>{PRIORITY_OPTION[p]}</option>)}
            </select>
          </div>
        )}
        {!saves && kind !== 'none' && (
          <fieldset className="modes">
            <legend>Money left over</legend>
            {MODES.map((m) => (
              <label key={m} className="check">
                <input type="radio" name="nd-mode" value={m} checked={v.mode === m} onChange={() => set('mode', m)} aria-describedby={`nd-mode-${m}`} />
                <span><b>{MODE_LABEL[m]}</b><small id={`nd-mode-${m}`}>{kind === 'byDate' && m === 'topUp' ? byDateTopUp : MODE_HINT[kind === 'byDate' ? 'cycle' : 'month'][m]}</small></span>
              </label>
            ))}
          </fieldset>
        )}
        {kind === 'byDate' && v.mode === 'topUp' && longRepeat && <p className="warnbox">{LONG_TOP_UP_WARNING}</p>}
        {kind === 'byDate' && (
          <>
            <label className="check"><input type="checkbox" checked={v.active} onChange={(e) => set('active', e.target.checked)} /> Active</label>
            {/* Said only when it matters: an inactive need asks for nothing. */}
            {!v.active && <p className="quiet">Asks for nothing while inactive.</p>}
          </>
        )}
        {dropWords && <p className="quiet">{dropWords}</p>}
        {removeWords && <p className="quiet">{removeWords}</p>}
        {/* What cannot be read reads as Nothing, so an unedited Save removes it: said before Save, from the read and the form. */}
        {read.unreadable && kind === 'none' && <p className="quiet">Saving Nothing removes the need that could not be read.</p>}
        {error && <p className="err" role="alert">{error}</p>}
        <div className="btnrow">
          <button className="btn blue" type="button" disabled={busy} onClick={() => void save()} onKeyDown={refuseHeld}>Save</button>
          {stale && <button className="btn" type="button" onClick={() => void readAgain()}>Read it again</button>}
          <button className="btn ghost" type="button" onClick={close}>Cancel</button>
        </div>
        {/* Below the buttons, so nothing above Save moves when it appears; its own Save anyway is the only confirm. */}
        {warned && (
          <div className="warnbox" role="alert">
            {warned.map((w) => <p key={w}>{w}</p>)}
            <div className="btnrow">
              <button className="btn" type="button" disabled={busy} onClick={() => void confirmWarning()} onKeyDown={refuseHeld}>Save anyway</button>
            </div>
          </div>
        )}
      </div>
    </Dialog>
  );
}
