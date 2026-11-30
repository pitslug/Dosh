import { describe, expect, it } from 'vitest';
import type { BudgetCategory, BudgetGroup, BudgetPay, Figures } from '../api/types';
import { parseIso } from '../dates';
import { comingUp, effectiveLayout, meterPercent, periodHolding, runwayCellClass, type RunwayPeriod } from './layouts';

const figures = (over: Partial<Figures> = {}): Figures => ({
  neededCents: 0, monthNeededCents: 0, planCents: 0, allocatedCents: 0, activityCents: 0, availableCents: 0, underfundedCents: 0,
  cashOverspentCents: 0, creditOverspentCents: 0, fundedWeeks: null, status: 'covered', ...over,
});
const cat = (id: string, over: Partial<BudgetCategory> = {}): BudgetCategory => ({
  id, name: id, kind: 'normal', isHidden: false, priority: 'important', need: null, dueDate: null, bill: null,
  figures: figures(), funding: null, items: [], ...over,
});
const bill = (id: string, nextDue: string | null, amountCents: number) =>
  cat(id, { bill: { scheduledItemId: 'si-' + id, amountCents, nextDue, paidThrough: null } });
function must<T>(v: T | undefined): T {
  if (v === undefined) throw new Error('missing');
  return v;
}
const pay = (name: string, nextDate: string | null, amountCents: number): BudgetPay => ({ scheduledItemId: 'si-' + name, name, amountCents, nextDate });

describe('the coming-up strip on the Board', () => {
  const today = parseIso('2026-12-10');
  const groups: BudgetGroup[] = [{
    id: 'bills', name: 'Bills', totals: figures(), categories: [
      cat('utilities', { items: [bill('gas', '2026-12-22', 16000), bill('power', '2027-01-19', 42000)] }),
      bill('streaming', '2026-12-14', 2299),
      bill('phones', '2026-12-09', 6500),
      bill('rego', null, 78000),
    ],
  }];

  it('lists the next pay and bill dates the server gave that fall in the next three weeks, soonest first', () => {
    const events = comingUp(groups, [pay('Alex', '2026-12-30', 790000), pay('Jordan', '2026-12-17', 245000)], today);
    expect(events.map((e) => [e.date, e.title, e.amountCents, e.kind])).toEqual([
      ['2026-12-14', 'streaming', -2299, 'out'],
      ['2026-12-17', 'Pay, Jordan', 245000, 'in'],
      ['2026-12-22', 'gas', -16000, 'out'],
      ['2026-12-30', 'Pay, Alex', 790000, 'in'],
    ]);
  });

  it('includes today and leaves out anything already past, without a date, or three weeks away or more', () => {
    const events = comingUp([{ ...must(groups[0]), categories: [bill('a', '2026-12-10', 100), bill('b', '2026-12-31', 100), bill('c', '2026-12-30', 100)] }], [pay('Sam', null, 1)], today);
    expect(events.map((e) => e.date)).toEqual(['2026-12-10', '2026-12-30']);
  });

  it('puts a pay before a bill on the same day', () => {
    const events = comingUp([{ ...must(groups[0]), categories: [bill('rent', '2026-12-17', 100)] }], [pay('Jordan', '2026-12-17', 245000)], today);
    expect(events.map((e) => e.kind)).toEqual(['in', 'out']);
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
    { start: '2026-12-07', end: '2026-12-13', label: '7 Dec', payCents: 0 },
    { start: '2026-12-14', end: '2026-12-20', label: '14 Dec', payCents: 245000 },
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
