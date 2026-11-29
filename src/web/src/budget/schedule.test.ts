import { describe, expect, it } from 'vitest';
import { blankScheduleForm, describeSchedule, formFromSchedule, scheduleFromForm, type ScheduleForm } from './schedule';
import type { Schedule } from '../api/types';

const form = (over: Partial<ScheduleForm>): ScheduleForm => ({ ...blankScheduleForm('2026-11-27'), ...over });
const ok = (f: ScheduleForm): Schedule => {
  const r = scheduleFromForm(f);
  if ('error' in r) throw new Error(r.error);
  return r.schedule;
};

describe('scheduleFromForm', () => {
  it('builds the owner pay rule: the last Friday of the month, then 5 days after', () => {
    expect(ok(form({ choice: 'nthWeekday', nth: 'last', weekday: 'friday', offsetDays: '5' }))).toEqual({
      pattern: 'monthlyNthWeekday', anchor: '2026-11-27', everyN: 1, dayOfMonth: null, secondDayOfMonth: null,
      nth: 'last', weekday: 'friday', offsetDays: 5, weekendRule: 'none',
    });
  });
  it('anchors every few weeks on the start date', () => {
    expect(ok(form({ choice: 'weeks', everyWeeks: '2' }))).toMatchObject({ pattern: 'everyNWeeks', anchor: '2026-11-27', everyN: 2 });
  });
  it('sends every 6 months on a day, with a weekend rule', () => {
    expect(ok(form({ choice: 'monthDay', day: '15', everyMonths: '6', weekendRule: 'nextWeekday' })))
      .toMatchObject({ pattern: 'monthlyOnDay', dayOfMonth: 15, everyN: 6, weekendRule: 'nextWeekday', offsetDays: 0 });
  });
  it('leaves fields the pattern does not use null', () => {
    expect(ok(form({ choice: 'twice', day: '1', secondDay: '15' }))).toEqual({
      pattern: 'twiceMonthly', anchor: null, everyN: null, dayOfMonth: 1, secondDayOfMonth: 15, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none',
    });
    expect(ok(form({ choice: 'lastDay' }))).toMatchObject({ pattern: 'monthlyLastDay', dayOfMonth: null, everyN: 1 });
  });
  it('allows days before as a negative offset', () => {
    expect(ok(form({ offsetDays: '-2' })).offsetDays).toBe(-2);
  });
  it('says what is wrong with the form', () => {
    expect(scheduleFromForm(form({ choice: 'weeks', everyWeeks: '0' }))).toEqual({ error: 'Every how many weeks must be 1 or more.' });
    expect(scheduleFromForm(form({ choice: 'monthDay', day: '32' }))).toEqual({ error: 'The day must be from 1 to 31.' });
    expect(scheduleFromForm(form({ offsetDays: '1.5' }))).toEqual({ error: 'Days after must be a whole number.' });
    expect(scheduleFromForm(form({ choice: 'twice', day: '5', secondDay: '5' }))).toEqual({ error: 'Choose two different days.' });
    expect(scheduleFromForm(form({ startDate: '' }))).toEqual({ error: 'Enter the first date that counts.' });
  });
});

describe('formFromSchedule', () => {
  it('reads back what it built', () => {
    const f = form({ choice: 'nthWeekday', nth: 'second', weekday: 'tuesday', everyMonths: '3', offsetDays: '1', weekendRule: 'previousWeekday' });
    expect(formFromSchedule(ok(f), f.startDate)).toEqual(f);
  });
});

describe('describeSchedule', () => {
  it('words each pattern plainly', () => {
    expect(describeSchedule(ok(form({ choice: 'weeks', everyWeeks: '2' })))).toBe('Every 2 weeks');
    expect(describeSchedule(ok(form({ choice: 'monthDay', day: '14' })))).toBe('On the 14th, every month');
    expect(describeSchedule(ok(form({ choice: 'monthDay', day: '22', everyMonths: '12' })))).toBe('On the 22nd, every year');
    expect(describeSchedule(ok(form({ choice: 'lastDay', everyMonths: '3' })))).toBe('On the last day, every 3 months');
    expect(describeSchedule(ok(form({ choice: 'twice', day: '1', secondDay: '15' })))).toBe('On the 1st and 15th of every month');
    expect(describeSchedule(ok(form({ choice: 'nthWeekday', nth: 'last', weekday: 'friday', offsetDays: '5' }))))
      .toBe('The last Friday, every month, then 5 days after');
    expect(describeSchedule(ok(form({ choice: 'monthDay', day: '11', weekendRule: 'nextWeekday' })))).toBe('On the 11th, every month, moved to the Monday after a weekend');
  });
});
