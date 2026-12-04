import { describe, expect, it } from 'vitest';
import {
  aboutDollars, canAllocate, emptyReason, fundingChoices, fundMessage, hideAsk, leaves, loanNeedWarnings, nextPay, scheduleText, shareOfPay, splitRepayment, uncategorisedSpend, visibleGroups,
} from './logic';
import type { BudgetCategory, BudgetGroup, Figures, Funding, ScheduledItem } from '../api/types';
import { HIDE_TEXT } from '../labels';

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

  // Owner, 3 December 2026: a hidden category still shows while its month is not zero (the safety net).
  for (const [figure, over] of [['Available', { availableCents: 5 }], ['Activity', { activityCents: -5 }], ['Allocated', { allocatedCents: 5 }]] as const) {
    it(`keeps a hidden leaf whose ${figure} in the month is not zero, and only that clause`, () => {
      const shown = visibleGroups([group('g', [cat('old', { isHidden: true, figures: fig(over) }), cat('gone', { isHidden: true })])]);
      expect(leaves(shown).map((c) => c.id)).toEqual(['old']);
    });
  }
  it('keeps a hidden line item whose month is not zero, under a shown parent', () => {
    const shown = visibleGroups([group('g', [cat('utilities', { items: [cat('power'), cat('gas', { isHidden: true, figures: fig({ activityCents: -100 }) }), cat('water', { isHidden: true })] })])]);
    expect(leaves(shown).map((c) => c.id)).toEqual(['power', 'gas']);
  });
  it('keeps a hidden parent with only those of its line items whose month is not zero; one with none is dropped', () => {
    const shown = visibleGroups([group('g', [
      cat('old', { isHidden: true, items: [cat('x', { figures: fig({ availableCents: -50 }) }), cat('y')] }),
      cat('older', { isHidden: true, items: [cat('z')] }),
    ])]);
    expect(shown[0]?.categories.map((c) => c.id)).toEqual(['old']);
    expect(leaves(shown).map((c) => c.id)).toEqual(['x']);
  });
  it('a budget whose only categories are hidden but not zero is not empty', () => {
    expect(emptyReason([group('g', [cat('old', { isHidden: true, figures: fig({ availableCents: 1 }) })])])).toBeNull();
    expect(emptyReason([group('g', [cat('old', { isHidden: true })])])).toBe('allHidden');
  });
});

describe('hideAsk', () => {
  it('hides at once a category whose Available is zero, whatever else it holds', () => {
    expect(hideAsk(cat('a', { figures: fig({ allocatedCents: 500, activityCents: -500 }) }), false)).toEqual({ kind: 'now' });
  });
  // The figure returned is the server's `returnableCents`, never the month's Available alone (owner, 3 December 2026).
  const holding = (available: number, returnable: number) =>
    cat('a', { figures: fig({ availableCents: available }), funding: { returnableCents: returnable } as Funding });
  it('asks to return what a category holds when returning all of it overspends no later month', () => {
    expect(hideAsk(holding(1234, 1234), false)).toEqual({ kind: 'return', cents: 1234, availableCents: 1234 });
  });
  it('asks to return only what can come out without overspending a later month, which may be less than Available', () => {
    expect(hideAsk(holding(1234, 500), false)).toEqual({ kind: 'return', cents: 500, availableCents: 1234 });
    expect(HIDE_TEXT.holdsPart('Fuel', '$12.34', '$5.00'))
      .toBe('Fuel holds $12.34, of which $5.00 can be returned without overspending a later month. Return that and hide it?');
  });
  it('explains and hides nothing when returning any of it would overspend a later month', () => {
    expect(hideAsk(holding(1234, 0), false)).toEqual({ kind: 'needed', availableCents: 1234 });
    expect(HIDE_TEXT.needed('Fuel', '$12.34')).toBe('Fuel holds $12.34, but returning any of it would overspend a later month, so none can be returned. It stays shown.');
  });
  it('asks to cover an overspent category first', () => {
    expect(hideAsk(cat('a', { figures: fig({ availableCents: -4550 }) }), false)).toEqual({ kind: 'overspent', cents: 4550 });
  });
  it('judges a category holding line items by its line items, not their sum', () => {
    const items = [cat('x', { figures: fig({ availableCents: 500 }) }), cat('y', { figures: fig({ availableCents: -500 }) })];
    expect(hideAsk(cat('p', { items, figures: fig() }), false)).toEqual({ kind: 'items' });
    expect(hideAsk(cat('p', { items: [cat('x'), cat('y', { figures: fig({ activityCents: -5 }) })] }), false)).toEqual({ kind: 'now' });
  });
  it('names a hidden line item that still holds money or is overspent, rather than asking to hide it', () => {
    const held = cat('x', { isHidden: true, figures: fig({ availableCents: 700 }) });
    expect(hideAsk(cat('p', { items: [cat('y', { figures: fig({ availableCents: 5 }) }), held] }), false)).toEqual({ kind: 'hiddenItem', name: 'x', cents: 700 });
    const over = cat('x', { isHidden: true, figures: fig({ availableCents: -300 }) });
    expect(hideAsk(cat('p', { items: [over] }), false)).toEqual({ kind: 'hiddenItem', name: 'x', cents: -300 });
  });
  it('words a hidden line item plainly, never asking to hide what is already hidden', () => {
    expect(HIDE_TEXT.hiddenItem('Water', 'Utilities', '$7.00', true)).toBe('Water, a hidden line item of Utilities, still holds $7.00. Show it and return its money first.');
    expect(HIDE_TEXT.hiddenItem('Water', 'Utilities', '$3.00', false)).toBe('Water, a hidden line item of Utilities, is overspent by $3.00. Show it and cover it first.');
  });
  it('sends a payment category and the monthly buffer straight to the server, which answers as before', () => {
    expect(hideAsk(cat('a', { kind: 'cardPayment', figures: fig({ availableCents: 900 }) }), false)).toEqual({ kind: 'now' });
    expect(hideAsk(cat('a', { kind: 'loanPayment', figures: fig({ availableCents: -900 }) }), false)).toEqual({ kind: 'now' });
    expect(hideAsk(cat('a', { figures: fig({ availableCents: 900 }) }), true)).toEqual({ kind: 'now' });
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
  it('says nothing was underfunded when nothing was funded and nothing is left short, whatever the money came from', () => {
    expect(fundMessage({ allocatedCents: 0, funded: [], leftShort: [] }, name)).toBe('Nothing was underfunded.');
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

describe('fundMessage from a category', () => {
  const name = (id: string) => ({ g: 'Gifts', w: 'Water' }[id] ?? id);
  it('names the category the money came from', () => {
    expect(fundMessage({ allocatedCents: 15834, funded: [{ categoryId: 'w' }, { categoryId: 'g' }], leftShort: [] }, name, 'Holiday'))
      .toBe('Allocated $158.34 across 2 categories from Holiday.');
  });
  it('says the category had nothing spare, not that Unallocated ran out', () => {
    expect(fundMessage({ allocatedCents: 0, funded: [], leftShort: [{ categoryId: 'g', amountCents: 1000 }] }, name, 'Holiday'))
      .toBe('Nothing spare in Holiday to give. Still short: Gifts by $10.00.');
    expect(fundMessage({ allocatedCents: 0, funded: [], leftShort: [] }, name, 'Holiday')).toBe('Nothing was underfunded.');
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
  // Whether the need covers the loan's yearly repayments is the server's word (the preview's `coversLoan`): nothing is
  // compared here.
  const loan = { repaymentCents: 320000, frequency: 'monthly' as const };
  const bill = { kind: 'byDate' as const, active: true, priority: 'critical' as const, covers: true };
  it('says nothing when the server says the need covers the repayments, at Critical, whatever its schedule', () => {
    expect(loanNeedWarnings(bill, loan)).toEqual([]);
  });
  it('warns, in the loan’s own terms, when the server says the need asks for less over a year', () => {
    expect(loanNeedWarnings({ ...bill, covers: false }, loan)).toEqual(["Over a year this asks for less than the loan's repayments of $3,200.00 a month."]);
    expect(loanNeedWarnings({ ...bill, covers: false }, { repaymentCents: 100000, frequency: 'fortnightly' }))
      .toEqual(["Over a year this asks for less than the loan's repayments of $1,000.00 a fortnight."]);
    expect(loanNeedWarnings({ ...bill, covers: false }, { repaymentCents: 50000, frequency: 'weekly' }))
      .toEqual(["Over a year this asks for less than the loan's repayments of $500.00 a week."]);
  });
  it('warns when the priority is lowered', () =>
    expect(loanNeedWarnings({ ...bill, priority: 'flexible' }, loan)).toHaveLength(1));
  it('warns once when the need is removed, whatever the priority', () =>
    expect(loanNeedWarnings({ ...bill, kind: 'none', priority: 'flexible', covers: false }, loan)).toEqual(['Nothing will be set aside for this loan. Its repayment is $3,200.00.']));
  it('warns when the bill is inactive or swapped for a plain amount, and says too when the amount falls short', () => {
    expect(loanNeedWarnings({ ...bill, active: false, covers: false }, loan)).toEqual(["An inactive need asks for nothing. The loan's repayment is $3,200.00."]);
    expect(loanNeedWarnings({ ...bill, kind: 'monthly' }, loan)).toHaveLength(1);
    expect(loanNeedWarnings({ ...bill, kind: 'fortnightly' }, loan))
      .toEqual(["A weekly, fortnightly or monthly amount replaces the loan's repayment of $3,200.00, so its due dates are no longer tracked."]);
    expect(loanNeedWarnings({ ...bill, kind: 'weekly', covers: false }, loan)).toEqual([
      "A weekly, fortnightly or monthly amount replaces the loan's repayment of $3,200.00, so its due dates are no longer tracked.",
      "Over a year this asks for less than the loan's repayments of $3,200.00 a month.",
    ]);
  });
});

describe('fundingChoices', () => {
  const need = { kind: 'monthly' as const, amountCents: 40000, mode: 'topUp' as const, scheduledItemId: null };
  const funding = { toNeededCents: 40000, overfundedCents: 0, lastMonthAllocatedCents: 50000, lastMonthSpentCents: 60000, averageAllocatedCents: 40000, averageSpentCents: 30000, averageMonths: 3, toCoverShortfallCents: 40000, periodAddCents: 0, periodParts: [], planAddCents: 0, planParts: [], spareCents: 0, planFundCents: 0, returnableCents: 0 };
  it('has no Fund to Needed choice: the Now box funds the period on screen (SPEC 2.3)', () =>
    expect(Object.keys(fundingChoices(cat('g', { need, funding, figures: fig({ allocatedCents: 10000, availableCents: 10000 }) })))).toEqual(['shortfall', 'earlier', 'takeBack']));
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
  it('names the month in Trim, since the panel beside it also shows a Plan figure and the trim is to the month\'s Needed', () => {
    const { takeBack } = fundingChoices(cat('g', { need, funding: { ...funding, overfundedCents: 15000 }, figures: fig({ allocatedCents: 55000, availableCents: 20000 }) }));
    expect(takeBack.find((o) => o.key === 'trim')?.label).toBe("Trim back to this month's Needed");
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
  const funding = { toNeededCents: 4000, overfundedCents: 0, lastMonthAllocatedCents: null, lastMonthSpentCents: null, averageAllocatedCents: null, averageSpentCents: null, averageMonths: 0, toCoverShortfallCents: 4000, periodAddCents: 0, periodParts: [], planAddCents: 0, planParts: [], spareCents: 0, planFundCents: 0, returnableCents: 0 };
  it('offers no Needed choices for a category with no need', () => {
    const { takeBack } = fundingChoices(cat('g', { funding, figures: fig({ allocatedCents: 4000, availableCents: 4000 }) }));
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
