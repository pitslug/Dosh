// Calendar helpers. Dates travel as yyyy-MM-dd strings and are handled as local
// calendar days. Names are written out here rather than taken from Intl so
// every browser shows the same text.
import type { IsoDate, IsoMonth, Scale, Weekday } from './api/types';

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
/** "17 Dec" */
export function shortDate(d: Date | IsoDate): string {
  const x = asDate(d);
  return `${x.getDate()} ${MONTH_SHORT[x.getMonth()]}`;
}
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

function spanText(a: Date, b: Date): string {
  return a.getMonth() === b.getMonth() ? `${a.getDate()} to ${shortDate(b)}` : `${shortDate(a)} to ${shortDate(b)}`;
}

/** The period the Now figures cover, as the mode bar names it (SPEC 2.3 periods). */
export function periodLabel(scale: Scale, today: Date, month: IsoMonth): string {
  const monday = startOfWeek(today);
  switch (scale) {
    case 'week': return `This week, ${spanText(monday, addDays(monday, 6))}`;
    case 'fortnight': return `This fortnight, ${spanText(monday, addDays(monday, 13))}`;
    case 'month': return `${monthName(month)} ${month.slice(0, 4)}`;
    case 'year': return month.slice(0, 4);
  }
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
