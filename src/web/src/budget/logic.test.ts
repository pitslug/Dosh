import { describe, expect, it } from 'vitest';
import {
  aboutDollars, canAllocate, emptyReason, fundingChoices, fundMessage, isLoansOwnSchedule, leaves, loanNeedWarnings, nextPay, scheduleText, shareOfPay, splitRepayment, uncategorisedSpend, underfundedSummary, visibleGroups,
} from './logic';
import type { BudgetCategory, BudgetGroup, Figures, ScheduledItem } from '../api/types';

const fig = (over: Partial<Figures> = {}): Figures => ({
  neededCents: 0, monthNeededCents: 0, planCents: 0, allocatedCents: 0, activityCents: 0, availableCents: 0, underfundedCents: 0,
  cashOverspentCents: 0, creditOverspentCents: 0, fundedWeeks: null, status: 'covered', ...over,
});
const cat = (id: string, over: Partial<BudgetCategory> = {}): BudgetCategory => ({
  id, name: id, kind: 'normal', isHidden: false, priority: 'important', need: null, bill: null, figures: fig(), funding: null, items: [], ...over,
});
const group = (id: string, categories: BudgetCategory[]): BudgetGroup => ({ id, name: id, totals: fig(), categories });

const pay = (over: Partial<ScheduledItem>): ScheduledItem => ({
  id: 'p', budgetId: 'b1', kind: 'pay', name: 'Pay', amountCents: 0, categoryId: null, startDate: '2026-01-01', isActive: true, mode: null, nextDue: null,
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

describe('loanNeedWarnings', () => {
  const bill = { kind: 'bill' as const, amountCents: 320000, active: true, priority: 'critical' as const };
  it('says nothing when the bill covers the repayment at Critical', () => {
    expect(loanNeedWarnings(bill, 320000)).toEqual([]);
    expect(loanNeedWarnings({ ...bill, amountCents: 400000 }, 320000)).toEqual([]);
  });
  it('warns when the bill is less than the repayment', () =>
    expect(loanNeedWarnings({ ...bill, amountCents: 300000 }, 320000)).toEqual(["$3,000.00 is less than the loan's repayment of $3,200.00."]));
  it('asks for a check instead of comparing amounts when the schedule was changed', () =>
    expect(loanNeedWarnings({ ...bill, amountCents: 80000, scheduleChanged: true }, 320000)).toEqual(["This schedule is not the loan's own. Check it still covers the repayment of $3,200.00."]));
  it('warns when the priority is lowered', () =>
    expect(loanNeedWarnings({ ...bill, priority: 'flexible' }, 320000)).toHaveLength(1));
  it('warns once when the need is removed, whatever the priority', () =>
    expect(loanNeedWarnings({ ...bill, kind: 'none', priority: 'flexible' }, 320000)).toEqual(['Nothing will be set aside for this loan. Its repayment is $3,200.00.']));
  it('warns when the bill is inactive or swapped for a plain amount', () => {
    expect(loanNeedWarnings({ ...bill, active: false }, 320000)).toEqual(["An inactive need asks for nothing. The loan's repayment is $3,200.00."]);
    expect(loanNeedWarnings({ ...bill, kind: 'monthly' }, 320000)).toHaveLength(1);
    expect(loanNeedWarnings({ ...bill, kind: 'fortnightly' }, 320000))
      .toEqual(["A weekly, fortnightly or monthly amount replaces the loan's repayment of $3,200.00, so its due dates are no longer tracked."]);
  });
});

describe('isLoansOwnSchedule', () => {
  const blank = { anchor: null, everyN: null, dayOfMonth: null, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: null, weekendRule: null };
  it('matches the plain schedule of each frequency', () => {
    expect(isLoansOwnSchedule({ ...blank, pattern: 'monthlyOnDay', everyN: 1, dayOfMonth: 20 }, 'monthly')).toBe(true);
    expect(isLoansOwnSchedule({ ...blank, pattern: 'everyNWeeks', everyN: 2 }, 'fortnightly')).toBe(true);
    expect(isLoansOwnSchedule({ ...blank, pattern: 'everyNWeeks', everyN: 1 }, 'weekly')).toBe(true);
  });
  it('does not match another rhythm', () => {
    expect(isLoansOwnSchedule({ ...blank, pattern: 'everyNWeeks', everyN: 1 }, 'monthly')).toBe(false);
    expect(isLoansOwnSchedule({ ...blank, pattern: 'monthlyOnDay', everyN: 3, dayOfMonth: 1 }, 'monthly')).toBe(false);
    expect(isLoansOwnSchedule({ ...blank, pattern: 'everyNWeeks', everyN: 2 }, 'weekly')).toBe(false);
  });
});

describe('fundingChoices', () => {
  const need = { kind: 'monthly' as const, amountCents: 40000, mode: 'topUp' as const, scheduledItemId: null };
  const funding = { toNeededCents: 40000, overfundedCents: 0, lastMonthAllocatedCents: 50000, lastMonthSpentCents: 60000, averageAllocatedCents: 40000, averageSpentCents: 30000, averageMonths: 3, toCoverShortfallCents: 40000 };
  it('funds to Needed by the amount still short', () => {
    const { toNeeded } = fundingChoices(cat('g', { need, funding, figures: fig({ allocatedCents: 10000, availableCents: 10000 }) }));
    expect(toNeeded).toMatchObject({ showCents: 30000, setTo: 40000, enabled: true });
  });
  it('has nothing to fund once Needed is covered', () =>
    expect(fundingChoices(cat('g', { need, funding, figures: fig({ allocatedCents: 40000 }) })).toNeeded?.enabled).toBe(false));
  it('copies earlier months as the new allocation', () => {
    const { earlier } = fundingChoices(cat('g', { need, funding, figures: fig({ allocatedCents: 10000 }) }));
    expect(earlier.map((o) => [o.key, o.setTo])).toEqual([['lastAllocated', 50000], ['lastSpent', 60000], ['averageAllocated', 40000], ['averageSpent', 30000]]);
  });
  it('leaves out earlier-month choices when there is no earlier month', () =>
    expect(fundingChoices(cat('g', { need, funding: { ...funding, lastMonthAllocatedCents: null, lastMonthSpentCents: null, averageAllocatedCents: null, averageSpentCents: null, averageMonths: 0 } })).earlier).toEqual([]));
  it('takes money back: the part over Needed, what is left, or all of it', () => {
    const { takeBack } = fundingChoices(cat('g', { need, funding: { ...funding, overfundedCents: 15000 }, figures: fig({ allocatedCents: 55000, availableCents: 20000 }) }));
    expect(takeBack.map((o) => [o.key, o.showCents, o.setTo, o.enabled])).toEqual([['trim', 15000, 40000, true], ['left', 20000, 35000, true], ['clear', 55000, 0, true]]);
  });
  it('funds the shortfall by what it adds, sending the figure the server gave', () => {
    // Need 200.00, allocated 100.00, spent 250.00: the server says 250.00, which adds 150.00.
    const { shortfall } = fundingChoices(cat('g', { need, funding: { ...funding, toCoverShortfallCents: 25000 }, figures: fig({ allocatedCents: 10000, availableCents: -15000 }) }));
    expect(shortfall).toMatchObject({ key: 'shortfall', label: 'Fund shortfall', showCents: 15000, setTo: 25000, enabled: true });
  });
  it('offers no shortfall when it would add nothing, need or not', () => {
    expect(fundingChoices(cat('g', { need, funding: { ...funding, toCoverShortfallCents: 40000 }, figures: fig({ allocatedCents: 40000 }) })).shortfall).toBeNull();
    expect(fundingChoices(cat('g', { funding: { ...funding, toCoverShortfallCents: 3000 }, figures: fig({ allocatedCents: 3000 }) })).shortfall).toBeNull();
  });
  it('offers the shortfall on a category with no need that is overspent', () =>
    expect(fundingChoices(cat('g', { funding: { ...funding, toCoverShortfallCents: 500 }, figures: fig({ allocatedCents: 0, availableCents: -500 }) })).shortfall)
      .toMatchObject({ showCents: 500, setTo: 500 }));
  it('does not offer to take back from an overspent or empty category', () => {
    const { takeBack } = fundingChoices(cat('g', { need, funding, figures: fig({ allocatedCents: 0, availableCents: -500 }) }));
    expect(takeBack.every((o) => !o.enabled)).toBe(true);
  });
});

describe('fundingChoices without a need or with money carried in', () => {
  const funding = { toNeededCents: 4000, overfundedCents: 0, lastMonthAllocatedCents: null, lastMonthSpentCents: null, averageAllocatedCents: null, averageSpentCents: null, averageMonths: 0, toCoverShortfallCents: 4000 };
  it('offers no Needed choices for a category with no need', () => {
    const { toNeeded, takeBack } = fundingChoices(cat('g', { funding, figures: fig({ allocatedCents: 4000, availableCents: 4000 }) }));
    expect(toNeeded).toBeNull();
    expect(takeBack.map((o) => o.key)).toEqual(['left', 'clear']);
  });
  it('never takes an allocation below zero when money was carried in', () => {
    const { takeBack } = fundingChoices(cat('g', { funding, figures: fig({ allocatedCents: 4000, availableCents: 30000 }) }));
    expect(takeBack.find((o) => o.key === 'left')).toMatchObject({ showCents: 4000, setTo: 0 });
  });
});

describe('why the budget page has no categories to show', () => {
  it('is no groups when the budget has none', () => expect(emptyReason([])).toBe('noGroups'));
  it('is no categories when there are groups but none holds a category', () => {
    expect(emptyReason([group('a', []), group('b', [])])).toBe('noCategories');
  });
  it('is all hidden when categories exist but every one is hidden', () => {
    expect(emptyReason([group('a', [cat('x', { isHidden: true })]), group('b', [])])).toBe('allHidden');
  });
  it('is nothing while any category shows, even beside an empty group', () => {
    expect(emptyReason([group('a', []), group('b', [cat('x', { isHidden: true }), cat('y')])])).toBeNull();
  });
});
