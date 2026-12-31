// The need window's form and the one PUT it sends (SPEC 4.9, "A category's need"). The body is a pure function of the
// read and the form's values: no handler writes one field as a side effect of another, and nothing remembers the path the
// person took, so putting a value back puts the body back.
import type { CategoryNeed, NeedByDate, NeedChoice, NeedMode, NeedWrite, SavingsPriority, SpendingPriority } from '../../api/types';
import { isSavings } from '../../budget/logic';
import { DATE_ENTRY_HELP, numericDate, parseDateEntry } from '../../dates';
import { centsToEntry, parseAmountEntry } from '../../money';

/**
 * Repeats: `stored` is the read's own stored repeat (only when the read said `keep`), kept exactly while it is chosen;
 * `once` is Does not repeat (the date, saving from a month); the rest are monthly on the date's day, every 1, 3, 6 or 12
 * months, or every n months (Custom).
 */
export type Repeat = 'stored' | 'once' | 'm1' | 'm3' | 'm6' | 'm12' | 'custom';
export const FIXED_MONTHS: Partial<Record<Repeat, number>> = { m1: 1, m3: 3, m6: 6, m12: 12 };

/** How often savings puts money away: never by a date. */
export type SaveKind = Exclude<NeedChoice, 'byDate'>;

/** Everything the person can change. Each field changes only by the person's own act on it. */
export interface NeedFormValues {
  /** What the category is for (SPEC 4.46). Each side keeps its own values, so going across and back puts the body back. */
  side: 'spend' | 'save';
  /** Savings: how much and how often; `none` is no set amount. Always set aside. */
  saveAmount: string;
  saveKind: SaveKind;
  /** Critical or flexible (owner, 1 January 2027); no set amount is always sent as flexible. */
  savePriority: SavingsPriority;
  /** Spending, from here down. */
  kind: NeedChoice;
  amount: string;
  mode: NeedMode;
  priority: SpendingPriority;
  active: boolean;
  /** The Next due box's text. Not shown, and not sent, while Repeats is the stored repeat. */
  due: string;
  repeat: Repeat;
  /** Custom's number of months: its own value, kept while Repeats is elsewhere. */
  months: string;
  /** Save from (Does not repeat only): the month saving starts, yyyy-MM. Its own value, kept while Repeats is elsewhere. */
  saveFrom: string;
}

/** The month of a date as yyyy-MM, from local getters. */
export const monthOf = (d: Date): string => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}`;

/**
 * Save from's months (yyyy-MM): from the read's `saveFromDefault` (today's month by the server's clock, the earliest a new or
 * changed month may be) to the date's month (two years on while the date cannot be read), with the stored month and the chosen
 * one always among them. Anything else, such as a month after the date's, is the server's to refuse.
 */
export function saveFromMonths(read: CategoryNeed, due: string | null, chosen: string): string[] {
  const out: string[] = [];
  const first = read.saveFromDefault, y = Number(first.slice(0, 4)), m = Number(first.slice(5, 7)) - 1;
  const last = due ? due.slice(0, 7) : monthOf(new Date(y + 2, m, 1));
  for (let d = new Date(y, m, 1); monthOf(d) <= last && out.length < 1200; d = new Date(d.getFullYear(), d.getMonth() + 1, 1)) out.push(monthOf(d));
  for (const kept of [read.byDate?.saveFrom, chosen]) if (kept && !out.includes(kept)) out.push(kept);
  return out.sort();
}

/** The Repeats choice the read opens on. */
function openingRepeat(b: NeedByDate | null): Repeat {
  if (!b) return 'm1';
  if (b.repeat === 'once') return 'once';
  if (b.repeat === 'keep') return 'stored';
  const n = b.everyMonths ?? 1;
  return n === 1 ? 'm1' : n === 3 ? 'm3' : n === 6 ? 'm6' : n === 12 ? 'm12' : 'custom';
}

/** The form as the read opens it. A new need by a date starts on today, every month. */
export function initialValues(read: CategoryNeed, today: Date): NeedFormValues {
  const b = read.byDate;
  const repeat = openingRepeat(b);
  const saves = isSavings(read.priority) && read.kind !== 'byDate';
  return {
    side: saves ? 'save' : 'spend',
    saveAmount: read.kind === 'none' || read.kind === 'byDate' ? '' : centsToEntry(read.amountCents),
    // A spending category with no amount of this kind starts savings on a month; one that already saves nothing regular says so.
    saveKind: read.kind === 'byDate' || (read.kind === 'none' && !saves) ? 'monthly' : read.kind,
    savePriority: read.priority === 'criticalSavings' ? 'criticalSavings' : 'savings',
    kind: read.mayHold === false ? 'none' : read.kind,
    amount: read.kind === 'none' ? '' : centsToEntry(read.amountCents),
    mode: read.mode,
    priority: isSavings(read.priority) ? 'important' : read.priority,
    active: b?.isActive ?? true,
    // A kept read's date box starts from the schedule's own date (`baseDue`), the date a changed repeat starts from.
    due: numericDate(b ? (b.repeat === 'keep' ? b.baseDue : b.nextDue) : today),
    repeat,
    months: repeat === 'custom' && b?.everyMonths ? String(b.everyMonths) : '2',
    // A one-off's own month; otherwise today's month by the server's clock.
    saveFrom: b?.saveFrom ?? read.saveFromDefault,
  };
}

const wholeNumber = (text: string): number | null => (/^\s*\d{1,4}\s*$/.test(text) ? Number(text) : null);

/** How many months apart the Repeats choice says, or null when Custom's number cannot be read. */
export function everyMonthsOf(v: NeedFormValues): number | null {
  return v.repeat === 'custom' ? wholeNumber(v.months) : FIXED_MONTHS[v.repeat] ?? null;
}

/**
 * Whether the date, the repeat and the save-from month are what the form started with for this read: then the stored
 * schedule is kept.
 */
export function scheduleUntouched(read: CategoryNeed, v: NeedFormValues, today: Date): boolean {
  const b = read.byDate;
  if (!b) return false;
  const start = initialValues(read, today);
  if (b.repeat === 'keep') return v.repeat === 'stored';
  if (b.repeat === 'once') return v.repeat === 'once' && v.saveFrom === start.saveFrom && parseDateEntry(v.due, today) === b.nextDue;
  return v.repeat === start.repeat && (v.repeat !== 'custom' || wholeNumber(v.months) === wholeNumber(start.months))
    && parseDateEntry(v.due, today) === b.nextDue;
}

/**
 * The PUT's body for these values, or the words for what the form cannot read. `amountCents` overrides the amount box
 * (the preview sends 0 while the box cannot be read).
 */
export function needBody(read: CategoryNeed, v: NeedFormValues, today: Date, amountCents?: number): NeedWrite | { error: string } {
  // Every body carries the read's stamp of what was stored, so one decided on a need changed since is refused (need_changed).
  const revision = read.revision;
  const unreadable = { error: 'Enter the amount, such as 80 or 400.00.' };
  if (v.side === 'save') {
    if (v.saveKind === 'none') return { kind: 'none', amountCents: 0, mode: 'setAside', priority: 'savings', byDate: null, revision };
    // The box starts from the stored amount only where it shows it: a sum typed in an empty box works from nothing.
    const saved = amountCents ?? parseAmountEntry(v.saveAmount, read.kind === 'byDate' ? 0 : read.amountCents);
    if (saved === null || saved < 0) return unreadable;
    return { kind: v.saveKind, amountCents: saved, mode: 'setAside', priority: v.savePriority, byDate: null, revision };
  }
  // No priority with Nothing: its box is hidden, and sending one would write over a priority changed elsewhere. But one that
  // was savings and is now for spending sends its new one.
  if (v.kind === 'none') return { kind: 'none', amountCents: 0, mode: 'topUp', ...(isSavings(read.priority) ? { priority: v.priority } : {}), byDate: null, revision };
  const cents = amountCents ?? parseAmountEntry(v.amount, read.amountCents);
  if (cents === null || cents < 0) return unreadable;
  if (v.kind !== 'byDate') return { kind: v.kind, amountCents: cents, mode: v.mode, priority: v.priority, byDate: null, revision };
  const b = read.byDate;
  // Unedited: the stored schedule is kept exactly, whatever its pattern.
  if (b && scheduleUntouched(read, v, today)) {
    return { kind: 'byDate', amountCents: cents, mode: v.mode, priority: v.priority, byDate: { scheduledItemId: b.scheduledItemId, repeat: 'keep', isActive: v.active }, revision };
  }
  const date = parseDateEntry(v.due, today);
  if (!date) return { error: DATE_ENTRY_HELP };
  if (v.repeat === 'once') {
    return {
      kind: 'byDate', amountCents: cents, mode: v.mode, priority: v.priority,
      byDate: { ...(b ? { scheduledItemId: b.scheduledItemId } : {}), nextDue: date, repeat: 'once', saveFrom: v.saveFrom, isActive: v.active },
      revision,
    };
  }
  const everyMonths = everyMonthsOf(v);
  if (everyMonths === null) return { error: 'Enter how many months apart, such as 2.' };
  // The stored day goes with the date the form started from (a stored 31st reads as the 28th in February, its `baseDue`
  // the same); a date the person typed brings its own day.
  const started = b ? (b.repeat === 'keep' ? b.baseDue : b.nextDue) : null;
  const day = b && date === started && b.dayOfMonth !== null ? { dayOfMonth: b.dayOfMonth } : {};
  return {
    kind: 'byDate', amountCents: cents, mode: v.mode, priority: v.priority,
    byDate: { ...(b ? { scheduledItemId: b.scheduledItemId } : {}), nextDue: date, repeat: 'months', everyMonths, ...day, isActive: v.active },
    revision,
  };
}

/** Whether saving this body removes the stored need by a date: worked out from the read. */
export const removesStored = (read: CategoryNeed, body: NeedWrite | { error: string }): boolean =>
  !!read.byDate && !('error' in body) && body.kind !== 'byDate';

/** Whether saving these values drops a stored weekend rule or days-after: worked out from the read, never the preview. */
export function dropsStored(read: CategoryNeed, body: NeedWrite | { error: string }): { weekendRule: boolean; daysAfter: number } {
  const b = read.byDate;
  // Any rebuild (every n months or does not repeat) drops them; a one-off has neither.
  const months = !('error' in body) && body.kind === 'byDate' && (body.byDate?.repeat === 'months' || body.byDate?.repeat === 'once');
  return { weekendRule: !!(months && b?.stored.weekendRule), daysAfter: months && b ? b.stored.daysAfter : 0 };
}
