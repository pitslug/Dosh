import { describe, expect, it } from 'vitest';
import {
  aboutDollars, canAllocate, fundMessage, leaves, nextPay, scheduleText, shareOfPay, splitRepayment, uncategorisedSpend, underfundedSummary, visibleGroups,
} from './logic';
import type { BudgetCategory, BudgetGroup, Figures, ScheduledItem } from '../api/types';

const fig = (over: Partial<Figures> = {}): Figures => ({
  neededCents: 0, monthNeededCents: 0, planCents: 0, allocatedCents: 0, activityCents: 0, availableCents: 0, underfundedCents: 0,
  cashOverspentCents: 0, creditOverspentCents: 0, fundedWeeks: null, status: 'covered', ...over,
});
const cat = (id: string, over: Partial<BudgetCategory> = {}): BudgetCategory => ({
  id, name: id, kind: 'normal', isHidden: false, priority: 'important', need: null, dueDate: null, bill: null, figures: fig(), items: [], ...over,
});
const group = (id: string, categories: BudgetCategory[]): BudgetGroup => ({ id, name: id, totals: fig(), categories });

const pay = (over: Partial<ScheduledItem>): ScheduledItem => ({
  id: 'p', kind: 'pay', name: 'Pay', amountCents: 0, categoryId: null, accountId: null, startDate: '2026-01-01', isActive: true, nextDue: null,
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
  it('allows a card payment category, to pay down earlier card debt', () => expect(canAllocate(cat('a', { kind: 'cardPayment' }))).toBe(true));
  it('allows a loan payment category with a need', () =>
    expect(canAllocate(cat('a', { kind: 'loanPayment', need: { kind: 'monthly', amountCents: 320000, mode: 'topUp', scheduledItemId: null } }))).toBe(true));
});

describe('shareOfPay', () => {
  it('gives a percentage to one decimal place without floating point', () => {
    expect(shareOfPay(92308, 304808)).toBe('30.3%');
    expect(shareOfPay(1, 3)).toBe('33.3%');
    expect(shareOfPay(2, 3)).toBe('66.7%');
  });
  it('is empty with no pay', () => expect(shareOfPay(100, 0)).toBe(''));
});

describe('hidden categories', () => {
  const groups = [group('g', [
    cat('utilities', { items: [cat('power', { figures: fig({ underfundedCents: 100 }) }), cat('gas', { isHidden: true, figures: fig({ underfundedCents: 200 }) })] }),
    cat('old', { isHidden: true, items: [cat('x', { figures: fig({ underfundedCents: 400 }) })] }),
    cat('rates', { figures: fig({ underfundedCents: 800 }) }),
  ])];
  it('drops hidden categories and line items, and the line items of a hidden category', () => {
    expect(leaves(visibleGroups(groups)).map((c) => c.id)).toEqual(['power', 'rates']);
  });
  it('leaves hidden categories out of Underfunded, as Fund underfunded skips them', () => {
    expect(underfundedSummary(groups, 10000).totalCents).toBe(900);
  });
});

describe('nextPay', () => {
  it('takes the soonest pay that has a date', () => {
    expect(nextPay([
      { scheduledItemId: 'a', name: 'A', amountCents: 1, nextDate: '2026-12-30' },
      { scheduledItemId: 'b', name: 'B', amountCents: 1, nextDate: null },
      { scheduledItemId: 'c', name: 'C', amountCents: 1, nextDate: '2026-12-17' },
    ])?.name).toBe('C');
  });
});

describe('fundMessage', () => {
  const name = (id: string) => ({ g: 'Gifts', w: 'Water', r: 'Car registration', h: 'Household', s: 'Streaming' }[id] ?? id);
  const short = (...ids: string[]) => ids.map((categoryId, i) => ({ categoryId, amountCents: (i + 1) * 1000 }));
  it('says how much was allocated when everything was funded', () => {
    expect(fundMessage({ allocatedCents: 15834, funded: [{ categoryId: 'w' }, { categoryId: 'r' }], leftShort: [] }, name))
      .toBe('Allocated $158.34 across 2 categories.');
  });
  it('names what is still short, up to three, then how many more', () => {
    expect(fundMessage({ allocatedCents: 34200, funded: [{ categoryId: 'g' }], leftShort: short('g') }, name))
      .toBe('Allocated $342.00 across 1 category. Still short: Gifts by $10.00.');
    expect(fundMessage({ allocatedCents: 34200, funded: [{ categoryId: 'g' }], leftShort: short('g', 'w', 'r') }, name))
      .toBe('Allocated $342.00 across 1 category. Still short: Gifts by $10.00, Water by $20.00 and Car registration by $30.00.');
    expect(fundMessage({ allocatedCents: 0, funded: [], leftShort: short('g', 'w', 'r', 'h', 's') }, name))
      .toBe('Nothing left in Unallocated to give. Still short: Gifts by $10.00, Water by $20.00 and Car registration by $30.00, and 2 more.');
  });
});

describe('uncategorisedSpend', () => {
  it('turns the bucket balance into an amount waiting for a category', () => {
    expect(uncategorisedSpend(-1200)).toBe(1200);
    expect(uncategorisedSpend(0)).toBe(0);
    expect(uncategorisedSpend(500)).toBe(0);
  });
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
