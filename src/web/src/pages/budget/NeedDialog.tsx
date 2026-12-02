import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { api, ApiError, errorText } from '../../api';
import type { BudgetCategory, CategoryNeed, NeedByDate, NeedByDateWrite, NeedChoice, NeedMode, NeedPreview, NeedWrite, Priority } from '../../api/types';
import { loanNeedWarnings } from '../../budget/logic';
import { today } from '../../clock';
import { DATE_ENTRY_HELP, dayYearText, numericDate, parseDateEntry, parseIso, toIso } from '../../dates';
import { L, PRIORITY_OPTION } from '../../labels';
import { centsToEntry, formatMoney, parseAmountEntry } from '../../money';
import { keys, useInvalidatePlan } from '../../queries';
import { Dialog } from '../../ui/Dialog';
import { useToast } from '../../ui/Toast';
import { DateBox } from '../account/DateBox';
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

/**
 * Repeats: what a need by a date may be given here. `stored` is a stored repeat the window no longer offers (`offered:
 * false`), shown by the server's words and kept exactly while it is chosen.
 */
type Repeat = 'stored' | 'm1' | 'm3' | 'm6' | 'm12' | 'custom';
const REPEATS: readonly [Repeat, string][] = [['m1', 'Every month'], ['m3', 'Every 3 months'], ['m6', 'Every 6 months'], ['m12', 'Every year'], ['custom', 'Custom…']];
const FIXED_MONTHS: Partial<Record<Repeat, number>> = { m1: 1, m3: 3, m6: 6, m12: 12 };

/** The words for why a category may hold no need (`mayHoldCode`): the server's refusal words for the same code. */
const MAY_NOT_HOLD: Record<NonNullable<CategoryNeed['mayHoldCode']>, (name: string) => string> = {
  buffer_takes_no_need: (n) => `${n} is nominated as the monthly buffer, so it takes no Needed amount.`,
  need_on_card_payment: (n) => `${n} is a card's payment category; it fills itself as you spend on the card, so it takes no Needed amount.`,
  need_on_parent: (n) => `${n} holds line items. Set Needed amounts on its line items instead.`,
};
const STALE = 'need_by_date_stale';

const ordinal = (n: number) => `${n}${n % 100 >= 11 && n % 100 <= 13 ? 'th' : ['th', 'st', 'nd', 'rd'][n % 10] ?? 'th'}`;
const wholeNumber = (text: string): number | null => (/^\s*\d{1,4}\s*$/.test(text) ? Number(text) : null);

/** What one opening of the window edits: read once when it opens and held, whatever a refresh brings. */
type Opening = { status: 'loading' } | { status: 'failed'; message: string } | { status: 'ready'; need: CategoryNeed; reading: number };

/**
 * "What X needs" (SPEC 4.9, "A category's need"; mockups/need-window.html). One read when it opens, `GET
 * /categories/{id}/need`, never a cached list; the form is built once from that answer and held, so nothing a refresh
 * brings replaces it. Save is one `PUT` of what the form says, and an unedited form sends back exactly what was read (the
 * echo rule). The only time the form is rebuilt is Read it again, after the server says the need by a date it was read
 * with is gone.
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

/** The Repeats choice a stored need by a date opens on. */
function openingRepeat(b: NeedByDate): Repeat {
  if (b.repeat === 'keep' && !b.stored.offered) return 'stored';
  const n = b.everyMonths ?? 1;
  return n === 1 ? 'm1' : n === 3 ? 'm3' : n === 6 ? 'm6' : n === 12 ? 'm12' : 'custom';
}

/** The writable part of the read: an unedited Save sends exactly this. */
function echoOf(n: CategoryNeed): NeedWrite {
  const b = n.byDate;
  return {
    kind: n.kind, amountCents: n.amountCents, mode: n.mode, priority: n.priority,
    byDate: b && { scheduledItemId: b.scheduledItemId, nextDue: b.nextDue, repeat: b.repeat, everyMonths: b.everyMonths, dayOfMonth: b.dayOfMonth, isActive: b.isActive },
  };
}

/** The stored rule and offset a kept schedule keeps, in words. */
function keptWords(b: NeedByDate): string {
  const days = Math.abs(b.stored.daysAfter);
  return [b.stored.weekendRule ? 'Keeps its weekend rule.' : '',
    days ? `Keeps its ${days} ${days === 1 ? 'day' : 'days'} ${b.stored.daysAfter > 0 ? 'after' : 'before'}.` : ''].filter(Boolean).join(' ');
}

/** ", moved to the Monday after a weekend, 2 days after": what a kept schedule adds to the sentence. */
function keptTail(b: NeedByDate): string {
  const days = Math.abs(b.stored.daysAfter);
  const parts = [days ? `${days} ${days === 1 ? 'day' : 'days'} ${b.stored.daysAfter > 0 ? 'after' : 'before'}` : '',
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
  const refusedWords = mayHold ? '' : read.mayHoldCode ? MAY_NOT_HOLD[read.mayHoldCode](c.name) : `${c.name} cannot hold a need. Choose Nothing to remove it.`;
  const [kind, setKind] = useState<NeedChoice>(mayHold ? read.kind : 'none');
  const [amount, setAmount] = useState(read.kind === 'none' ? '' : centsToEntry(read.amountCents));
  const [mode, setMode] = useState<NeedMode>(read.mode);
  const [priority, setPriority] = useState<Priority>(read.priority);
  const [active, setActive] = useState(rb?.isActive ?? true);
  const [due, setDue] = useState(numericDate(rb ? rb.nextDue : today()));
  const [repeat, setRepeat] = useState<Repeat>(rb ? openingRepeat(rb) : 'm1');
  const [months, setMonths] = useState(String(rb?.everyMonths ?? 2));
  const [day, setDay] = useState(String(rb?.dayOfMonth ?? (rb ? parseIso(rb.nextDue) : today()).getDate()));
  const [error, setError] = useState('');
  const [stale, setStale] = useState(false);
  const [warnings, setWarnings] = useState<string[]>([]);
  const [warned, setWarned] = useState('');
  const [busy, setBusy] = useState(false);
  const sending = useRef(false);
  const dueBox = useRef<HTMLInputElement>(null);
  const toast = useToast();
  const invalidate = useInvalidatePlan();
  // A loan's repayment and frequency, for the warnings: the account list, read only for a loan's payment category.
  const { data: accounts } = useQuery({ queryKey: keys.accounts(budgetId), queryFn: () => api.forBudget(budgetId).listAccounts(), enabled: read.loan.isRepayment });
  const loan = read.loan.isRepayment ? accounts?.find((a) => a.paymentCategoryId === c.id)?.loan ?? null : null;

  const cents = kind === 'none' ? 0 : parseAmountEntry(amount, read.amountCents);
  const everyMonths = repeat === 'custom' ? wholeNumber(months) : FIXED_MONTHS[repeat] ?? null;

  /** The need by a date the form says, or the words for what it cannot read. */
  function byDateBody(): NeedByDateWrite | { error: string } {
    if (rb && repeat === 'stored') {
      return { scheduledItemId: rb.scheduledItemId, nextDue: rb.nextDue, repeat: 'keep', everyMonths: rb.everyMonths, dayOfMonth: rb.dayOfMonth, isActive: active };
    }
    const date = parseDateEntry(due, today());
    if (!date) return { error: DATE_ENTRY_HELP };
    if (everyMonths === null) return { error: 'Enter how many months apart, such as 2.' };
    const dom = repeat === 'custom' ? wholeNumber(day) : null;
    if (repeat === 'custom' && dom === null) return { error: 'Enter the day of the month, such as 15.' };
    // Nothing about the date, months or day changed: the read's own values go back, so the stored schedule stays.
    if (rb && rb.everyMonths !== null && date === rb.nextDue && everyMonths === rb.everyMonths && (repeat !== 'custom' || dom === rb.dayOfMonth)) {
      return { scheduledItemId: rb.scheduledItemId, nextDue: rb.nextDue, repeat: rb.repeat, everyMonths: rb.everyMonths, dayOfMonth: rb.dayOfMonth, isActive: active };
    }
    return {
      ...(rb ? { scheduledItemId: rb.scheduledItemId } : {}), nextDue: date, repeat: 'months', everyMonths,
      ...(repeat === 'custom' && dom !== null ? { dayOfMonth: dom } : {}), isActive: active,
    };
  }

  /** The PUT's body, with the amount as typed (`amountCents` stands in when it cannot be read). */
  function body(amountCents: number): NeedWrite | { error: string } {
    if (kind === 'none') return { kind, amountCents: 0, mode: 'topUp', priority, byDate: null };
    if (kind !== 'byDate') return { kind, amountCents, mode, priority, byDate: null };
    const b = byDateBody();
    return 'error' in b ? b : { kind, amountCents, mode, priority, byDate: b };
  }

  const previewBody = kind === 'byDate' ? body(cents ?? 0) : null;
  const preview = useNeedPreview(budgetId, c.id, previewBody);
  const sentRepeat = previewBody && !('error' in previewBody) ? previewBody.byDate?.repeat : undefined;

  async function save() {
    if (sending.current) return;
    setError('');
    setStale(false);
    if (cents === null || cents < 0) return setError('Enter the amount, such as 80 or 400.00.');
    const b = body(cents);
    if ('error' in b) return setError(b.error);
    // A loan's repayment can be lowered or removed, but only after a warning (brief 5.6). An unedited form warns of nothing.
    const changed = JSON.stringify(b) !== JSON.stringify(echoOf(read));
    const found = loan && changed ? loanNeedWarnings({
      kind: b.kind, amountCents: b.amountCents ?? 0, active: b.byDate?.isActive ?? true, priority, scheduleChanged: scheduleChanged(b, loan.frequency, loan.repaymentCents),
    }, loan.repaymentCents) : [];
    setWarnings(found);
    const shown = found.join(' | ');
    if (found.length && shown !== warned) return setWarned(shown);
    sending.current = true;
    setBusy(true);
    try {
      await api.forBudget(budgetId).setNeed(c.id, b);
      toast(`${c.name}: ${b.kind === 'none' ? 'needs nothing now' : 'saved'}`);
      await invalidate(budgetId);
      onClose();
    } catch (e) {
      // The server's words; the form and everything typed stay, and nothing else is sent.
      setError(errorText(e));
      setStale(e instanceof ApiError && e.code === STALE);
      sending.current = false;
      setBusy(false);
    }
  }

  /** Whether the schedule sent is not the loan's own: a rebuilt one unless monthly every month, a kept one if the read said so. */
  function scheduleChanged(b: NeedWrite, frequency: string, repaymentCents: number): boolean {
    if (b.kind !== 'byDate' || !b.byDate) return false;
    const kept = rb && b.byDate.nextDue === rb.nextDue && b.byDate.repeat === rb.repeat && b.byDate.everyMonths === rb.everyMonths;
    if (kept) return read.kind === 'byDate' && !read.loan.followsLoan && read.amountCents === repaymentCents;
    return !(frequency === 'monthly' && b.byDate.everyMonths === 1);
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

  /** A date typed or picked. A stored repeat the window cannot build goes with a new date. */
  function typedDue(text: string) {
    setDue(text);
    const date = parseDateEntry(text, today());
    if (repeat === 'stored' && rb && date && date !== rb.nextDue) setRepeat('m1');
    if (date) setDay(String(parseIso(date).getDate()));
  }

  /** Custom's day moves the date to that day of its month (the last day where the month is shorter). */
  function typedDay(text: string) {
    setDay(text);
    const n = wholeNumber(text), date = parseDateEntry(due, today());
    if (n === null || n < 1 || n > 31 || !date) return;
    const d = parseIso(date), last = new Date(d.getFullYear(), d.getMonth() + 1, 0).getDate();
    setDue(numericDate(toIso(new Date(d.getFullYear(), d.getMonth(), Math.min(n, last)))));
  }

  function chooseRepeat(next: Repeat) {
    if (next === 'custom' && repeat !== 'custom') {
      setMonths(String(everyMonths ?? rb?.everyMonths ?? 2));
      const date = parseDateEntry(due, today());
      if (date) setDay(String(parseIso(date).getDate()));
    }
    setRepeat(next);
  }

  const kinds = mayHold ? KINDS : (['none'] as NeedChoice[]);
  const repeats: readonly [Repeat, string][] = rb && !rb.stored.offered ? [['stored', rb.stored.words ?? 'As stored'], ...REPEATS] : REPEATS;
  const legacyNote = rb && !rb.stored.offered && repeat === 'stored'
    ? (/^Every (\d+ )?weeks?$/.test(rb.stored.words ?? '') ? 'Weekly and fortnightly dates are no longer offered here. Use an amount each week or fortnight.'
      : 'This repeat is no longer offered. It keeps working until you change it.')
    : '';
  const quiet = [legacyNote, rb && sentRepeat === 'keep' ? keptWords(rb) : ''].filter(Boolean).join(' ');
  const drops = preview.state === 'ready' && sentRepeat === 'months'
    ? [preview.preview.dropsWeekendRule ? 'Saving this drops its weekend rule.' : '',
      preview.preview.dropsDaysAfter ? `Saving this drops its ${Math.abs(rb?.stored.daysAfter ?? 0)} days ${(rb?.stored.daysAfter ?? 0) < 0 ? 'before' : 'after'}.` : ''].filter(Boolean).join(' ')
    : '';

  /** The one-line sentence: the form's amount and Repeats, the preview's first date and day of the month. */
  function sentence(p: NeedPreview): string {
    const amt = formatMoney(cents ?? 0);
    const first = p.nextDates[0];
    const next = first ? `, next on ${dayYearText(first)}` : '';
    if (repeat === 'stored' && rb) return `${amt} ${storedPhrase(rb.stored.words ?? '')}${keptTail(rb)}${next}.`;
    const tail = rb && sentRepeat === 'keep' ? keptTail(rb) : '';
    const dom = p.schedule?.dayOfMonth ?? (sentRepeat === 'keep' ? rb?.dayOfMonth ?? null : null);
    const n = p.schedule?.everyMonths ?? everyMonths ?? 1;
    const on = dom === null ? '' : ` on the ${ordinal(dom)}`;
    if (n === 12) return `${amt} every year${tail}${next}.`;
    if (n === 1) return `${amt}${dom === null ? '' : ` on the ${ordinal(dom)} of`} every month${tail}${next}.`;
    return `${amt} every ${n} months${on}${tail}${next}.`;
  }

  return (
    <Dialog label={`What ${c.name} needs`} onClose={onClose}>
      <div onKeyDown={keyDown} style={{ display: 'contents' }}>
        <h2>What {c.name} needs</h2>
        {!mayHold && <p className="warnbox">{refusedWords}</p>}
        <Field id="nd-kind" label={L.needed}>
          <select id="nd-kind" value={kind} onChange={(e) => setKind(e.target.value as NeedChoice)}>
            {kinds.map((k) => <option key={k} value={k}>{KIND_TEXT[k]}</option>)}
          </select>
        </Field>
        {kind !== 'none' && kind !== 'byDate' && (
          <Field id="nd-amount" label={AMOUNT_LABEL[kind]}>
            <input id="nd-amount" inputMode="decimal" placeholder="0.00" value={amount} onChange={(e) => setAmount(e.target.value)} />
          </Field>
        )}
        {kind === 'byDate' && (
          <>
            <div className="two">
              <Field id="nd-amount" label="Amount">
                <input id="nd-amount" inputMode="decimal" placeholder="0.00" value={amount} onChange={(e) => setAmount(e.target.value)} />
              </Field>
              <Field id="nd-due" label="Next due">
                <div className="datebox">
                  <DateBox id="nd-due" ref={dueBox} value={due} today={today()} placeholder="dd/mm/yyyy" onType={typedDue}
                    onPicked={() => undefined} onUnreadable={() => setError(DATE_ENTRY_HELP)} />
                  <button type="button" className="calbtn" tabIndex={-1} aria-label="Choose the next due date" aria-haspopup="dialog"
                    onMouseDown={(e) => e.preventDefault()} onClick={() => { dueBox.current?.blur(); dueBox.current?.focus(); }}>
                    <svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true"><rect x="2" y="3" width="12" height="11" rx="2" fill="none" stroke="currentColor" strokeWidth="1.5" /><path d="M2 6.5h12M5.5 1.5v3M10.5 1.5v3" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" /></svg>
                  </button>
                </div>
              </Field>
            </div>
            {rb?.ended && sentRepeat === rb.repeat && <p className="quiet">This one has no more dates.</p>}
            <Field id="nd-repeat" label="Repeats">
              <select id="nd-repeat" value={repeat} onChange={(e) => chooseRepeat(e.target.value as Repeat)}>
                {repeats.map(([v, text]) => <option key={v} value={v}>{text}</option>)}
              </select>
            </Field>
            {quiet && <p className="quiet">{quiet}</p>}
            {repeat === 'custom' && (
              <div className="custom" role="group" aria-label="Custom repeat">
                Every
                <input id="nd-months" inputMode="numeric" value={months} onChange={(e) => setMonths(e.target.value)} aria-label="Every how many months" />
                months on day
                <input id="nd-day" inputMode="numeric" value={day} onChange={(e) => typedDay(e.target.value)} aria-label="Day of the month" />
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
            <select id="nd-priority" value={priority} onChange={(e) => setPriority(e.target.value as Priority)}>
              {(Object.keys(PRIORITY_OPTION) as Priority[]).map((p) => <option key={p} value={p}>{PRIORITY_OPTION[p]}</option>)}
            </select>
          </div>
        )}
        {kind !== 'none' && (
          <fieldset className="modes">
            <legend>{kind === 'byDate' ? 'Money left over' : 'Money left over from last month'}</legend>
            {MODES.map((m) => (
              <label key={m} className="check">
                <input type="radio" name="nd-mode" value={m} checked={mode === m} onChange={() => setMode(m)} aria-describedby={`nd-mode-${m}`} />
                <span><b>{MODE_LABEL[m]}</b><small id={`nd-mode-${m}`}>{MODE_HINT[kind === 'byDate' ? 'cycle' : 'month'][m]}</small></span>
              </label>
            ))}
          </fieldset>
        )}
        {kind === 'byDate' && (
          <label className="check"><input type="checkbox" checked={active} onChange={(e) => setActive(e.target.checked)} /> Active (an inactive need asks for nothing)</label>
        )}
        {kind === 'byDate' && drops && <p className="quiet">{drops}</p>}
        {error && <p className="err" role="alert">{error}</p>}
        {warnings.length > 0 && (
          <div className="warnbox" role="alert">
            {warnings.map((w) => <p key={w}>{w}</p>)}
          </div>
        )}
        <div className="btnrow">
          <button className="btn blue" type="button" disabled={busy} onClick={() => void save()}>{warnings.length > 0 ? 'Save anyway' : 'Save'}</button>
          {stale && <button className="btn" type="button" onClick={() => void readAgain()}>Read it again</button>}
          <button className="btn ghost" type="button" onClick={onClose}>Cancel</button>
        </div>
      </div>
    </Dialog>
  );
}
