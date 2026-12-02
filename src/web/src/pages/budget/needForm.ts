// The need window's form and the one PUT it sends (SPEC 4.9, "A category's need"). The body is a pure function of the
// read and the form's values: no handler writes one field as a side effect of another, and nothing remembers the path the
// person took, so putting a value back puts the body back.
import type { CategoryNeed, IsoDate, NeedByDate, NeedChoice, NeedMode, NeedWrite, Priority } from '../../api/types';
import { DATE_ENTRY_HELP, numericDate, parseDateEntry } from '../../dates';
import { centsToEntry, parseAmountEntry } from '../../money';

/**
 * Repeats: `stored` is the read's own stored repeat (only when the read said `keep`), kept exactly while it is chosen;
 * the rest are monthly on the date's day, every 1, 3, 6 or 12 months, or every n months (Custom).
 */
export type Repeat = 'stored' | 'm1' | 'm3' | 'm6' | 'm12' | 'custom';
export const FIXED_MONTHS: Partial<Record<Repeat, number>> = { m1: 1, m3: 3, m6: 6, m12: 12 };

/** Everything the person can change. Each field changes only by the person's own act on it. */
export interface NeedFormValues {
  kind: NeedChoice;
  amount: string;
  mode: NeedMode;
  priority: Priority;
  active: boolean;
  /** The Next due box's text. Not shown, and not sent, while Repeats is the stored repeat. */
  due: string;
  repeat: Repeat;
  /** Custom's number of months: its own value, kept while Repeats is elsewhere. */
  months: string;
}

/** The date a changed repeat starts from: the schedule's own date for the next one, before any weekend rule or offset. */
export const baseDueOf = (b: NeedByDate): IsoDate => b.baseDue ?? b.nextDue;

/** The Repeats choice the read opens on. */
function openingRepeat(b: NeedByDate | null): Repeat {
  if (!b) return 'm1';
  if (b.repeat === 'keep') return 'stored';
  const n = b.everyMonths ?? 1;
  return n === 1 ? 'm1' : n === 3 ? 'm3' : n === 6 ? 'm6' : n === 12 ? 'm12' : 'custom';
}

/** The form as the read opens it. A new need by a date starts on today, every month. */
export function initialValues(read: CategoryNeed, today: Date): NeedFormValues {
  const b = read.byDate;
  const repeat = openingRepeat(b);
  return {
    kind: read.mayHold === false ? 'none' : read.kind,
    amount: read.kind === 'none' ? '' : centsToEntry(read.amountCents),
    mode: read.mode,
    priority: read.priority,
    active: b?.isActive ?? true,
    due: numericDate(b ? (b.repeat === 'keep' ? baseDueOf(b) : b.nextDue) : today),
    repeat,
    months: repeat === 'custom' && b?.everyMonths ? String(b.everyMonths) : '2',
  };
}

const wholeNumber = (text: string): number | null => (/^\s*\d{1,4}\s*$/.test(text) ? Number(text) : null);

/** Every how many months the Repeats choice says, or null when Custom's number cannot be read. */
export function everyMonthsOf(v: NeedFormValues): number | null {
  return v.repeat === 'custom' ? wholeNumber(v.months) : FIXED_MONTHS[v.repeat] ?? null;
}

/** Whether the date and the repeat are what the form started with for this read: then the stored schedule is kept. */
export function scheduleUntouched(read: CategoryNeed, v: NeedFormValues, today: Date): boolean {
  const b = read.byDate;
  if (!b) return false;
  const start = initialValues(read, today);
  if (b.repeat === 'keep') return v.repeat === 'stored';
  return v.repeat === start.repeat && (v.repeat !== 'custom' || wholeNumber(v.months) === wholeNumber(start.months))
    && parseDateEntry(v.due, today) === b.nextDue;
}

/**
 * The PUT's body for these values, or the words for what the form cannot read. `amountCents` overrides the amount box
 * (the preview sends 0 while the box cannot be read).
 */
export function needBody(read: CategoryNeed, v: NeedFormValues, today: Date, amountCents?: number): NeedWrite | { error: string } {
  if (v.kind === 'none') return { kind: 'none', amountCents: 0, mode: 'topUp', priority: read.priority, byDate: null };
  const cents = amountCents ?? parseAmountEntry(v.amount, read.amountCents);
  if (cents === null || cents < 0) return { error: 'Enter the amount, such as 80 or 400.00.' };
  if (v.kind !== 'byDate') return { kind: v.kind, amountCents: cents, mode: v.mode, priority: v.priority, byDate: null };
  const b = read.byDate;
  // Unedited: the stored schedule is kept exactly, whatever its pattern.
  if (b && scheduleUntouched(read, v, today)) {
    return { kind: 'byDate', amountCents: cents, mode: v.mode, priority: v.priority, byDate: { scheduledItemId: b.scheduledItemId, repeat: 'keep', isActive: v.active } };
  }
  const date = parseDateEntry(v.due, today);
  if (!date) return { error: DATE_ENTRY_HELP };
  const everyMonths = everyMonthsOf(v);
  if (everyMonths === null) return { error: 'Enter how many months apart, such as 2.' };
  // The stored day goes with the date the form started from (a stored 31st reads as the 28th in February); a date the
  // person typed brings its own day. A kept read from a server that sends no base date starts from its next date, which a
  // weekend rule or offset may have moved off the stored day, so no day goes with it.
  const started = b ? (b.repeat === 'keep' ? b.baseDue ?? null : b.nextDue) : null;
  const day = b && date === started && b.dayOfMonth !== null ? { dayOfMonth: b.dayOfMonth } : {};
  return {
    kind: 'byDate', amountCents: cents, mode: v.mode, priority: v.priority,
    byDate: { ...(b ? { scheduledItemId: b.scheduledItemId } : {}), nextDue: date, repeat: 'months', everyMonths, ...day, isActive: v.active },
  };
}

/** Whether saving these values drops a stored weekend rule or days-after: worked out from the read, never the preview. */
export function dropsStored(read: CategoryNeed, body: NeedWrite | { error: string }): { weekendRule: boolean; daysAfter: number } {
  const b = read.byDate;
  const months = !('error' in body) && body.kind === 'byDate' && body.byDate?.repeat === 'months';
  return { weekendRule: !!(months && b?.stored.weekendRule), daysAfter: months && b ? b.stored.daysAfter : 0 };
}
