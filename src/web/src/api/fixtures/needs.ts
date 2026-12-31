// The invented server's one read, one write and one preview of a category's need (SPEC 4.9, "A category's need"), in
// the server's shapes, statuses, codes and words (CategoryNeedService). The echo rule holds: a PUT of an unedited GET
// changes nothing stored. Simplified: dates are worked out only for the patterns the fixtures store (monthly on a day,
// every n weeks). A body that will not bind (a word, date or whole number its field does not take) is the server's general
// refusal (refuseUnreadable); anything else that will not bind is not checked.
import { ApiError } from '../api';
import type { CategoryNeed, CategoryKind, IsoDate, LoanFrequency, NeedByDate, NeedMode, NeedPreview, NeedPreviewRepeat, NeedRequest, Priority, Schedule, ScheduledItem } from '../types';
import { isSavings } from '../../budget/logic';
import { addDays, parseIso, toIso } from '../../dates';

const INVALID = 'need_invalid';
const STALE = 'need_by_date_stale';
const CHANGED = 'need_changed';
const MAX_CENTS = 1_000_000_000_000;
const MAX_MONTHS = 120;
const PRIORITIES = ['critical', 'criticalSavings', 'important', 'flexible', 'savings'] as const;
const KINDS = ['none', 'weekly', 'fortnightly', 'monthly', 'byDate'] as const;

/** As the server's SavingsRule (SPEC 4.46), its code and words: why a category may not be savings with the need it would hold, or null. */
export const SAVINGS_NEED = 'savings_need';
export function savingsRefusal(priority: Priority, kind: CategoryKind, byDate: boolean, mode: NeedMode | null, amountCents: number): string | null {
  if (!isSavings(priority)) return null;
  if (kind !== 'normal') return 'Only an ordinary category can be savings.';
  if (byDate) return 'Savings takes an amount each week, fortnight or month, not an amount by a date.';
  if (mode === 'topUp') return 'Savings is always set aside, never topped up.';
  return priority === 'criticalSavings' && (mode === null || amountCents === 0) ? 'Critical savings needs an amount each week, fortnight or month.' : null;
}

/** What the fixtures' need endpoints read and change in their budget. */
export interface NeedStore {
  budgetId: string;
  today: IsoDate;
  newId: () => string;
  /** The category, or undefined. `hasItems` for a category holding line items. */
  category: (id: string) => { name: string; kind: CategoryKind; hasItems: boolean } | undefined;
  isBuffer: (id: string) => boolean;
  priorityOf: (id: string) => Priority;
  setPriority: (id: string, p: Priority) => void;
  /** The category's weekly, fortnightly or monthly need, or null. */
  amountNeed: (id: string) => { kind: 'weekly' | 'fortnightly' | 'monthly'; amountCents: number; mode: NeedMode } | null;
  setAmountNeed: (id: string, need: { kind: 'weekly' | 'fortnightly' | 'monthly'; amountCents: number; mode: NeedMode } | null) => void;
  bill: (id: string) => ScheduledItem | undefined;
  /** Replaces (or with null removes) the category's need by a date. */
  setBill: (id: string, bill: ScheduledItem | null) => void;
  /** The loan this category repays, if it is a loan's payment category. */
  loanOf: (id: string) => { repaymentCents: number; frequency: LoanFrequency } | null;
}

const invalid = (detail: string) => new ApiError(400, detail, null, INVALID);
/** The server's general refusal of a body that will not bind (RequestLog.UnreadableDetail), with no code. */
const UNREADABLE = 'The request could not be read: something is missing, has the wrong type, or is not one of the choices its field takes.';

/**
 * As the server binds the body, before the handler runs (so before a 404 or any need_invalid): a word its field does not
 * take, a date that is not a real yyyy-MM-dd, or a number that is not whole is the general refusal. Null leaves a field out.
 * A choice word is matched with case ignored and read as its own spelling, as EnumWordsConverter does. Unlike the server,
 * a whole number beyond the field's .NET integer type is not refused here; the client never sends one.
 * Returns the body with its choice words in their own spelling.
 */
function refuseUnreadable(input: NeedRequest): NeedRequest {
  if (input === null) return input;
  const left = (v: unknown) => v === undefined || v === null;
  const spelt = (v: unknown, words: readonly string[]) => typeof v === 'string' ? words.find((w) => w.toLowerCase() === v.toLowerCase()) : undefined;
  const word = (v: unknown, words: readonly string[]) => left(v) || spelt(v, words) !== undefined;
  const whole = (v: unknown) => left(v) || Number.isInteger(v);
  const date = (v: unknown) => left(v) || (typeof v === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(v) && toIso(parseIso(v)) === v);
  const b = input as unknown as Record<string, unknown>;
  const d = (b.byDate ?? null) as Record<string, unknown> | null;
  const binds = word(b.kind, KINDS) && word(b.mode, ['topUp', 'setAside']) && word(b.priority, PRIORITIES) && whole(b.amountCents)
    && (!d || (word(d.repeat, ['months', 'keep', 'once']) && date(d.nextDue) && whole(d.everyMonths) && whole(d.dayOfMonth)
      && (left(d.saveFrom) || typeof d.saveFrom === 'string')));
  if (!binds) throw new ApiError(400, UNREADABLE);
  const as = (v: unknown, words: readonly string[]) => (left(v) ? v : spelt(v, words));
  const out: Record<string, unknown> = { ...b, kind: as(b.kind, KINDS), mode: as(b.mode, ['topUp', 'setAside']), priority: as(b.priority, PRIORITIES) };
  if (d) out.byDate = { ...d, repeat: as(d.repeat, ['months', 'keep', 'once']) };
  return out as unknown as NeedRequest;
}
const stale = (detail: string, code = STALE) => new ApiError(409, detail + ' Read the need again before saving.', null, code);
const monthLength = (y: number, m0: number) => new Date(y, m0 + 1, 0).getDate();
const ordinal = (n: number) => `${n}${n % 100 >= 11 && n % 100 <= 13 ? 'th' : ['th', 'st', 'nd', 'rd'][n % 10] ?? 'th'}`;

/**
 * A stored need by a date in the fixtures. A one-off (`pattern: once`) also holds the month saving starts (yyyy-MM), as the
 * server's `ScheduledItem.SaveFrom`; it is fixture-only state, not part of the scheduled-items read.
 */
export type FixtureBill = ScheduledItem & { saveFrom?: string | null };
const saveFromOf = (b: ScheduledItem): string | null => (b.schedule.pattern === 'once' ? (b as FixtureBill).saveFrom ?? null : null);
/** As ScheduledRules.SaveFromAfterDate. */
const SAVE_FROM_AFTER_DATE = 'The month to save from must be no later than the month of the date.';
/** As ScheduledRules.SaveFromBeforeThisMonth. */
const SAVE_FROM_BEFORE_THIS_MONTH = 'The month to save from must be this month or later.';

/** The window's own pattern: monthly on a day, every 1 to 120 months, no weekend rule, no offset. */
function isMonths(b: ScheduledItem): boolean {
  const s = b.schedule, n = s.everyN ?? 1;
  return s.pattern === 'monthlyOnDay' && s.dayOfMonth !== null && n >= 1 && n <= MAX_MONTHS && (s.weekendRule ?? 'none') === 'none' && (s.offsetDays ?? 0) === 0;
}

/** The schedule's own day of each occurrence before any weekend rule or offset, from `from` on. Monthly on a day and every n weeks only. */
function baseDates(s: Schedule, from: IsoDate, count: number): Date[] {
  const f = parseIso(from), every = s.everyN ?? 1, out: Date[] = [];
  // A one-off: its one date, if it is not before `from`.
  if (s.pattern === 'once') return s.anchor && s.anchor >= from ? [parseIso(s.anchor)] : [];
  if (s.pattern === 'everyNWeeks' && s.anchor) {
    const anchor = parseIso(s.anchor), step = 7 * every;
    const days = Math.round((f.getTime() - anchor.getTime()) / 86400000);
    for (let k = Math.ceil(days / step) - 1; out.length < count + 2; k++) out.push(addDays(anchor, k * step));
    return out;
  }
  if (s.pattern === 'monthlyOnDay' && s.dayOfMonth) {
    const anchor = s.anchor ? parseIso(s.anchor) : f;
    for (let i = -1; out.length < count + 2 && i < 12 * every * (count + 2); i++) {
      const m = new Date(f.getFullYear(), f.getMonth() + i, 1);
      const apart = (m.getFullYear() - anchor.getFullYear()) * 12 + m.getMonth() - anchor.getMonth();
      if (((apart % every) + every) % every !== 0) continue;
      out.push(new Date(m.getFullYear(), m.getMonth(), Math.min(s.dayOfMonth, monthLength(m.getFullYear(), m.getMonth()))));
    }
    return out;
  }
  // Fixture simplification: no recurrence engine for the other patterns.
  return [f];
}

/**
 * Occurrences on or after the later of `from` and the start date, with the offset and weekend rule applied: each with
 * the schedule's own date it was moved from (`base`).
 */
function occurrencesFrom(b: ScheduledItem, from: IsoDate, count: number): { date: IsoDate; base: IsoDate }[] {
  const start = from > b.startDate ? from : b.startDate;
  const s = b.schedule;
  return baseDates(s, start, count).map((d) => {
    let x = addDays(d, s.offsetDays ?? 0);
    const day = x.getDay();
    if (s.weekendRule === 'nextWeekday' && (day === 0 || day === 6)) x = addDays(x, day === 6 ? 2 : 1);
    if (s.weekendRule === 'previousWeekday' && (day === 0 || day === 6)) x = addDays(x, day === 6 ? -1 : -2);
    return { date: toIso(x), base: toIso(d) };
  }).filter((o) => o.date >= start).slice(0, count);
}
export const datesFrom = (b: ScheduledItem, from: IsoDate, count: number): IsoDate[] => occurrencesFrom(b, from, count).map((o) => o.date);

/** As CategoryNeedService.Words: a stored repeat the window no longer offers. */
function words(b: ScheduledItem): string {
  const s = b.schedule, n = s.everyN ?? 1;
  const months = (what: string) => (n === 1 ? `${what} of the month` : `${what} of every ${n} months`);
  switch (s.pattern) {
    case 'everyNWeeks': return n === 1 ? 'Every week' : `Every ${n} weeks`;
    case 'monthlyOnDay': return n === 1 ? `Every month on the ${ordinal(s.dayOfMonth ?? 1)}` : `Every ${n} months on the ${ordinal(s.dayOfMonth ?? 1)}`;
    case 'monthlyLastDay': return months('Last day');
    case 'monthlyNthWeekday': {
      const cap = (w: string) => w.charAt(0).toUpperCase() + w.slice(1);
      return months(`${cap(s.nth ?? 'first')} ${cap(s.weekday ?? 'monday')}`);
    }
    case 'twiceMonthly': return `The ${ordinal(s.dayOfMonth ?? 1)} and ${ordinal(s.secondDayOfMonth ?? 15)} of each month`;
    case 'once': return 'Does not repeat';
  }
}

function byDateView(b: ScheduledItem, today: IsoDate): NeedByDate {
  const next = occurrencesFrom(b, today, 1)[0];
  const nextDue = next?.date ?? b.startDate;
  // A schedule with no date left reads its start date, and says so. `baseDue` is the schedule's own date before a rule or offset moved it.
  const read = { nextDue, baseDue: next?.base ?? b.startDate, ended: next === undefined, saveFrom: null };
  // A one-off reads its date, passed or not, and its save-from month.
  if (b.schedule.pattern === 'once') {
    return { scheduledItemId: b.id, repeat: 'once', everyMonths: null, dayOfMonth: null, isActive: b.isActive,
      stored: { offered: true, words: null, weekendRule: null, daysAfter: 0 }, ...read, nextDue: b.startDate, baseDue: b.startDate, saveFrom: saveFromOf(b) };
  }
  if (isMonths(b)) {
    return { scheduledItemId: b.id, repeat: 'months', everyMonths: b.schedule.everyN ?? 1, dayOfMonth: b.schedule.dayOfMonth, isActive: b.isActive,
      stored: { offered: true, words: null, weekendRule: null, daysAfter: 0 }, ...read };
  }
  const s = b.schedule, n = s.everyN ?? 1;
  const offered = s.pattern === 'monthlyOnDay' && s.dayOfMonth !== null && n >= 1 && n <= MAX_MONTHS;
  const rule = s.weekendRule === 'previousWeekday' || s.weekendRule === 'nextWeekday' ? s.weekendRule : null;
  return { scheduledItemId: b.id, repeat: 'keep', everyMonths: offered ? n : null, dayOfMonth: offered ? s.dayOfMonth : null, isActive: b.isActive,
    stored: { offered, words: offered ? null : words(b), weekendRule: rule, daysAfter: s.offsetDays ?? 0 }, ...read };
}

/** As CategoryNeedService.RepeatOf: how a need by a date repeats, in the read's terms (the same months, day, words, rule and offset). */
function repeatOf(b: ScheduledItem): NeedPreviewRepeat {
  if (b.schedule.pattern === 'once') return { everyMonths: null, dayOfMonth: null, words: null, weekendRule: null, daysAfter: 0, saveFrom: saveFromOf(b) };
  const s = b.schedule, n = s.everyN ?? 1;
  const offered = s.pattern === 'monthlyOnDay' && s.dayOfMonth !== null && n >= 1 && n <= MAX_MONTHS;
  const rule = s.weekendRule === 'previousWeekday' || s.weekendRule === 'nextWeekday' ? s.weekendRule : null;
  return { everyMonths: offered ? n : null, dayOfMonth: offered ? s.dayOfMonth : null, words: offered ? null : words(b), weekendRule: rule, daysAfter: s.offsetDays ?? 0,
    saveFrom: null };
}

/** Whether the date is one of the stored schedule's own dates on or after its start date. */
export function isOccurrence(b: ScheduledItem, date: IsoDate): boolean {
  return date >= b.startDate && datesFrom(b, date, 1)[0] === date;
}

/** What a write would do, worked out without changing anything. */
interface Plan {
  kind: (typeof KINDS)[number];
  amountCents: number;
  mode: NeedMode;
  priority: Priority | undefined;
  bill: ScheduledItem | null;
  rebuilt: boolean;
  dropsWeekendRule: boolean;
  dropsDaysAfter: boolean;
}

/** Why the category may hold no need (any kind but none), with its code and words: null when it may. */
function cannotHold(store: NeedStore, id: string, c: { name: string; kind: CategoryKind; hasItems: boolean }, byDate: boolean): ApiError | null {
  const what = byDate ? 'need by a date' : 'Needed amount';
  if (store.isBuffer(id)) return new ApiError(409, `${c.name} is the monthly buffer, so it takes no ${what}.`, null, 'buffer_takes_no_need');
  if (c.kind === 'cardPayment') {
    return new ApiError(409, `${c.name} fills itself from card spending, so it takes no ${what}.`, null, 'need_on_card_payment');
  }
  if (c.hasItems) {
    return new ApiError(409, byDate ? `${c.name} holds line items. Choose one of its line items instead.` : `${c.name} holds line items. Set Needed amounts on its line items instead.`,
      null, 'need_on_parent');
  }
  return null;
}

/**
 * As NeedCover.Covers: whether a need asks for at least the loan's repayments over a year (weekly 52, fortnightly 26,
 * monthly 12; a need by a date by its pattern: every n weeks 52/n, twice a month 24/n, a monthly pattern 12/n; an inactive
 * one or none nothing), cross-multiplied in whole numbers.
 */
function coversLoan(kind: string, amountCents: number, bill: ScheduledItem | null, loan: { repaymentCents: number; frequency: LoanFrequency }): boolean {
  const n = Math.max(1, bill?.schedule.everyN ?? 1);
  const [perYear, every] = kind === 'weekly' ? [52, 1] : kind === 'fortnightly' ? [26, 1] : kind === 'monthly' ? [12, 1]
    // A one-off repeats no time a year, so it covers nothing (NeedCover's Once arm).
    : kind === 'byDate' && bill?.isActive && bill.schedule.pattern === 'once' ? [0, 1]
    : kind === 'byDate' && bill?.isActive ? (bill.schedule.pattern === 'everyNWeeks' ? [52, n] : bill.schedule.pattern === 'twiceMonthly' ? [24, n] : [12, n])
    : [0, 1];
  const loanPerYear = loan.frequency === 'weekly' ? 52 : loan.frequency === 'fortnightly' ? 26 : 12;
  return amountCents * perYear >= loan.repaymentCents * loanPerYear * every;
}

export function needEndpoints(store: NeedStore) {
  const found = (id: string) => {
    const c = store.category(id);
    if (!c) throw new ApiError(404, `There is no category with id ${id}.`);
    return c;
  };

  /** As NeedStamp.Of: a stamp of what the read shows as stored and the category's priority, from content only, never an id. */
  const stamp = (id: string): string => {
    const amount = store.amountNeed(id);
    const b = amount ? undefined : store.bill(id);
    const need = amount ? `need|${amount.kind}|${amount.amountCents}|${amount.mode}`
      : b ? `bill|${b.amountCents}|${b.mode ?? 'topUp'}|${b.isActive}|${b.startDate}|${JSON.stringify(b.schedule)}${saveFromOf(b) ? `|saveFrom|${saveFromOf(b)}` : ''}` : 'none';
    return `${need}|priority|${store.priorityOf(id)}`;
  };

  const view = (id: string): CategoryNeed => {
    const c = found(id);
    const loanTerms = store.loanOf(id);
    const amount = store.amountNeed(id);
    const bill = amount ? undefined : store.bill(id);
    // The words in the need-by-a-date wording when the read shows one, as the server.
    const refused = cannotHold(store, id, c, !!bill);
    const hold = refused
      ? { mayHold: false, mayHoldCode: refused.code as CategoryNeed['mayHoldCode'], mayHoldDetail: refused.message }
      : { mayHold: true, mayHoldCode: null, mayHoldDetail: null };
    const s = bill?.schedule;
    const amountFollows = !!(bill && loanTerms && bill.amountCents === loanTerms.repaymentCents);
    const scheduleFollows = !!(bill && s && loanTerms && (s.offsetDays ?? 0) === 0 && (s.weekendRule ?? 'none') === 'none'
      && (loanTerms.frequency === 'monthly' ? s.pattern === 'monthlyOnDay' && (s.everyN ?? 1) === 1
        : s.pattern === 'everyNWeeks' && (s.everyN ?? 1) === (loanTerms.frequency === 'weekly' ? 1 : 2)));
    const loan = {
      isRepayment: !!loanTerms, followsLoan: amountFollows && scheduleFollows, repaymentCents: loanTerms?.repaymentCents ?? null,
      frequency: loanTerms?.frequency ?? null, amountFollows, scheduleFollows,
    };
    const priority = store.priorityOf(id);
    // The fixtures store only words they know, so nothing reads as unreadable here.
    // Today's month by the server's clock: a new one-off's save-from month, and the earliest a new or changed one may be.
    const read = { revision: stamp(id), unreadable: false, saveFromDefault: store.today.slice(0, 7) };
    if (amount) return { kind: amount.kind, amountCents: amount.amountCents, mode: amount.mode, priority, byDate: null, loan, ...hold, ...read };
    if (!bill) return { kind: 'none', amountCents: 0, mode: 'topUp', priority, byDate: null, loan, ...hold, ...read };
    return { kind: 'byDate', amountCents: bill.amountCents, mode: bill.mode ?? 'topUp', priority, byDate: byDateView(bill, store.today), loan, ...hold, ...read };
  };

  /** As CategoryNeedService.ApplyAsync: the body read and bounded (400s), then the category's rules (409s), then the need by a date. */
  const plan = (id: string, sent: NeedRequest): Plan => {
    const input = refuseUnreadable(sent);
    const c = found(id);
    const none = (priority?: Priority): Plan => ({ kind: 'none', amountCents: 0, mode: 'topUp', priority, bill: null, rebuilt: false, dropsWeekendRule: false, dropsDaysAfter: false });
    if (input === null) return none();
    // As the server, after the body is read: a stamp that is not the stored need's was read before another change.
    const current = () => {
      if (input.revision !== undefined && input.revision !== null && input.revision !== stamp(id)) throw stale(`${c.name}'s need was changed after this window read it.`, CHANGED);
    };
    if (input.kind === undefined || input.kind === null) throw invalid('Choose what this category needs: nothing, an amount each week, fortnight or month, or an amount by a date.');
    if (!KINDS.includes(input.kind)) throw invalid('Choose what this category needs: nothing, an amount each week, fortnight or month, or an amount by a date.');
    // Judged on what the write leaves: the priority sent, or the stored one, with the need as wanted.
    const after = input.priority ?? store.priorityOf(id);
    const mode = input.mode ?? (input.kind !== 'byDate' && isSavings(after) ? 'setAside' : 'topUp');
    const refuseSavings = () => {
      const why = savingsRefusal(after, c.kind, input.kind === 'byDate', input.kind === 'none' ? null : mode, input.amountCents ?? 0);
      if (why) throw invalid(why);
    };
    if (input.kind === 'none') { current(); refuseSavings(); return none(input.priority); }
    const amount = input.amountCents;
    if (amount === undefined || amount === null) throw invalid('Enter an amount.');
    if (amount < 0) throw invalid('The amount cannot be negative.');
    if (amount > MAX_CENTS) throw invalid('The amount is larger than the app can hold.');
    const byDate = input.kind === 'byDate';
    let wanted: { repeat: 'months' | 'keep' | 'once'; nextDue: IsoDate; everyMonths: number; day: number | null; isActive: boolean; sent: string | null; saveFrom?: string } | null = null;
    if (byDate) {
      const b = input.byDate;
      if (!b) throw invalid('Choose the date it is next due and how often it repeats.');
      if (!b.repeat) throw invalid('Choose how often it repeats.');
      const isActive = b.isActive ?? true, sent = b.scheduledItemId ?? null;
      if (b.repeat === 'keep') wanted = { repeat: 'keep', nextDue: '', everyMonths: 0, day: null, isActive, sent };
      else {
        if (!b.nextDue) throw invalid('Choose the date it is next due.');
        if (!/^\d{4}-\d{2}-\d{2}$/.test(b.nextDue) || b.nextDue < '1900-01-01' || b.nextDue > '2999-12-31') throw invalid('The date must be between 1 January 1900 and 31 December 2999.');
      }
      if (b.repeat === 'once') {
        // A one-off reads the month saving starts, and no months or day.
        const saveFrom = b.saveFrom ?? '';
        if (!/^\d{4}-\d{2}$/.test(saveFrom)) throw invalid('Choose the month to save from.');
        if (saveFrom < '1900-01' || saveFrom > '2999-12') throw invalid('The month to save from must be between January 1900 and December 2999.');
        if (saveFrom > (b.nextDue ?? '').slice(0, 7)) throw invalid(SAVE_FROM_AFTER_DATE);
        wanted = { repeat: 'once', nextDue: b.nextDue ?? '', everyMonths: 0, day: null, isActive, sent, saveFrom };
      } else if (b.repeat !== 'keep') {
        if (b.everyMonths === undefined || b.everyMonths === null) throw invalid('Choose how many months apart it repeats.');
        if (!Number.isInteger(b.everyMonths) || b.everyMonths < 1 || b.everyMonths > MAX_MONTHS) throw invalid('Months apart must be from 1 to 120.');
        // Left out, the day means as stored (the echo) or, for a rebuild, the date's own day.
        const day = b.dayOfMonth ?? null;
        if (day !== null && (!Number.isInteger(day) || day < 1 || day > 31)) throw invalid('The day of the month must be from 1 to 31.');
        wanted = { repeat: 'months', nextDue: b.nextDue ?? '', everyMonths: b.everyMonths, day, isActive, sent };
      }
    }
    current();
    const refused = cannotHold(store, id, c, byDate);
    if (refused) throw refused;
    refuseSavings();
    const base = { kind: input.kind, amountCents: amount, mode, priority: input.priority };
    if (!wanted) return { ...base, bill: null, rebuilt: false, dropsWeekendRule: false, dropsDaysAfter: false };

    const stored = store.bill(id);
    if (wanted.sent && wanted.sent !== stored?.id) throw stale(`There is no need by a date with id ${wanted.sent} on ${c.name}.`);
    if (wanted.repeat === 'keep' && !stored) throw stale(`${c.name} has no need by a date to keep.`);
    if (wanted.repeat === 'keep' && !wanted.sent) throw stale(`Keeping ${c.name}'s need by a date needs the id it was read with.`);
    const bill: ScheduledItem = stored ? structuredClone(stored) : {
      id: store.newId(), budgetId: store.budgetId, kind: 'bill', name: c.name, amountCents: 0, categoryId: id, startDate: wanted.nextDue,
      schedule: { pattern: 'monthlyOnDay', anchor: null, everyN: 1, dayOfMonth: 1, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' },
      isActive: true, mode: 'topUp', nextDue: null,
    };
    bill.amountCents = amount;
    bill.mode = mode;
    bill.isActive = wanted.isActive;
    // The echo rule: the stored months and day, and the date the read sent or an earlier one of its dates. A later date rebuilds.
    const echo = !!stored && isMonths(stored) && (stored.schedule.everyN ?? 1) === wanted.everyMonths && (wanted.day === null || stored.schedule.dayOfMonth === wanted.day)
      && isOccurrence(stored, wanted.nextDue) && wanted.nextDue <= byDateView(stored, store.today).nextDue;
    let rebuilt = false, dropsWeekendRule = false, dropsDaysAfter = false;
    if (wanted.repeat === 'months' && !echo) {
      // Only a rebuild takes the day from the date when it was left out; a day sent is the date's own, or a later day its month cuts short.
      const due = parseIso(wanted.nextDue), dueDay = due.getDate();
      const day = wanted.day ?? dueDay;
      if (day !== dueDay && !(dueDay === monthLength(due.getFullYear(), due.getMonth()) && day > dueDay)) {
        throw invalid(`The day must be the day of the date chosen (${dueDay}), or leave it out.`);
      }
      wanted.day = day;
      dropsWeekendRule = !!stored && (bill.schedule.weekendRule ?? 'none') !== 'none';
      dropsDaysAfter = !!stored && (bill.schedule.offsetDays ?? 0) !== 0;
      bill.schedule = {
        pattern: 'monthlyOnDay', anchor: wanted.nextDue.slice(0, 8) + '01', everyN: wanted.everyMonths, dayOfMonth: wanted.day,
        secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none',
      };
      bill.startDate = wanted.nextDue;
      rebuilt = true;
    }
    if (wanted.repeat === 'once') {
      // As CategoryNeedService.SetOnce: the same date as a stored one-off is the echo (only the save-from month is set, a date
      // that has passed included); any other date must be today or later and rebuilds a one-off on it.
      const fb = bill as FixtureBill;
      // A new or changed save-from month is this month or later; a stored one-off keeps the month it has.
      const early = (wanted.saveFrom ?? '') < store.today.slice(0, 7);
      if (stored && stored.schedule.pattern === 'once' && stored.schedule.anchor === wanted.nextDue) {
        if (early && (stored as FixtureBill).saveFrom !== wanted.saveFrom) throw invalid(SAVE_FROM_BEFORE_THIS_MONTH);
        fb.saveFrom = wanted.saveFrom;
      } else {
        if (wanted.nextDue < store.today) throw invalid('The date must be today or later: a need that does not repeat cannot be set up for a day that has passed.');
        if (early) throw invalid(SAVE_FROM_BEFORE_THIS_MONTH);
        dropsWeekendRule = !!stored && (bill.schedule.weekendRule ?? 'none') !== 'none';
        dropsDaysAfter = !!stored && (bill.schedule.offsetDays ?? 0) !== 0;
        bill.schedule = { pattern: 'once', anchor: wanted.nextDue, everyN: null, dayOfMonth: null, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' };
        bill.startDate = wanted.nextDue;
        fb.saveFrom = wanted.saveFrom;
        rebuilt = true;
      }
      // As ScheduledRules.OneOffRefusalAsync, after the schedule is set: never on a loan's payment category.
      if (c.kind === 'loanPayment') throw invalid("A loan's repayment repeats, so it cannot be set up as a need that does not repeat.");
    }
    bill.nextDue = bill.isActive ? datesFrom(bill, store.today, 1)[0] ?? null : null;
    return { ...base, bill, rebuilt, dropsWeekendRule, dropsDaysAfter };
  };

  return {
    getNeed: (id: string): CategoryNeed => view(id),
    setNeed: (id: string, body: NeedRequest): CategoryNeed => {
      const p = plan(id, body);
      if (p.kind === 'none') { store.setAmountNeed(id, null); store.setBill(id, null); }
      else if (p.kind === 'byDate') { store.setAmountNeed(id, null); store.setBill(id, p.bill); }
      else { store.setBill(id, null); store.setAmountNeed(id, { kind: p.kind, amountCents: p.amountCents, mode: p.mode }); }
      if (p.priority) store.setPriority(id, p.priority);
      return view(id);
    },
    previewNeed: (id: string, body: NeedRequest): NeedPreview => {
      const p = plan(id, body);
      const loan = store.loanOf(id);
      const covers = loan ? coversLoan(p.kind, p.amountCents, p.kind === 'byDate' ? p.bill : null, loan) : null;
      if (!p.bill) return { nextDates: [], schedule: null, rebuilds: false, dropsWeekendRule: false, dropsDaysAfter: false, coversLoan: covers, amountCents: p.amountCents, repeats: null };
      return {
        nextDates: datesFrom(p.bill, store.today, 4),
        schedule: isMonths(p.bill) ? { everyMonths: p.bill.schedule.everyN ?? 1, dayOfMonth: p.bill.schedule.dayOfMonth ?? 1 } : null,
        rebuilds: p.rebuilt, dropsWeekendRule: p.dropsWeekendRule, dropsDaysAfter: p.dropsDaysAfter, coversLoan: covers,
        amountCents: p.bill.amountCents, repeats: repeatOf(p.bill),
      };
    },
  };
}
