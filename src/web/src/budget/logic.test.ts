import { describe, expect, it } from 'vitest';
import {
  aboutDollars, canAllocate, emptyReason, fundingChoices, fundMessage, groupHideAsk, groupHideWords, hiddenEntries, hiddenList, hideAsk, hideReturnedWords, hideWords, leaves, loanNeedWarnings, nextPay, scheduleText, shareOfPay, splitRepayment,
  uncategorisedSpend, visibleGroups,
} from './logic';
import type { BudgetCategory, BudgetGroup, Figures, Funding, ScheduledItem } from '../api/types';
import { HIDE_TEXT } from '../labels';

const fig = (over: Partial<Figures> = {}): Figures => ({
  neededCents: 0, monthNeededCents: 0, planCents: 0, allocatedCents: 0, activityCents: 0, availableCents: 0, underfundedCents: 0,
  snoozedCents: 0, cashOverspentCents: 0, creditOverspentCents: 0, fundedWeeks: null, status: 'covered', ...over,
});
const cat = (id: string, over: Partial<BudgetCategory> = {}): BudgetCategory => ({
  id, name: id, kind: 'normal', isHidden: false, priority: 'important', need: null, bill: null, figures: fig(), funding: null, items: [], ...over,
});
const group = (id: string, categories: BudgetCategory[], over: Partial<BudgetGroup> = {}): BudgetGroup => ({
  id, name: id, totals: fig(), categories, systemKind: null, returnOnHideCents: 0, laterAllocatedCents: 0, hasLaterAllocations: false, ...over,
});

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
  // Owner, 4 December 2026: no safety net. A hidden category has no row whatever its month holds.
  it('drops a hidden leaf, line item or category whose month is not zero all the same', () => {
    const shown = visibleGroups([group('g', [
      cat('old', { isHidden: true, figures: fig({ availableCents: 5, activityCents: -5, allocatedCents: 10 }) }),
      cat('utilities', { items: [cat('power'), cat('gas', { isHidden: true, figures: fig({ activityCents: -100 }) })] }),
      cat('older', { isHidden: true, items: [cat('z', { figures: fig({ availableCents: -50 }) })] }),
    ])]);
    expect(shown[0]?.categories.map((c) => c.id)).toEqual(['utilities']);
    expect(leaves(shown).map((c) => c.id)).toEqual(['power']);
  });
  it('a budget whose only categories are hidden is empty, whatever they hold', () => {
    expect(emptyReason([group('g', [cat('old', { isHidden: true, figures: fig({ availableCents: 1 }) })])])).toBe('allHidden');
  });
});

describe('hiddenList', () => {
  const groups = [
    group('Bills', [
      cat('utilities', { name: 'Utilities', items: [cat('power', { name: 'Power' }), cat('gas', { name: 'Bottled gas', isHidden: true })] }),
      cat('phone', { name: 'Old phone plan', isHidden: true }),
    ]),
    group('Living', [cat('groceries', { name: 'Groceries' })]),
    group('Later', [cat('concert', { name: 'Concert tickets', isHidden: true, figures: fig({ availableCents: 4000 }) }),
      cat('car', { name: 'Car', isHidden: true, items: [cat('tyres', { name: 'Tyres' })], figures: fig({ availableCents: -700 }) })]),
  ];
  it('lists hidden categories under the group each came from, and a shown category\'s hidden line items under its name', () => {
    expect(hiddenList(groups).map((g) => [g.name, g.rows.map((r) => (r.kind === 'entry' ? r.entry.name : `${r.name}: ${r.items.map((i) => i.name).join(', ')}`))])).toEqual([
      ['Bills', ['Utilities: Bottled gas', 'Old phone plan']],
      ['Later', ['Concert tickets', 'Car']],
    ]);
  });
  it('carries each entry\'s Available as the server gave it, a hidden category holding line items as one entry', () => {
    expect(hiddenEntries(groups).map((e) => [e.name, e.availableCents])).toEqual([['Bottled gas', 0], ['Old phone plan', 0], ['Concert tickets', 4000], ['Car', -700]]);
  });
  it('is empty when nothing is hidden', () => expect(hiddenList([group('g', [cat('a')])])).toEqual([]));
});

describe('hideAsk', () => {
  const holding = (available: number, later: number, hasLater = later !== 0) =>
    cat('a', { figures: fig({ availableCents: available }), funding: { laterAllocatedCents: later, hasLaterAllocations: hasLater } as Funding });
  it('hides at once a category whose Available is zero with nothing allocated later, whatever else its month holds', () => {
    expect(hideAsk(cat('a', { figures: fig({ allocatedCents: 500, activityCents: -500 }) }), false)).toEqual({ kind: 'now' });
    expect(hideAsk(holding(0, 0), false)).toEqual({ kind: 'now' });
  });
  // Owner, 4 December 2026: the whole Available and every later allocation go back; the figures are the server's.
  it('asks to return everything a category holds this month', () => {
    expect(hideAsk(holding(1234, 0), false)).toEqual({ kind: 'return', cents: 1234, laterCents: 0, hasLater: false });
  });
  it('asks when only later months hold allocations, and only that clause is true', () => {
    expect(hideAsk(holding(0, 60000), false)).toEqual({ kind: 'return', cents: 0, laterCents: 60000, hasLater: true });
  });
  it('asks when later allocations add up to zero: any later allocation counts, judged per row', () => {
    expect(hideAsk(holding(0, 0, true), false)).toEqual({ kind: 'return', cents: 0, laterCents: 0, hasLater: true });
    expect(hideWords('Holiday', { kind: 'return', cents: 0, laterCents: 0, hasLater: true }).later)
      .toBe('It has allocations in later months; they are cleared too.');
  });
  it('words later allocations below zero as money taken from Unallocated, in the question and the toast', () => {
    expect(hideWords('Holiday', { kind: 'return', cents: 1234, laterCents: -500, hasLater: true }).later)
      .toBe('Its later months take $5.00 from Unallocated when cleared.');
    expect(hideReturnedWords(1234, -500)).toBe('Returned $12.34 to Unallocated; clearing later months took $5.00 from it. ');
    expect(hideReturnedWords(0, -500)).toBe('Clearing later months took $5.00 from Unallocated. ');
  });
  it('words the question from the server\'s figures, the later sentence only when later months hold allocations', () => {
    expect(hideWords('Holiday', { kind: 'return', cents: 23000, laterCents: 60000, hasLater: true }))
      .toEqual({ main: 'Holiday holds $230.00.', later: "Later months' $600.00 goes back to Unallocated too." });
    expect(hideWords('Groceries', { kind: 'return', cents: 1234, laterCents: 0, hasLater: false })).toEqual({ main: 'Groceries holds $12.34.', later: null });
    expect(hideWords('Holiday', { kind: 'return', cents: 0, laterCents: 500, hasLater: true }).main).toBe('Holiday holds nothing this month.');
    expect(HIDE_TEXT.go).toBe('Return to Unallocated, then hide');
  });
  it('says what the answer returned, and nothing when it returned nothing', () => {
    expect(hideReturnedWords(23000, 60000)).toBe('Returned $230.00 and $600.00 from later months to Unallocated. ');
    expect(hideReturnedWords(1234, 0)).toBe('Returned $12.34 to Unallocated. ');
    expect(hideReturnedWords(0, 0)).toBe('');
  });
  it('asks to cover an overspent category first, whatever is allocated later', () => {
    expect(hideAsk(cat('a', { figures: fig({ availableCents: -4550 }), funding: { laterAllocatedCents: 900 } as Funding }), false)).toEqual({ kind: 'overspent', cents: 4550 });
  });
  it('judges a category holding line items by its line items, not their sum', () => {
    const items = [cat('x', { figures: fig({ availableCents: 500 }) }), cat('y', { figures: fig({ availableCents: -500 }) })];
    expect(hideAsk(cat('p', { items, figures: fig() }), false)).toEqual({ kind: 'items' });
    expect(hideAsk(cat('p', { items: [cat('x'), cat('y', { figures: fig({ activityCents: -5 }) })] }), false)).toEqual({ kind: 'now' });
  });
  it('counts a line item with only a later allocation as holding money', () => {
    const later = cat('y', { funding: { laterAllocatedCents: 100, hasLaterAllocations: true } as Funding });
    expect(hideAsk(cat('p', { items: [cat('x'), later] }), false)).toEqual({ kind: 'items' });
    // Later allocations that add up to zero are still allocations: judged per row, never by the sum.
    const netZero = cat('y', { funding: { laterAllocatedCents: 0, hasLaterAllocations: true } as Funding });
    expect(hideAsk(cat('p', { items: [cat('x'), netZero] }), false)).toEqual({ kind: 'items' });
  });
  it('names a hidden line item with only later allocations, saying how to clear them', () => {
    const hid = cat('garden', { name: 'Garden', isHidden: true, funding: { laterAllocatedCents: 0, hasLaterAllocations: true } as Funding });
    const ask = hideAsk(cat('house', { name: 'House', items: [cat('x'), hid] }), false);
    expect(ask).toEqual({ kind: 'hiddenItem', name: 'Garden', cents: 0 });
    expect(hideWords('House', ask as Exclude<typeof ask, { kind: 'now' }>).main)
      .toBe('Garden, a hidden line item of House, has allocations in later months. Show it and hide it again to clear them.');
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
  const funding = { toNeededCents: 40000, overfundedCents: 0, lastMonthAllocatedCents: 50000, lastMonthSpentCents: 60000, averageAllocatedCents: 40000, averageSpentCents: 30000, averageMonths: 3, toCoverShortfallCents: 40000, periodAddCents: 0, periodParts: [], planAddCents: 0, planParts: [], spareCents: 0, planFundCents: 0, laterAllocatedCents: 0, hasLaterAllocations: false, restCents: null, restToCents: null, trimToCents: 10000, takeBackCents: 0, takeBackToCents: 10000 };
  it('has no Fund to Needed choice: the Now box funds the period on screen (SPEC 2.3)', () =>
    expect(Object.keys(fundingChoices(cat('g', { need, funding, figures: fig({ allocatedCents: 10000, availableCents: 10000 }) })))).toEqual(['shortfall', 'earlier', 'takeBack']));
  it('copies earlier months as the new allocation', () => {
    const { earlier } = fundingChoices(cat('g', { need, funding, figures: fig({ allocatedCents: 10000 }) }));
    expect(earlier.map((o) => [o.key, o.setTo])).toEqual([['lastAllocated', 50000], ['lastSpent', 60000], ['averageAllocated', 40000], ['averageSpent', 30000]]);
  });
  it('leaves out earlier-month choices when there is no earlier month', () =>
    expect(fundingChoices(cat('g', { need, funding: { ...funding, lastMonthAllocatedCents: null, lastMonthSpentCents: null, averageAllocatedCents: null, averageSpentCents: null, averageMonths: 0 } })).earlier).toEqual([]));
  it('takes money back: the part over Needed, what is left, or all of it, each to the allocation the server gave', () => {
    const { takeBack } = fundingChoices(cat('g', { need, funding: { ...funding, overfundedCents: 15000, trimToCents: 40000, takeBackCents: 20000, takeBackToCents: 35000 }, figures: fig({ allocatedCents: 55000, availableCents: 20000 }) }));
    expect(takeBack.map((o) => [o.key, o.showCents, o.setTo, o.enabled])).toEqual([['trim', 15000, 40000, true], ['left', 20000, 35000, true], ['clear', 55000, 0, true]]);
  });
  it("works nothing out for Trim or Take back: the targets are the server's own even when the figures on screen would say otherwise", () => {
    // Figures from a read that has since moved on: subtracting them would give 40000 and 35000; the server's targets win.
    const { takeBack } = fundingChoices(cat('g', { need, funding: { ...funding, overfundedCents: 12345, trimToCents: 42655, takeBackCents: 777, takeBackToCents: 54223 }, figures: fig({ allocatedCents: 55000, availableCents: 20000 }) }));
    expect(takeBack.map((o) => [o.key, o.showCents, o.setTo])).toEqual([['trim', 12345, 42655], ['left', 777, 54223], ['clear', 55000, 0]]);
  });
  it('offers no Trim when the server has nothing to trim back to (no need)', () => {
    const { takeBack } = fundingChoices(cat('g', { need, funding: { ...funding, trimToCents: null }, figures: fig({ allocatedCents: 55000, availableCents: 20000 }) }));
    expect(takeBack.map((o) => o.key)).toEqual(['left', 'clear']);
  });
  it('names the month in Trim, since the panel beside it also shows a Plan figure and the trim is to the month\'s Needed', () => {
    const { takeBack } = fundingChoices(cat('g', { need, funding: { ...funding, overfundedCents: 15000, trimToCents: 40000 }, figures: fig({ allocatedCents: 55000, availableCents: 20000 }) }));
    expect(takeBack.find((o) => o.key === 'trim')?.label).toBe('Trim to Needed');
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
    const { takeBack } = fundingChoices(cat('g', { need, funding: { ...funding, trimToCents: 0, takeBackCents: 0, takeBackToCents: 0 }, figures: fig({ allocatedCents: 0, availableCents: -500 }) }));
    expect(takeBack.every((o) => !o.enabled)).toBe(true);
  });
});

describe('fundingChoices without a need or with money carried in', () => {
  const funding = { toNeededCents: 4000, overfundedCents: 0, lastMonthAllocatedCents: null, lastMonthSpentCents: null, averageAllocatedCents: null, averageSpentCents: null, averageMonths: 0, toCoverShortfallCents: 4000, periodAddCents: 0, periodParts: [], planAddCents: 0, planParts: [], spareCents: 0, planFundCents: 0, laterAllocatedCents: 0, hasLaterAllocations: false, restCents: null, restToCents: null, trimToCents: null, takeBackCents: 4000, takeBackToCents: 0 };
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

describe('a whole group on the budget page (owner, 4 December 2026)', () => {
  it('leaves out a group whose categories are all hidden and keeps one with no categories at all', () => {
    const shown = visibleGroups([
      group('gone', [cat('a', { isHidden: true }), cat('b', { isHidden: true })]),
      group('empty', []),
      group('kept', [cat('c'), cat('d', { isHidden: true })]),
    ]);
    expect(shown.map((g) => [g.id, g.categories.map((c) => c.id)])).toEqual([['empty', []], ['kept', ['c']]]);
  });

  it('asks a group\'s Hide from the server\'s figures: overspent shown leaves named first, then money to return, else at once', () => {
    const over = group('g', [cat('Paint', { figures: fig({ availableCents: -100 }) }), cat('Clay', { figures: fig({ availableCents: -250 }) }),
      cat('Wool', { isHidden: true, figures: fig({ availableCents: -900 }) })], { returnOnHideCents: 0 });
    const ask = groupHideAsk(over);
    expect(ask).toEqual({ kind: 'overspent', categories: [{ name: 'Paint', cents: 100 }, { name: 'Clay', cents: 250 }] });
    if (ask.kind === 'now') throw new Error('expected a question');
    expect(groupHideWords('Hobbies', ask).main).toBe('Paint and Clay are overspent. Cover them first.');
    const one = groupHideAsk(group('g', [cat('Paint', { figures: fig({ availableCents: -100 }) })]));
    if (one.kind === 'now') throw new Error('expected a question');
    expect(groupHideWords('Hobbies', one).main).toBe('Paint is overspent by $1.00. Cover it first.');

    const money = groupHideAsk(group('g', [cat('Paint')], { returnOnHideCents: 4500, laterAllocatedCents: 1000, hasLaterAllocations: true }));
    expect(money).toEqual({ kind: 'return', cents: 4500, laterCents: 1000, hasLater: true });
    if (money.kind === 'now') throw new Error('expected a question');
    expect(groupHideWords('Hobbies', money)).toEqual({ main: 'Hobbies holds $45.00.', later: HIDE_TEXT.later('$10.00') });
    expect(groupHideAsk(group('g', [cat('Paint')]))).toEqual({ kind: 'now' });
    // A payment category's money is the server's to judge, as for one category.
    expect(groupHideAsk(group('g', [cat('Card', { kind: 'cardPayment', figures: fig({ availableCents: -500 }) })]))).toEqual({ kind: 'now' });
  });
});