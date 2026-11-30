import { describe, expect, it } from 'vitest';
import type { ComingUpEntry, Figures } from '../api/types';
import { comingEvents, effectiveLayout, payFlag, meterPercent, periodHolding, runwayCellClass, type RunwayPeriod } from './layouts';

const figures = (over: Partial<Figures> = {}): Figures => ({
  neededCents: 0, monthNeededCents: 0, planCents: 0, allocatedCents: 0, activityCents: 0, availableCents: 0, underfundedCents: 0,
  cashOverspentCents: 0, creditOverspentCents: 0, fundedWeeks: null, status: 'covered', ...over,
});
function must<T>(v: T | undefined): T {
  if (v === undefined) throw new Error('missing');
  return v;
}
const entry = (kind: 'pay' | 'bill', name: string, date: string, amountCents: number, overdueCount = 0): ComingUpEntry =>
  ({ kind, scheduledItemId: 'si-' + name, categoryId: kind === 'bill' ? 'c-' + name : null, name, date, amountCents, overdueCount });

describe('the coming-up strip on the Board', () => {
  it('words an entry the server collapsed from overdue occurrences by its count, with the server total', () => {
    const [gas, next] = comingEvents([entry('bill', 'Gas', '2026-09-20', -48000, 3), entry('bill', 'Gas', '2026-12-20', -16000)]);
    expect([gas?.title, gas?.date, gas?.amountCents]).toEqual(['Gas, 3 overdue', '2026-09-20', -48000]);
    expect(next?.title).toBe('Gas');
    expect(gas?.key).not.toBe(next?.key);
  });

  it('shows exactly the server list in its order, overdue and repeated entries included, with no dates worked out', () => {
    const list = [
      entry('bill', 'Phones', '2026-12-01', -6500, 1),
      entry('bill', 'Streaming', '2026-12-14', -2299),
      entry('pay', 'Jordan', '2026-12-17', 245000),
      entry('pay', 'Jordan', '2026-12-31', 245000),
      entry('bill', 'Far away', '2027-06-01', -100),
    ];
    const events = comingEvents(list);
    expect(events.map((e) => [e.date, e.title, e.amountCents, e.kind])).toEqual([
      ['2026-12-01', 'Phones, 1 overdue', -6500, 'out'],
      ['2026-12-14', 'Streaming', -2299, 'out'],
      ['2026-12-17', 'Pay, Jordan', 245000, 'in'],
      ['2026-12-31', 'Pay, Jordan', 245000, 'in'],
      ['2027-06-01', 'Far away', -100, 'out'],
    ]);
    expect(new Set(events.map((e) => e.key)).size).toBe(list.length);
  });

  it('is empty when the server sends nothing', () => {
    expect(comingEvents([])).toEqual([]);
  });
});

describe('the Runway pay flag', () => {
  it('names the pays in the server order, and is empty when none land', () => {
    const p = (names: string[]): RunwayPeriod => ({
      start: '2026-12-14', end: '2026-12-20', label: '14 Dec', payCents: 0,
      pays: names.map((name) => ({ scheduledItemId: 'si-' + name, name, amountCents: 1 })),
    });
    expect(payFlag(p(['Jordan', 'Alex']))).toBe('Pay: Jordan, Alex');
    expect(payFlag(p([]))).toBe('');
  });
});

describe('a tile meter', () => {
  it('is the share of the month allocated against the month needed, in whole percent', () => {
    expect(meterPercent(figures({ allocatedCents: 10000, monthNeededCents: 15000 }))).toBe(67);
    expect(meterPercent(figures({ allocatedCents: 6000, monthNeededCents: 10334 }))).toBe(58);
  });
  it('stops at 100 and never goes below 0', () => {
    expect(meterPercent(figures({ allocatedCents: 30000, monthNeededCents: 15000 }))).toBe(100);
    expect(meterPercent(figures({ allocatedCents: -500, monthNeededCents: 15000 }))).toBe(0);
  });
  it('is full when nothing is needed', () => {
    expect(meterPercent(figures({ allocatedCents: 0, monthNeededCents: 0 }))).toBe(100);
  });
});

describe('runway periods and cells', () => {
  const periods: RunwayPeriod[] = [
    { start: '2026-12-07', end: '2026-12-13', label: '7 Dec', payCents: 0, pays: [] },
    { start: '2026-12-14', end: '2026-12-20', label: '14 Dec', payCents: 245000, pays: [{ scheduledItemId: 'si-jordan', name: 'Jordan', amountCents: 245000 }] },
  ];

  it('finds the period holding a date, both ends included', () => {
    expect(periodHolding(periods, '2026-12-07')).toBe(0);
    expect(periodHolding(periods, '2026-12-13')).toBe(0);
    expect(periodHolding(periods, '2026-12-14')).toBe(1);
    expect(periodHolding(periods, '2027-01-21')).toBe(-1);
  });

  it('marks a funded cell full and a bill as due', () => {
    expect(runwayCellClass({ neededCents: 100, funded: true, hasBill: false }, must(periods[0]), '2027-01-21')).toBe('cell full');
    expect(runwayCellClass({ neededCents: 100, funded: true, hasBill: true }, must(periods[0]), '2027-01-21')).toBe('cell full due');
  });

  it('marks an uncovered bill before the funded-ahead line as a gap and one after it as later', () => {
    expect(runwayCellClass({ neededCents: 100, funded: false, hasBill: true }, must(periods[1]), '2027-01-21')).toBe('cell due gap');
    expect(runwayCellClass({ neededCents: 100, funded: false, hasBill: true }, must(periods[1]), '2026-12-10')).toBe('cell due later');
    expect(runwayCellClass({ neededCents: 100, funded: false, hasBill: false }, must(periods[1]), '2026-12-10')).toBe('cell');
  });
});

describe('the layout in use', () => {
  it('is the chosen one on a wide screen and always the Board on a phone', () => {
    expect(effectiveLayout('runway', false)).toBe('runway');
    expect(effectiveLayout('list', true)).toBe('board');
    expect(effectiveLayout('runway', true)).toBe('board');
  });
});
