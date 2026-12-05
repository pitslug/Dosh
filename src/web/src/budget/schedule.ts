// The bill and pay schedule form, in plain words, and its mapping to the
// schedule JSON of SPEC 4.9. This only builds and words the request: which
// dates a schedule produces is the server's job (POST /scheduled-items/preview
// and `nextDue`), never worked out here.
import type { IsoDate, Schedule, WeekendRule, Weekday, WeekOfMonth } from '../api/types';
import { WEEKDAY_NAME } from '../dates';

export type PatternChoice = 'weeks' | 'monthDay' | 'lastDay' | 'nthWeekday' | 'twice';

export const PATTERN_CHOICES: readonly (readonly [PatternChoice, string])[] = [
  ['weeks', 'Every 2 weeks from a date (or every week, every 4 weeks)'],
  ['monthDay', 'Monthly on a day'],
  ['lastDay', 'Last day of the month'],
  ['nthWeekday', 'A weekday of the month, such as the last Friday'],
  ['twice', 'Twice a month'],
];

export const NTH_CHOICES: readonly (readonly [WeekOfMonth, string])[] = [
  ['first', 'first'], ['second', 'second'], ['third', 'third'], ['fourth', 'fourth'], ['last', 'last'],
];

export const WEEKEND_CHOICES: readonly (readonly [WeekendRule, string])[] = [
  ['none', 'Leave it on the weekend'], ['previousWeekday', 'Move it to the Friday before'], ['nextWeekday', 'Move it to the Monday after'],
];

/** The form's fields, as typed. Numbers stay text until the form is read. */
export interface ScheduleForm {
  startDate: IsoDate;
  choice: PatternChoice;
  everyWeeks: string;
  everyMonths: string;
  day: string;
  secondDay: string;
  nth: WeekOfMonth;
  weekday: Weekday;
  offsetDays: string;
  weekendRule: WeekendRule;
}

export function blankScheduleForm(startDate: IsoDate): ScheduleForm {
  return {
    startDate, choice: 'monthDay', everyWeeks: '2', everyMonths: '1', day: String(Number(startDate.slice(8, 10)) || 1), secondDay: '15',
    nth: 'last', weekday: 'friday', offsetDays: '0', weekendRule: 'none',
  };
}

/** The form for a stored schedule. */
export function formFromSchedule(s: Schedule, startDate: IsoDate): ScheduleForm {
  const base = blankScheduleForm(startDate);
  const choice: PatternChoice = s.pattern === 'everyNWeeks' ? 'weeks' : s.pattern === 'monthlyOnDay' ? 'monthDay'
    : s.pattern === 'monthlyLastDay' ? 'lastDay' : s.pattern === 'monthlyNthWeekday' ? 'nthWeekday' : 'twice';
  return {
    ...base, choice,
    everyWeeks: s.pattern === 'everyNWeeks' ? String(s.everyN ?? 1) : base.everyWeeks,
    everyMonths: s.pattern !== 'everyNWeeks' && s.pattern !== 'twiceMonthly' ? String(s.everyN ?? 1) : base.everyMonths,
    day: s.dayOfMonth !== null ? String(s.dayOfMonth) : base.day,
    secondDay: s.secondDayOfMonth !== null ? String(s.secondDayOfMonth) : base.secondDay,
    nth: s.nth ?? base.nth, weekday: s.weekday ?? base.weekday,
    offsetDays: String(s.offsetDays ?? 0), weekendRule: s.weekendRule ?? 'none',
  };
}

const whole = (text: string): number | null => (/^-?\d+$/.test(text.trim()) ? Number(text.trim()) : null);

/**
 * The schedule JSON for the form, or the reason it cannot be read. Only shape
 * is checked here; the server is the judge of a valid schedule.
 */
export function scheduleFromForm(f: ScheduleForm): { schedule: Schedule } | { error: string } {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(f.startDate)) return { error: 'Enter the first date that counts.' };
  const offset = whole(f.offsetDays || '0');
  if (offset === null) return { error: 'Days after must be a whole number.' };
  const blank: Schedule = {
    pattern: 'monthlyOnDay', anchor: null, everyN: null, dayOfMonth: null, secondDayOfMonth: null, nth: null, weekday: null,
    offsetDays: offset, weekendRule: f.weekendRule,
  };
  const months = whole(f.everyMonths || '1');
  if (f.choice !== 'weeks' && f.choice !== 'twice' && (months === null || months < 1)) return { error: 'Every how many months must be 1 or more.' };
  const monthsN = months ?? 1;
  switch (f.choice) {
    case 'weeks': {
      const n = whole(f.everyWeeks);
      if (n === null || n < 1) return { error: 'Every how many weeks must be 1 or more.' };
      return { schedule: { ...blank, pattern: 'everyNWeeks', anchor: f.startDate, everyN: n } };
    }
    case 'monthDay': {
      const d = whole(f.day);
      if (d === null || d < 1 || d > 31) return { error: 'The day must be from 1 to 31.' };
      return { schedule: { ...blank, pattern: 'monthlyOnDay', anchor: f.startDate, everyN: monthsN, dayOfMonth: d } };
    }
    case 'lastDay':
      return { schedule: { ...blank, pattern: 'monthlyLastDay', anchor: f.startDate, everyN: monthsN } };
    case 'nthWeekday':
      return { schedule: { ...blank, pattern: 'monthlyNthWeekday', anchor: f.startDate, everyN: monthsN, nth: f.nth, weekday: f.weekday } };
    case 'twice': {
      const a = whole(f.day), b = whole(f.secondDay);
      if (a === null || b === null || a < 1 || a > 31 || b < 1 || b > 31) return { error: 'Both days must be from 1 to 31.' };
      if (a === b) return { error: 'Choose two different days.' };
      return { schedule: { ...blank, pattern: 'twiceMonthly', dayOfMonth: a, secondDayOfMonth: b } };
    }
  }
}

function ordinal(n: number): string {
  const tens = n % 100;
  const suffix = tens >= 11 && tens <= 13 ? 'th' : n % 10 === 1 ? 'st' : n % 10 === 2 ? 'nd' : n % 10 === 3 ? 'rd' : 'th';
  return `${n}${suffix}`;
}

const everyMonthsText = (n: number): string => (n === 1 ? 'every month' : n === 12 ? 'every year' : `every ${n} months`);

/** A schedule in plain words: "Every 2 weeks", "The last Friday of every month, then 5 days after". */
export function describeSchedule(s: Schedule): string {
  const n = s.everyN ?? 1;
  let text: string;
  switch (s.pattern) {
    case 'everyNWeeks': text = n === 1 ? 'Every week' : n === 2 ? 'Every 2 weeks' : `Every ${n} weeks`; break;
    case 'monthlyOnDay': text = `On the ${ordinal(s.dayOfMonth ?? 1)}, ${everyMonthsText(n)}`; break;
    case 'monthlyLastDay': text = `On the last day, ${everyMonthsText(n)}`; break;
    case 'monthlyNthWeekday': text = `The ${s.nth ?? 'first'} ${WEEKDAY_NAME[s.weekday ?? 'monday']}, ${everyMonthsText(n)}`; break;
    case 'twiceMonthly': text = `On the ${ordinal(s.dayOfMonth ?? 1)} and ${ordinal(s.secondDayOfMonth ?? 15)} of every month`; break;
    case 'once': text = 'Does not repeat'; break;
  }
  const off = s.offsetDays ?? 0;
  if (off) text += `, then ${Math.abs(off)} ${Math.abs(off) === 1 ? 'day' : 'days'} ${off > 0 ? 'after' : 'before'}`;
  if (s.weekendRule === 'previousWeekday') text += ', moved to the Friday before a weekend';
  if (s.weekendRule === 'nextWeekday') text += ', moved to the Monday after a weekend';
  return text;
}
