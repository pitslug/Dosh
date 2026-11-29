import { describe, expect, it } from 'vitest';
import {
  aboutDollars, canAllocate, leaves, planPayCents, scheduleText, shareOfPay, splitRepayment, underfundedSummary, weeksToMainPay,
} from './logic';
import { parseIso } from '../dates';
import type { BudgetCategory, BudgetGroup, Figures, ScheduledItem } from '../api/types';

const fig = (over: Partial<Figures> = {}): Figures => ({
  neededCents: 0, planCents: 0, allocatedCents: 0, activityCents: 0, availableCents: 0, underfundedCents: 0, fundedWeeks: null, status: 'covered', ...over,
});
const cat = (id: string, over: Partial<BudgetCategory> = {}): BudgetCategory => ({
  id, name: id, kind: 'normal', need: null, dueDate: null, figures: fig(), items: [], ...over,
});
const group = (id: string, categories: BudgetCategory[]): BudgetGroup => ({ id, name: id, totals: fig(), categories });

const pay = (over: Partial<ScheduledItem>): ScheduledItem => ({
  id: 'p', kind: 'pay', name: 'Pay', amountCents: 0, categoryId: null, accountId: null, isActive: true, nextDue: null,
  schedule: { pattern: 'monthlyOnDay', anchor: null, everyN: 1, dayOfMonth: 1, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' },
  ...over,
});

describe('leaves', () => {
  it('lists line items in place of their parent, in display order', () => {
    const groups = [group('bills', [cat('utilities', { items: [cat('power'), cat('gas')] }), cat('rates')]), group('living', [cat('groceries')])];
    expect(leaves(groups).map((c) => c.id)).toEqual(['power', 'gas', 'rates', 'groceries']);
  });
});

describe('underfundedSummary', () => {
  const groups = [group('g', [
    cat('utilities', { figures: fig({ underfundedCents: 99999 }), items: [cat('water', { figures: fig({ underfundedCents: 4334 }) })] }),
    cat('rego', { figures: fig({ underfundedCents: 6500 }) }),
    cat('household', { figures: fig({ underfundedCents: 5000 }) }),
  ])];
  it('adds the leaves only, never a parent total as well', () => {
    expect(underfundedSummary(groups, 100000).totalCents).toBe(15834);
  });
  it('can fund all of it when Unallocated covers it', () => {
    expect(underfundedSummary(groups, 100000).canFundCents).toBe(15834);
  });
  it('can fund only what Unallocated holds', () => {
    expect(underfundedSummary(groups, 10000).canFundCents).toBe(10000);
  });
  it('can fund nothing when Unallocated is zero or below', () => {
    expect(underfundedSummary(groups, 0).canFundCents).toBe(0);
    expect(underfundedSummary(groups, -500).canFundCents).toBe(0);
  });
});

describe('canAllocate', () => {
  it('allows a normal leaf', () => expect(canAllocate(cat('a'))).toBe(true));
  it('refuses a parent with line items', () => expect(canAllocate(cat('a', { items: [cat('b')] }))).toBe(false));
  it('refuses a card payment category with no need', () => expect(canAllocate(cat('a', { kind: 'cardPayment' }))).toBe(false));
  it('allows a loan payment category with a need', () =>
    expect(canAllocate(cat('a', { kind: 'loanPayment', need: { kind: 'monthly', amountCents: 320000 } }))).toBe(true));
});

describe('planPayCents', () => {
  const fortnightly = pay({ amountCents: 245000, schedule: { ...pay({}).schedule, pattern: 'everyNWeeks', everyN: 2 } });
  const monthly = pay({ amountCents: 790000 });
  it('annualises then divides by the scale', () => {
    // 2450 x 26 + 7900 x 12 = 158,500 a year
    expect(planPayCents([fortnightly, monthly], 'year')).toBe(15850000);
    expect(planPayCents([fortnightly, monthly], 'month')).toBe(1320833); // 13,208.333...
    expect(planPayCents([fortnightly, monthly], 'week')).toBe(304808); // 3,048.0769...
    expect(planPayCents([fortnightly, monthly], 'fortnight')).toBe(609615); // 6,096.1538...
  });
  it('ignores bills and inactive pays', () => {
    expect(planPayCents([monthly, pay({ amountCents: 100, kind: 'bill' }), pay({ amountCents: 100, isActive: false })], 'year')).toBe(9480000);
  });
});

describe('shareOfPay', () => {
  it('gives a percentage to one decimal place without floating point', () => {
    expect(shareOfPay(92308, 304808)).toBe('30.3%');
    expect(shareOfPay(1, 3)).toBe('33.3%');
    expect(shareOfPay(2, 3)).toBe('66.7%');
  });
  it('is empty with no pay', () => expect(shareOfPay(100, 0)).toBe(''));
});

describe('weeksToMainPay', () => {
  const pays = [
    { scheduledItemId: 'j', name: 'Jordan', amountCents: 245000, nextDate: '2026-12-17' },
    { scheduledItemId: 'a', name: 'Alex', amountCents: 790000, nextDate: '2026-12-30' },
  ];
  it('counts weeks to the largest pay', () => {
    expect(weeksToMainPay(pays, parseIso('2026-12-10'), 'friday')).toEqual({ name: 'Alex', weeks: 3 });
  });
  it('is null with no pays', () => expect(weeksToMainPay([], parseIso('2026-12-10'), 'friday')).toBeNull());
});

describe('splitRepayment', () => {
  it('splits a monthly home loan repayment at 5.5%', () => {
    expect(splitRepayment(41230000, 550, 12, 320000)).toEqual({ interestCents: 188971, principalCents: 131029 });
  });
  it('charges no interest when the offset covers the loan', () => {
    expect(splitRepayment(-100, 550, 12, 320000)).toEqual({ interestCents: 0, principalCents: 320000 });
  });
});

describe('text helpers', () => {
  it('rounds to whole dollars for "about" figures', () => {
    expect(aboutDollars(188971)).toBe('$1,890');
    expect(aboutDollars(131029)).toBe('$1,310');
  });
  it('words a schedule', () => {
    expect(scheduleText(pay({ schedule: { ...pay({}).schedule, everyN: 3 } }))).toBe('every 3 months');
    expect(scheduleText(pay({ schedule: { ...pay({}).schedule, everyN: 12 } }))).toBe('every year');
    expect(scheduleText(pay({ schedule: { ...pay({}).schedule, pattern: 'everyNWeeks', everyN: 2 } }))).toBe('every fortnight');
  });
});
