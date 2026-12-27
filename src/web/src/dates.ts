// Calendar helpers. Dates travel as yyyy-MM-dd strings and are handled as local
// calendar days. Names are written out here rather than taken from Intl so
// every browser shows the same text.
import type { IsoDate, IsoMonth, Weekday } from './api/types';

const WEEKDAY_SHORT = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'] as const;
const MONTH_SHORT = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'] as const;
const MONTH_LONG = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'] as const;
const WEEKDAY_INDEX: Record<Weekday, number> = { sunday: 0, monday: 1, tuesday: 2, wednesday: 3, thursday: 4, friday: 5, saturday: 6 };
const WEEKDAY_PLURAL: Record<Weekday, string> = {
  monday: 'Mondays', tuesday: 'Tuesdays', wednesday: 'Wednesdays', thursday: 'Thursdays', friday: 'Fridays', saturday: 'Saturdays', sunday: 'Sundays',
};

export function parseIso(iso: IsoDate): Date {
  const [y = 1970, m = 1, d = 1] = iso.split('-').map(Number);
  return new Date(y, m - 1, d);
}
export function toIso(d: Date): IsoDate {
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}
export function toIsoMonth(d: Date): IsoMonth {
  return toIso(d).slice(0, 7);
}
export const addDays = (d: Date, n: number): Date => new Date(d.getFullYear(), d.getMonth(), d.getDate() + n);

const asDate = (d: Date | IsoDate): Date => (typeof d === 'string' ? parseIso(d) : d);

/** "Thu, 17 Dec", as the mock-ups show it (en-AU). */
export function dayText(d: Date | IsoDate): string {
  const x = asDate(d);
  return `${WEEKDAY_SHORT[x.getDay()]}, ${x.getDate()} ${MONTH_SHORT[x.getMonth()]}`;
}
/** "Mon 3 May 2027": a date with its weekday and year, as the need window lists its next dates. */
export function dayYearText(d: Date | IsoDate): string {
  const x = asDate(d);
  return `${WEEKDAY_SHORT[x.getDay()]} ${x.getDate()} ${MONTH_SHORT[x.getMonth()]} ${x.getFullYear()}`;
}
/** "17 Dec" */
export function shortDate(d: Date | IsoDate): string {
  const x = asDate(d);
  return `${x.getDate()} ${MONTH_SHORT[x.getMonth()]}`;
}
/** "Dec 2026" */
export function monthShortYear(d: Date | IsoDate): string {
  const x = asDate(d);
  return `${MONTH_SHORT[x.getMonth()]} ${x.getFullYear()}`;
}
/** "17 Dec 2026" */
export const shortDateYear = (d: Date | IsoDate): string => `${shortDate(d)} ${asDate(d).getFullYear()}`;
/** "30/11/2026": the register's dates, the shape its date box shows (en-AU), so a row keeps it on entering edit. */
export function numericDate(d: Date | IsoDate): string {
  const x = asDate(d);
  return `${String(x.getDate()).padStart(2, '0')}/${String(x.getMonth() + 1).padStart(2, '0')}/${x.getFullYear()}`;
}
/** "19 January" */
export function dayMonth(d: Date | IsoDate): string {
  const x = asDate(d);
  return `${x.getDate()} ${MONTH_LONG[x.getMonth()]}`;
}
/** "15 February 2027" */
export function longDate(d: Date | IsoDate): string {
  const x = asDate(d);
  return `${x.getDate()} ${MONTH_LONG[x.getMonth()]} ${x.getFullYear()}`;
}
/** "December" from "2026-12" */
export function monthName(month: IsoMonth): string {
  return MONTH_LONG[Number(month.slice(5, 7)) - 1] ?? month;
}
export const weekdayPlural = (w: Weekday): string => WEEKDAY_PLURAL[w];

/** "December 2026" from "2026-12" */
export const monthTitle = (month: IsoMonth): string => `${monthName(month)} ${month.slice(0, 4)}`;

/** "Dec 2026" from "2026-12": the fixed short names (SPEC 4.30), never the browser's own. */
export const monthShortTitle = (month: IsoMonth): string => `${MONTH_SHORT[Number(month.slice(5, 7)) - 1] ?? month} ${month.slice(0, 4)}`;
/** "Dec" from "2026-12". */
export const shortMonth = (month: IsoMonth): string => MONTH_SHORT[Number(month.slice(5, 7)) - 1] ?? month;
/** Jan to Dec, the fixed short names. */
export const MONTH_SHORT_NAMES: readonly string[] = MONTH_SHORT;
/** The yyyy-MM month of a year and a month index (0 for January). */
export const isoMonthOf = (year: number, monthIndex: number): IsoMonth => `${String(year).padStart(4, '0')}-${String(monthIndex + 1).padStart(2, '0')}`;

/** The months the server accepts (SPEC 4.9 follow-up): 1900-01 to 2999-12. */
export const FIRST_MONTH = '1900-01';
export const LAST_MONTH = '2999-12';

/** A yyyy-MM month moved by n months, kept within the months the server accepts. */
export function addMonths(month: IsoMonth, n: number): IsoMonth {
  const [y = 1970, m = 1] = month.split('-').map(Number);
  const index = y * 12 + (m - 1) + n;
  const out = `${String(Math.floor(index / 12)).padStart(4, '0')}-${String((index % 12) + 1).padStart(2, '0')}`;
  return out < FIRST_MONTH ? FIRST_MONTH : out > LAST_MONTH ? LAST_MONTH : out;
}

/** A yyyy-MM month from a URL, or null if it is not one the server accepts. */
export function parseMonthParam(value: string | null): IsoMonth | null {
  if (!value || !/^\d{4}-(0[1-9]|1[0-2])$/.test(value)) return null;
  return value >= FIRST_MONTH && value <= LAST_MONTH ? value : null;
}

export const WEEKDAYS: readonly Weekday[] = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday', 'sunday'];
export const WEEKDAY_NAME: Record<Weekday, string> = {
  monday: 'Monday', tuesday: 'Tuesday', wednesday: 'Wednesday', thursday: 'Thursday', friday: 'Friday', saturday: 'Saturday', sunday: 'Sunday',
};

/** Monday of the week containing d. */
export function startOfWeek(d: Date): Date {
  return addDays(d, -((d.getDay() + 6) % 7));
}

/** How many times `weekday` falls in [from, toExclusive). */
export function countWeekday(from: Date, toExclusive: Date, weekday: Weekday): number {
  const target = WEEKDAY_INDEX[weekday];
  let n = 0;
  for (let d = from; d < toExclusive; d = addDays(d, 1)) if (d.getDay() === target) n++;
  return n;
}

// ---------- register filter ----------

export type DateRange = 'month' | 'lastmonth' | '3months' | 'year' | 'lastyear' | 'all' | 'custom';

export interface RangeQuery { from?: IsoDate; to?: IsoDate }

const firstOf = (y: number, m: number) => new Date(y, m, 1);
const lastOf = (y: number, m: number) => new Date(y, m + 1, 0);

/** The inclusive dates a register filter asks the API for. "all" asks for no limit. */
export function rangeDates(range: DateRange, today: Date, custom: { from: IsoMonth; to: IsoMonth }): RangeQuery {
  const y = today.getFullYear(), m = today.getMonth();
  const span = (a: Date, b: Date): RangeQuery => ({ from: toIso(a), to: toIso(b) });
  switch (range) {
    case 'month': return span(firstOf(y, m), lastOf(y, m));
    case 'lastmonth': return span(firstOf(y, m - 1), lastOf(y, m - 1));
    case '3months': return span(firstOf(y, m - 2), lastOf(y, m));
    case 'year': return span(firstOf(y, 0), lastOf(y, 11));
    case 'lastyear': return span(firstOf(y - 1, 0), lastOf(y - 1, 11));
    case 'custom': {
      const [a, b] = custom.from <= custom.to ? [custom.from, custom.to] : [custom.to, custom.from];
      const [fy = y, fm = 1] = a.split('-').map(Number);
      const [ty = y, tm = 1] = b.split('-').map(Number);
      return span(firstOf(fy, fm - 1), lastOf(ty, tm - 1));
    }
    case 'all': return {};
  }
}

// ---------- the register's Date box ----------

/** The dates the server accepts (`DateBounds`): 1900-01-01 to 2999-12-31. */
export const FIRST_DATE: IsoDate = '1900-01-01';
export const LAST_DATE: IsoDate = '2999-12-31';
/** What the register says when the Date box holds something it cannot read. */
export const DATE_ENTRY_HELP = 'Enter the date as dd/mm/yyyy.';

/** The day if it is a real one (no 31 November, 29 February only in a leap year) within the server's bounds, else null. */
function realDay(y: number, m: number, d: number): IsoDate | null {
  const x = new Date(y, m - 1, d);
  x.setFullYear(y);
  if (x.getFullYear() !== y || x.getMonth() !== m - 1 || x.getDate() !== d) return null;
  const iso = `${String(y).padStart(4, '0')}-${String(m).padStart(2, '0')}-${String(d).padStart(2, '0')}`;
  return iso >= FIRST_DATE && iso <= LAST_DATE ? iso : null;
}

/**
 * A date typed in the register's Date box (owner, 1 December 2026; mockups/register.html): dd/mm/yyyy (d/m/yyyy too),
 * or dd/mm for a day in today's year, with /, - or . between the parts (the same one throughout); also yyyy-mm-dd, as
 * the server writes it. A two-digit year is refused, not guessed. Null for anything else, a day the month does not have,
 * or a date outside the server's bounds. Only for the Date box: no budget figure is worked out here.
 */
export function parseDateEntry(text: string, today: Date): IsoDate | null {
  const t = text.trim();
  const iso = /^(\d{4})-(\d{2})-(\d{2})$/.exec(t);
  if (iso) return realDay(Number(iso[1]), Number(iso[2]), Number(iso[3]));
  const dmy = /^(\d{1,2})([/.-])(\d{1,2})(?:\2(\d{4}))?$/.exec(t);
  if (!dmy) return null;
  return realDay(dmy[4] ? Number(dmy[4]) : today.getFullYear(), Number(dmy[3]), Number(dmy[1]));
}

/**
 * Whether the Date box holds a whole date, its year included, that it can read: only then do + and - step it. Anything
 * shorter ("28", "28-", "28-11") is still being typed, so + and - go in as characters.
 */
export function isCompleteDateEntry(text: string, today: Date): boolean {
  return parseDateEntry(text, today) !== null && /\d{4}/.test(text);
}

/** A day n days on (or back), kept within the server's bounds: the Date box's + and -, and its calendar's arrows. */
export function stepDay(iso: IsoDate, n: number): IsoDate {
  const out = toIso(addDays(parseIso(iso), n));
  return out < FIRST_DATE ? FIRST_DATE : out > LAST_DATE ? LAST_DATE : out;
}

/** A month on (or back), keeping the day where the month has it: 31 January and a month on is 28 February. */
export function shiftMonthKeepingDay(d: Date, n: number): Date {
  const last = new Date(d.getFullYear(), d.getMonth() + n + 1, 0).getDate();
  return new Date(d.getFullYear(), d.getMonth() + n, Math.min(d.getDate(), last));
}

/** The calendar's weeks for the month holding `month`, each Monday to Sunday, with the days of the months either side. */
export function calendarWeeks(month: Date): Date[][] {
  const first = new Date(month.getFullYear(), month.getMonth(), 1);
  const lead = (first.getDay() + 6) % 7;
  const days = new Date(month.getFullYear(), month.getMonth() + 1, 0).getDate();
  const start = addDays(first, -lead);
  return Array.from({ length: Math.ceil((lead + days) / 7) }, (_, w) => Array.from({ length: 7 }, (_, k) => addDays(start, w * 7 + k)));
}

/** "December 2026": the calendar's heading. */
export const monthYear = (d: Date): string => `${MONTH_LONG[d.getMonth()]} ${d.getFullYear()}`;
