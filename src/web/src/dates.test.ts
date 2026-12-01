import { describe, expect, it } from 'vitest';
import { addMonths, countWeekday, dayText, longDate, monthName, monthTitle, numericDate, parseIso, parseMonthParam, periodLabel, rangeDates, startOfWeek, toIso } from './dates';

const thu10Dec = parseIso('2026-12-10');
const custom = { from: '2026-11', to: '2026-12' };

describe('date text', () => {
  it('writes days the way the mock-up shows them', () => {
    expect(dayText('2026-12-17')).toBe('Thu, 17 Dec');
    expect(longDate('2027-02-15')).toBe('15 February 2027');
    expect(monthName('2026-12')).toBe('December');
  });
  it('writes a register date as dd/mm/yyyy, as the date box shows it, so it keeps its shape on entering edit', () => {
    expect(numericDate('2026-11-30')).toBe('30/11/2026');
    expect(numericDate('2027-01-05')).toBe('05/01/2027');
    expect(numericDate('1900-01-01')).toBe('01/01/1900');
  });
  it('round-trips ISO dates as local calendar days', () => {
    expect(toIso(parseIso('2027-02-28'))).toBe('2027-02-28');
  });
});

describe('periodLabel', () => {
  it('names the week as Monday to Sunday around today', () => {
    expect(periodLabel('week', thu10Dec, '2026-12')).toBe('This week, 7 to 13 Dec');
  });
  it('names the fortnight as this week and the next', () => {
    expect(periodLabel('fortnight', thu10Dec, '2026-12')).toBe('This fortnight, 7 to 20 Dec');
  });
  it('names month and year', () => {
    expect(periodLabel('month', thu10Dec, '2026-12')).toBe('December 2026');
    expect(periodLabel('year', thu10Dec, '2026-12')).toBe('2026');
  });
  it('shows both months when a week crosses into the next', () => {
    expect(periodLabel('week', parseIso('2026-12-31'), '2026-12')).toBe('This week, 28 Dec to 3 Jan');
  });
  it('treats Sunday as the end of its week', () => {
    expect(toIso(startOfWeek(parseIso('2026-12-13')))).toBe('2026-12-07');
  });
});

describe('countWeekday', () => {
  it('counts Fridays in December 2026 as 4', () => {
    expect(countWeekday(parseIso('2026-12-01'), parseIso('2027-01-01'), 'friday')).toBe(4);
  });
  it('counts Fridays from today up to a pay date, not including it', () => {
    expect(countWeekday(thu10Dec, parseIso('2026-12-30'), 'friday')).toBe(3);
    expect(countWeekday(thu10Dec, parseIso('2026-12-11'), 'friday')).toBe(0);
  });
});

describe('rangeDates', () => {
  it('this month', () => expect(rangeDates('month', thu10Dec, custom)).toEqual({ from: '2026-12-01', to: '2026-12-31' }));
  it('last month', () => expect(rangeDates('lastmonth', thu10Dec, custom)).toEqual({ from: '2026-11-01', to: '2026-11-30' }));
  it('last 3 months includes this one', () => expect(rangeDates('3months', thu10Dec, custom)).toEqual({ from: '2026-10-01', to: '2026-12-31' }));
  it('this year and last year', () => {
    expect(rangeDates('year', thu10Dec, custom)).toEqual({ from: '2026-01-01', to: '2026-12-31' });
    expect(rangeDates('lastyear', thu10Dec, custom)).toEqual({ from: '2025-01-01', to: '2025-12-31' });
  });
  it('all dates asks for no limit', () => expect(rangeDates('all', thu10Dec, custom)).toEqual({}));
  it('custom months run from the first of one to the last of the other', () => {
    expect(rangeDates('custom', thu10Dec, { from: '2026-02', to: '2026-02' })).toEqual({ from: '2026-02-01', to: '2026-02-28' });
    expect(rangeDates('custom', thu10Dec, custom)).toEqual({ from: '2026-11-01', to: '2026-12-31' });
  });
  it('custom months given backwards are swapped', () => {
    expect(rangeDates('custom', thu10Dec, { from: '2026-12', to: '2026-11' })).toEqual({ from: '2026-11-01', to: '2026-12-31' });
  });
  it('last month from January is December of the year before', () => {
    expect(rangeDates('lastmonth', parseIso('2027-01-15'), custom)).toEqual({ from: '2026-12-01', to: '2026-12-31' });
  });
});

describe('month navigation', () => {
  it('moves across year ends both ways', () => {
    expect(addMonths('2026-12', 1)).toBe('2027-01');
    expect(addMonths('2027-01', -1)).toBe('2026-12');
    expect(addMonths('2026-03', -15)).toBe('2024-12');
  });
  it('never leaves the months the server accepts', () => {
    expect(addMonths('2999-12', 1)).toBe('2999-12');
    expect(addMonths('1900-01', -1)).toBe('1900-01');
  });
  it('reads a month from the address bar only when it is valid', () => {
    expect(parseMonthParam('2026-11')).toBe('2026-11');
    for (const bad of [null, '', '2026-13', '2026-1', '1899-12', '3000-01', 'soon']) expect(parseMonthParam(bad), String(bad)).toBeNull();
  });
  it('titles a month', () => expect(monthTitle('2027-01')).toBe('January 2027'));
});
