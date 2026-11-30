import { describe, expect, it } from 'vitest';
import { cadenceText, dueText, whyText, type TextContext } from './text';
import type { Account, BudgetCategory, Figures, ScheduledItem } from '../api/types';

const fig = (over: Partial<Figures> = {}): Figures => ({
  neededCents: 0, monthNeededCents: 0, planCents: 0, allocatedCents: 0, activityCents: 0, availableCents: 0, underfundedCents: 0,
  cashOverspentCents: 0, creditOverspentCents: 0, fundedWeeks: null, status: 'covered', ...over,
});
const cat = (over: Partial<BudgetCategory>): BudgetCategory => ({
  id: 'c', name: 'C', kind: 'normal', isHidden: false, priority: 'important', need: null, dueDate: null, bill: null, figures: fig(), funding: null, items: [], ...over,
});
const rates: ScheduledItem = {
  id: 'si-rates', budgetId: 'b1', kind: 'bill', name: 'Council rates', amountCents: 114000, categoryId: 'rates', accountId: null, startDate: '2026-08-15', isActive: true, nextDue: '2027-02-15',
  schedule: { pattern: 'monthlyOnDay', anchor: '2027-02-15', everyN: 6, dayOfMonth: 15, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' },
};
const acct = (over: Partial<Account>): Account => ({
  id: 'a', budgetId: 'b1', name: 'A', group: 'cash', trackingKind: null, balanceCents: 0, clearedBalanceCents: 0, isClosed: false, hasTransactions: true,
  attentionCount: 0, paymentCategoryId: null, lastReconciledAt: null, loan: null, ...over,
});
const ctx: TextContext = {
  month: '2026-12', weeksInMonth: 4, weekCountWeekday: 'friday', scheduled: new Map([[rates.id, rates]]),
  accounts: [
    acct({ id: 'mortgage', name: 'Home loan', group: 'loan', balanceCents: -41230000, paymentCategoryId: 'homeloan',
      loan: { rateBasisPoints: 550, repaymentCents: 320000, frequency: 'monthly', nextDue: '2026-12-21', offsetAccountId: null } }),
    acct({ id: 'card', name: 'Credit card', group: 'credit', paymentCategoryId: 'cardpay' }),
  ],
};

describe('cadenceText', () => {
  it('words each kind of need', () => {
    expect(cadenceText(cat({ need: { kind: 'weekly', amountCents: 40000, mode: 'topUp', scheduledItemId: null } }), ctx)).toBe('$400 a week');
    expect(cadenceText(cat({ need: { kind: 'monthly', amountCents: 15000, mode: 'topUp', scheduledItemId: null } }), ctx)).toBe('$150 a month');
    expect(cadenceText(cat({ need: { kind: 'bill', amountCents: 114000, mode: null, scheduledItemId: 'si-rates' } }), ctx)).toBe('$1,140.00 every 6 months');
    expect(cadenceText(cat({ items: [cat({}), cat({}), cat({})] }), ctx)).toBe('3 line items');
    expect(cadenceText(cat({ kind: 'cardPayment' }), ctx)).toBe('Fills from card spending');
  });
  it('gives the due date', () => {
    expect(dueText(cat({ dueDate: '2026-12-22' }))).toBe('Due Tue, 22 Dec');
    expect(dueText(cat({}))).toBe('');
  });
});

describe('whyText', () => {
  it('explains a weekly need with this month and next month', () => {
    expect(whyText(cat({ need: { kind: 'weekly', amountCents: 40000, mode: 'topUp', scheduledItemId: null } }), ctx, 160000))
      .toBe('$400 a week × 4 Fridays in December = $1,600. Money left over from last month counts towards it. January has 5 Fridays, so its weekly figure will be $2,000.');
  });
  it('says how much was left over when topping up, from the server figures', () => {
    expect(whyText(cat({ need: { kind: 'weekly', amountCents: 40000, mode: 'topUp', scheduledItemId: null } }), ctx, 150000))
      .toBe('$400 a week × 4 Fridays in December = $1,600. $100.00 was left over, so $1,500.00 tops it up. January has 5 Fridays, so its weekly figure will be $2,000.');
    expect(whyText(cat({ need: { kind: 'monthly', amountCents: 15000, mode: 'topUp', scheduledItemId: null } }), ctx, 0))
      .toBe('$150 every month. Enough was left over from last month, so it needs nothing more.');
  });
  it('says a set-aside amount is added in full', () => {
    expect(whyText(cat({ need: { kind: 'monthly', amountCents: 15000, mode: 'setAside', scheduledItemId: null } }), ctx, 15000))
      .toBe('$150 every month. All of it is set aside again, whatever was left over.');
  });
  it('explains a bill that falls months away', () => {
    const c = cat({ need: { kind: 'bill', amountCents: 114000, mode: null, scheduledItemId: 'si-rates' }, dueDate: '2027-02-15', figures: fig({ availableCents: 76000 }) });
    expect(whyText(c, ctx, 19000)).toBe('$1,140.00 is due 15 February 2027. $760.00 is already set aside, so $190.00 a month gets it there on time.');
  });
  it('explains an overdue monthly bill from the server figures', () => {
    const c = cat({ need: { kind: 'bill', amountCents: 6500, mode: null, scheduledItemId: 'none' }, bill: { scheduledItemId: 'none', amountCents: 6500, nextDue: '2026-11-14', paidThrough: null } });
    expect(whyText(c, ctx, 13000)).toBe('$65.00 was due 14 November 2026 and has not been paid, so December needs $130.00.');
  });
  it('explains a loan payment category from its account', () => {
    expect(whyText(cat({ id: 'homeloan', kind: 'loanPayment' }), ctx, 320000))
      .toBe('Owned by the Home loan account. Splits into about $1,890 interest and $1,310 principal at 5.5%.');
  });
  it('explains a card payment category', () => {
    expect(whyText(cat({ id: 'cardpay', kind: 'cardPayment' }), ctx, 0))
      .toBe('Owned by the Credit card account. Fills itself when you spend on the card from a funded category.');
  });
  it('explains a parent', () => {
    expect(whyText(cat({ items: [cat({}), cat({})] }), ctx, 0)).toBe('Adds up its 2 line items. Money is allocated to the line items, not here.');
  });
});
