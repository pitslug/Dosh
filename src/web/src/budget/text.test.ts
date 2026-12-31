import { describe, expect, it } from 'vitest';
import { cadenceText, dueText, snoozeNote, whyText, type TextContext } from './text';
import type { Account, BudgetBill, BudgetCategory, Figures, ScheduledItem } from '../api/types';

const fig = (over: Partial<Figures> = {}): Figures => ({
  neededCents: 0, monthNeededCents: 0, planCents: 0, allocatedCents: 0, activityCents: 0, availableCents: 0, underfundedCents: 0,
  snoozedCents: 0, cashOverspentCents: 0, creditOverspentCents: 0, fundedWeeks: null, status: 'covered', ...over,
});
const cat = (over: Partial<BudgetCategory>): BudgetCategory => ({
  id: 'c', name: 'C', kind: 'normal', isHidden: false, priority: 'important', need: null, bill: null, figures: fig(), funding: null, items: [], ...over,
});
const bill = (over: Partial<BudgetBill> = {}): BudgetBill => ({
  scheduledItemId: 'si-rates', amountCents: 114000, nextDue: '2027-02-15', dueDate: '2027-02-15', dueCount: 1, targetCents: 114000, assignedCents: 76000, monthsLeft: 3, ...over,
});
const rates: ScheduledItem = {
  id: 'si-rates', budgetId: 'b1', kind: 'bill', name: 'Council rates', amountCents: 114000, categoryId: 'rates', startDate: '2026-08-15', isActive: true, mode: 'topUp', nextDue: '2027-02-15',
  schedule: { pattern: 'monthlyOnDay', anchor: '2027-02-15', everyN: 6, dayOfMonth: 15, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' },
};
const acct = (over: Partial<Account>): Account => ({
  id: 'a', budgetId: 'b1', name: 'A', group: 'cash', trackingKind: null, balanceCents: 0, clearedBalanceCents: 0, toApproveCents: 0, notClearedCents: 0, isClosed: false, hasTransactions: true,
  attentionCount: 0, paymentCategoryId: null, lastReconciledAt: null, loan: null, bankFeed: null, bankFeedStopped: false, owingTodayCents: null, ...over,
});
const ctx: TextContext = {
  mayEdit: true, month: '2026-12', weeksInMonth: 4, weekCountWeekday: 'friday', scheduled: new Map([[rates.id, rates]]),
  accounts: [
    acct({ id: 'mortgage', name: 'Home loan', group: 'loan', balanceCents: -41230000, paymentCategoryId: 'homeloan',
      loan: { rateBasisPoints: 550, repaymentCents: 320000, frequency: 'monthly', nextDue: '2026-12-21', offsetAccountId: null } }),
    acct({ id: 'card', name: 'Credit card', group: 'credit', paymentCategoryId: 'cardpay' }),
  ],
};

describe('cadenceText', () => {
  it('says what a savings category puts away, or that it is savings (SPEC 4.46)', () => {
    const need = (kind: 'weekly' | 'fortnightly' | 'monthly') => ({ kind, amountCents: 30000, mode: 'setAside' as const, scheduledItemId: null });
    expect(cadenceText(cat({ priority: 'savings', need: need('monthly') }), { ...ctx, savings: true })).toBe('Saving $300 a month');
    expect(cadenceText(cat({ priority: 'criticalSavings', need: need('monthly') }), { ...ctx, savings: true })).toBe('Saving $300 a month');
    expect(cadenceText(cat({ priority: 'savings', need: need('fortnightly') }), { ...ctx, savings: true })).toBe('Saving $300 a fortnight');
    expect(cadenceText(cat({ priority: 'savings', need: need('weekly') }), { ...ctx, savings: true })).toBe('Saving $300 a week');
    expect(cadenceText(cat({ priority: 'savings', need: null }), { ...ctx, savings: true })).toBe('Savings');
    // The Android app does not ask for it, and says what it always has.
    expect(cadenceText(cat({ priority: 'savings', need: need('monthly') }), ctx)).toBe('$300 a month');
  });

  it('words each kind of need', () => {
    expect(cadenceText(cat({ need: { kind: 'weekly', amountCents: 40000, mode: 'topUp', scheduledItemId: null } }), ctx)).toBe('$400 a week');
    expect(cadenceText(cat({ need: { kind: 'monthly', amountCents: 15000, mode: 'topUp', scheduledItemId: null } }), ctx)).toBe('$150 a month');
    expect(cadenceText(cat({ need: { kind: 'fortnightly', amountCents: 40000, mode: 'topUp', scheduledItemId: null } }), ctx)).toBe('$400 a fortnight');
    expect(cadenceText(cat({ need: { kind: 'bill', amountCents: 114000, mode: 'topUp', scheduledItemId: 'si-rates' } }), ctx)).toBe('$1,140.00 every 6 months');
    // The owner never sees the word "bill" (SPEC 4.15).
    expect(cadenceText(cat({ need: { kind: 'bill', amountCents: 114000, mode: 'topUp', scheduledItemId: 'gone' } }), ctx)).toBe('$1,140.00 by a date');
    expect(cadenceText(cat({ items: [cat({}), cat({}), cat({})] }), ctx)).toBe('3 line items');
    expect(cadenceText(cat({ kind: 'cardPayment' }), ctx)).toBe('Fills from card spending');
  });
  it('gives the viewed month\'s due date from the server\'s bill fields', () => {
    expect(dueText(cat({ bill: bill({ dueDate: '2027-01-19', nextDue: '2026-12-15' }) }))).toBe('Due 19 January');
    expect(dueText(cat({ bill: bill({ dueDate: null }) }))).toBe('');
    expect(dueText(cat({}))).toBe('');
  });

  it('says what a snooze leaves as it is: a date still to come, more to ask later, and never a date that has passed', () => {
    const note = (over: Partial<BudgetBill>, month = '2026-12') => snoozeNote(cat({ bill: bill(over) }), month);
    expect(note({ dueDate: '2026-12-19', nextDue: '2026-12-19' })).toBe('It is still due 19 December.');
    expect(note({ dueDate: '2027-01-19', nextDue: '2026-12-19' }, '2027-01')).toBe('It is still due 19 January.');
    expect(note({ dueDate: '2026-12-05', nextDue: '2027-01-05' })).toBe('');
    expect(note({ dueDate: '2026-12-05', nextDue: null })).toBe('');
    expect(note({ dueDate: '2027-02-15', nextDue: '2027-02-15' })).toBe('The months left will ask for more.');
    expect(note({ dueDate: null })).toBe('');
    expect(snoozeNote(cat({}), '2026-12')).toBe('');
  });
});

describe('whyText', () => {
  it('explains a weekly need in one line: the amount times the weeks, the month figure the server’s', () => {
    expect(whyText(cat({ need: { kind: 'weekly', amountCents: 40000, mode: 'topUp', scheduledItemId: null, monthFigureCents: 160000 } }), ctx, 160000))
      .toBe('$400 a week × 4 Fridays = $1,600.');
  });
  it('explains a fortnightly need as half its amount for each week, with the server’s rounded figure', () => {
    expect(whyText(cat({ need: { kind: 'fortnightly', amountCents: 40000, mode: 'topUp', scheduledItemId: null, monthFigureCents: 80000 } }), ctx, 70000))
      .toBe('Half of $400 a fortnight × 4 Fridays = $800. $100.00 was left over, so it needs $700.00.');
    // A half cent is rounded up by the server; the sentence says its figure.
    expect(whyText(cat({ need: { kind: 'fortnightly', amountCents: 1, mode: 'setAside', scheduledItemId: null, monthFigureCents: 2 } }), ctx, 2))
      .toBe('Half of $0.01 a fortnight × 4 Fridays = $0.02.');
  });
  it('works out no figure itself: the month figure and the left-over come from the server’s numbers alone', () => {
    // A figure the client's own multiplication would never give: the sentence says the server's.
    expect(whyText(cat({ need: { kind: 'weekly', amountCents: 40000, mode: 'topUp', scheduledItemId: null, monthFigureCents: 123456 } }), ctx, 123456))
      .toBe('$400 a week × 4 Fridays = $1,234.56.');
    expect(whyText(cat({ need: { kind: 'fortnightly', amountCents: 40000, mode: 'topUp', scheduledItemId: null, monthFigureCents: 77777 } }), ctx, 77777))
      .toBe('Half of $400 a fortnight × 4 Fridays = $777.77.');
  });
  it('says no figure, never $0, when the read sends no month figure', () => {
    expect(whyText(cat({ need: { kind: 'weekly', amountCents: 40000, mode: 'topUp', scheduledItemId: null } }), ctx, 150000))
      .toBe('$400 a week × 4 Fridays.');
    expect(whyText(cat({ need: { kind: 'fortnightly', amountCents: 40000, mode: 'topUp', scheduledItemId: null, monthFigureCents: null } }), ctx, 70000))
      .toBe('Half of $400 a fortnight × 4 Fridays.');
    expect(whyText(cat({ need: { kind: 'monthly', amountCents: 15000, mode: 'topUp', scheduledItemId: null } }), ctx, 15000)).toBe('$150 every month.');
  });
  it('says how much was left over when topping up, from the server figures', () => {
    expect(whyText(cat({ need: { kind: 'weekly', amountCents: 40000, mode: 'topUp', scheduledItemId: null, monthFigureCents: 160000 } }), ctx, 150000))
      .toBe('$400 a week × 4 Fridays = $1,600. $100.00 was left over, so it needs $1,500.00.');
    expect(whyText(cat({ need: { kind: 'monthly', amountCents: 15000, mode: 'topUp', scheduledItemId: null, monthFigureCents: 15000 } }), ctx, 0))
      .toBe('$150 every month. Enough was left over, so it needs nothing more.');
  });
  it('says nothing more for a set-aside amount', () => {
    expect(whyText(cat({ need: { kind: 'monthly', amountCents: 15000, mode: 'setAside', scheduledItemId: null, monthFigureCents: 15000 } }), ctx, 15000))
      .toBe('$150 every month.');
  });
  it('says what has been counted towards a need by a date, only from the server fields', () => {
    const need = { kind: 'bill' as const, amountCents: 42000, mode: 'topUp' as const, scheduledItemId: 'si-power' };
    // The figures and balance are ignored on purpose: the sentence is the server's assigned and target, never worked out.
    const c = cat({ need, figures: fig({ availableCents: -99999 }), bill: bill({ dueDate: '2027-01-19', targetCents: 42000, assignedCents: 28000, monthsLeft: 2 }) });
    expect(whyText(c, ctx, 12345)).toBe('$280.00 of $420.00 counted towards 19 January; 2 months left, this one included.');
    const january = cat({ need, bill: bill({ dueDate: '2027-01-19', targetCents: 42000, assignedCents: 42000, monthsLeft: 1 }) });
    expect(whyText(january, ctx, 0)).toBe('$420.00 of $420.00 counted towards 19 January; 1 month left, this one included.');
  });
  it('counts the dates when a need falls due more than once in its month', () => {
    const c = cat({ need: { kind: 'bill', amountCents: 150000, mode: 'topUp', scheduledItemId: 'si-rent' },
      bill: bill({ dueDate: '2026-12-18', dueCount: 2, targetCents: 300000, assignedCents: 300000, monthsLeft: 1 }) });
    expect(whyText(c, ctx, 300000)).toBe('$3,000.00 of $3,000.00 counted towards 2 dates in December; 1 month left, this one included.');
  });
  it('says a need by a date is not active, and when a month is before its first cycle', () => {
    const need = { kind: 'bill' as const, amountCents: 6500, mode: 'topUp' as const, scheduledItemId: 'none' };
    expect(whyText(cat({ need, bill: bill({ nextDue: null }) }), ctx, 0)).toBe('Not active.');
    expect(whyText(cat({ need, bill: bill({ dueDate: null, dueCount: null, targetCents: null, assignedCents: null, monthsLeft: null }) }), ctx, 0))
      .toBe('Nothing is asked for in December: its first cycle has not begun.');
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
    expect(whyText(cat({ items: [cat({}), cat({})] }), ctx, 0)).toBe('Total of its line items. Allocate to them, not here.');
  });
  it('says nothing for a category with no need, since the panel already says No need set', () => {
    expect(whyText(cat({ need: null }), ctx, 0)).toBe('');
  });
});

describe('a need with cents', () => {
  const need = (kind: 'weekly' | 'fortnightly' | 'monthly', amountCents: number, monthFigureCents?: number) =>
    cat({ need: { kind, amountCents, mode: 'topUp', scheduledItemId: null, monthFigureCents: monthFigureCents ?? null } });

  it('shows them under the name: $25.20 a week is never shortened to $25 (owner, 3 December 2026)', () => {
    expect(cadenceText(need('weekly', 2520), ctx)).toBe('$25.20 a week');
    expect(cadenceText(need('fortnightly', 5099), ctx)).toBe('$50.99 a fortnight');
    expect(cadenceText(need('monthly', 12605), ctx)).toBe('$126.05 a month');
  });

  it('keeps a whole amount short', () => {
    expect(cadenceText(need('fortnightly', 20000), ctx)).toBe('$200 a fortnight');
    expect(cadenceText(need('monthly', 12600), ctx)).toBe('$126 a month');
  });

  it('shows them in the explanation too, each figure on its own: $25.20 a week over 5 weeks is $126', () => {
    expect(whyText(need('weekly', 2520, 12600), { ...ctx, weeksInMonth: 5 }, 12600)).toBe('$25.20 a week × 5 Fridays = $126.');
    expect(whyText(need('weekly', 2515, 10060), ctx, 10060)).toBe('$25.15 a week × 4 Fridays = $100.60.');
    expect(whyText(need('monthly', 12605, 12605), ctx, 12605)).toBe('$126.05 every month.');
  });
});
