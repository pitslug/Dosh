import { describe, expect, it } from 'vitest';
import { categoryOnly, categoryText, fieldAtColumn, splitOff, takesCategory, isTodo, lineFieldAtColumn, matchesSearch, orderRegister, payeeText, rangeBetween, reconciledReached, bulkCategorySkip, takesBulkCategory, takesBulkIncome, tickCheck } from './logic';
import type { Account, Transaction } from '../api/types';

const tx = (over: Partial<Transaction>): Transaction => ({
  id: 'x', budgetId: 'b1', accountId: 'a', date: '2026-12-01', amountCents: -100, payeeId: null, payeeName: 'Shop', categoryId: 'groceries', categoryName: 'Groceries',
  memo: '', state: 'uncleared', needsApproval: false, needsAttention: false, needsCategory: false, countsToCategorise: false, countsForAttention: false, tickGivesCategory: false, loneLeg: false, proposedMatch: false, matchRole: null, isIncome: false, isStartingBalance: false, transferAccountId: null, splits: [], runningBalanceCents: 0,
  undoStepId: null, transferCategory: null, ...over,
});
const names = (id: string) => ({ bills: 'Bills account', loan: 'Home loan', card: 'Credit card', a: 'Everyday', other: 'Other card', home: 'Home' }[id]);
const groups = (id: string) => ({ bills: 'cash', a: 'cash', loan: 'loan', card: 'credit', other: 'credit', home: 'tracking' } as const)[id];

describe('isTodo and tickCheck read the flags the server sends', () => {
  it('cannot tick a transaction the server says needs a category, even a transfer', () => {
    expect(tickCheck(tx({ categoryId: null, categoryName: null, needsCategory: true, needsAttention: true }))).toBe('needsCategory');
    expect(tickCheck(tx({ categoryId: null, transferAccountId: 'mortgage', needsCategory: true, needsAttention: true }))).toBe('needsCategory');
  });
  it('works out no category rule of its own: a row with no category the server does not flag can be ticked', () => {
    expect(tickCheck(tx({ categoryId: null, categoryName: null }))).toBe('ok');
    expect(isTodo(tx({ categoryId: null, categoryName: null }))).toBe(false);
  });
  it('can untick a cleared row even without a category', () => {
    expect(tickCheck(tx({ categoryId: null, state: 'cleared', needsCategory: true, needsAttention: true }))).toBe('ok');
  });
  it('can tick a loan payment waiting for a category when the server says the tick gives it one (review A2)', () => {
    expect(tickCheck(tx({ categoryId: null, transferAccountId: 'loan', needsCategory: true, needsAttention: true, tickGivesCategory: true }))).toBe('ok');
    expect(tickCheck(tx({ categoryId: null, transferAccountId: 'loan', needsCategory: true, needsAttention: true, tickGivesCategory: false }))).toBe('needsCategory');
  });
  it('cannot change a reconciled row', () => {
    expect(tickCheck(tx({ state: 'reconciled' }))).toBe('reconciled');
  });
  it('a row is on the to-do list exactly when the server counts it as waiting', () => {
    expect(isTodo(tx({ needsApproval: true, needsAttention: true, countsForAttention: true }))).toBe(true);
    expect(isTodo(tx({ categoryId: null, transferAccountId: 'mortgage', needsCategory: true, needsAttention: true, countsForAttention: true }))).toBe(true);
    // A loan leg asks for the category but is counted on its cash leg (owner, 3 December 2026).
    expect(isTodo(tx({ categoryId: null, transferAccountId: 'everyday', needsCategory: true, needsAttention: true, countsForAttention: false }))).toBe(false);
    expect(isTodo(tx({}))).toBe(false);
  });
});

describe('orderRegister', () => {
  const rows = [
    tx({ id: 'open', date: '2026-11-01', amountCents: 10000, state: 'reconciled' }),
    tx({ id: 'c1', date: '2026-12-02', amountCents: -1000, state: 'cleared' }),
    tx({ id: 'u-old', date: '2026-11-20', amountCents: -500, state: 'uncleared' }),
    tx({ id: 'c2', date: '2026-12-05', amountCents: -2000, state: 'cleared' }),
    tx({ id: 'u-new', date: '2026-12-08', amountCents: -300, state: 'uncleared' }),
  ];
  const ordered = orderRegister(rows);
  it('puts uncleared rows above settled ones whatever their date, newest first', () => {
    expect(ordered.map((t) => t.id)).toEqual(['u-new', 'u-old', 'c2', 'c1', 'open']);
  });
  it('runs the total from the bottom up, so the top settled row is the cleared balance and the top row the balance', () => {
    expect(ordered.map((t) => t.runningBalanceCents)).toEqual([6200, 6500, 7000, 9000, 10000]);
  });
  it('keeps entry order for rows on the same day', () => {
    const same = orderRegister([tx({ id: 'a', state: 'cleared' }), tx({ id: 'b', state: 'cleared' })]);
    expect(same.map((t) => t.id)).toEqual(['b', 'a']);
  });
});

describe('rangeBetween', () => {
  const ids = ['a', 'b', 'c', 'd', 'e'];
  it('selects every row between the last pick and this one, either direction', () => {
    expect(rangeBetween(ids, 'b', 'd')).toEqual(['b', 'c', 'd']);
    expect(rangeBetween(ids, 'd', 'b')).toEqual(['b', 'c', 'd']);
  });
  it('falls back to the one row when the anchor is gone', () => {
    expect(rangeBetween(ids, 'zz', 'c')).toEqual(['c']);
  });
});

describe('row text', () => {
  it('names transfers and income the way the mock-up does', () => {
    expect(categoryText(tx({ transferAccountId: 'bills', categoryId: null, categoryName: null }))).toBe('Transfer');
    expect(categoryText(tx({ isIncome: true, categoryId: null, categoryName: null }))).toBe('Unallocated');
    expect(categoryText(tx({ categoryId: null, categoryName: null, splits: [{ id: 's', categoryId: 'g', categoryName: 'G', amountCents: -1, memo: '' }] }))).toBe('Split');
    expect(payeeText(tx({ payeeName: null, transferAccountId: 'bills', amountCents: -60000 }), names)).toBe('Transfer to Bills account');
    expect(payeeText(tx({ payeeName: null, transferAccountId: 'bills', amountCents: 60000 }), names)).toBe('Transfer from Bills account');
  });
  it('shows a transfer\'s category from transferCategory on either leg, Unallocated for its income, and Transfer where there is none', () => {
    const repay = { categoryId: 'rp', categoryName: 'Home loan repayment', isIncome: false, fixed: true, onWriteCategoryId: null, onWriteCategoryName: null, paymentCategoryId: null, paymentCategoryName: null, paymentCategoryHidden: false };
    expect(categoryText(tx({ transferAccountId: 'loan', categoryId: 'rp', categoryName: 'Home loan repayment', transferCategory: repay }))).toBe('Home loan repayment');
    // The loan's own leg stores none: the server says what the cash leg holds.
    expect(categoryText(tx({ accountId: 'loan', transferAccountId: 'a', categoryId: null, categoryName: null, transferCategory: repay }))).toBe('Home loan repayment');
    expect(categoryText(tx({ accountId: 'loan', transferAccountId: 'a', categoryId: null, categoryName: null,
      transferCategory: { categoryId: null, categoryName: null, isIncome: true, fixed: false, onWriteCategoryId: null, onWriteCategoryName: null, paymentCategoryId: null, paymentCategoryName: null, paymentCategoryHidden: false } }))).toBe('Unallocated');
    expect(categoryText(tx({ accountId: 'home', transferAccountId: 'a', categoryId: null, categoryName: null,
      transferCategory: { categoryId: null, categoryName: null, isIncome: false, fixed: false, onWriteCategoryId: null, onWriteCategoryName: null, paymentCategoryId: null, paymentCategoryName: null, paymentCategoryHidden: false } }))).toBe('Transfer');
  });
  it('shows a card payment\'s payment category on both legs', () => {
    const pay = { categoryId: 'cardpay', categoryName: 'Credit card payment', isIncome: false, fixed: true, onWriteCategoryId: null, onWriteCategoryName: null, paymentCategoryId: null, paymentCategoryName: null, paymentCategoryHidden: false };
    expect(categoryText(tx({ transferAccountId: 'card', categoryId: null, categoryName: null, transferCategory: pay }))).toBe('Credit card payment');
    expect(categoryText(tx({ accountId: 'card', transferAccountId: 'a', categoryId: null, categoryName: null, transferCategory: pay }))).toBe('Credit card payment');
  });
  it('calls any transfer between cash and a card or loan a payment, either way and from either side (owner, 3 December 2026)', () => {
    const row = (accountId: string, transferAccountId: string, amountCents: number) =>
      payeeText(tx({ accountId, transferAccountId, amountCents, payeeName: null }), names, groups);
    expect(row('a', 'loan', -150000)).toBe('Payment to Home loan');
    expect(row('loan', 'a', 150000)).toBe('Payment from Everyday');
    expect(row('a', 'loan', 20000)).toBe('Payment from Home loan');
    expect(row('loan', 'a', -20000)).toBe('Payment to Everyday');
    expect(row('a', 'card', -5000)).toBe('Payment to Credit card');
    expect(row('card', 'a', 5000)).toBe('Payment from Everyday');
    expect(row('a', 'card', 900)).toBe('Payment from Credit card');
    expect(row('card', 'a', -900)).toBe('Payment to Everyday');
    expect(row('card', 'other', -900)).toBe('Transfer to Other card');
    expect(row('a', 'home', -900)).toBe('Transfer to Home');
    expect(row('a', 'bills', -900)).toBe('Transfer to Bills account');
    // Without the accounts' groups, nothing is called a payment.
    expect(payeeText(tx({ accountId: 'a', transferAccountId: 'loan', amountCents: -1, payeeName: null }), names)).toBe('Transfer to Home loan');
  });
  it('searches payee and category, ignoring case', () => {
    expect(matchesSearch(tx({ payeeName: 'Harvest Lane Grocer' }), 'harvest', names)).toBe(true);
    expect(matchesSearch(tx({ payeeName: 'Harvest Lane Grocer' }), 'groceries', names)).toBe(true);
    expect(matchesSearch(tx({ payeeName: 'Harvest Lane Grocer' }), 'fuel', names)).toBe(false);
  });
});

describe('fieldAtColumn', () => {
  it('names the edit row box under each register column, and none for a column with no box', () => {
    expect([0, 1, 2, 3, 4, 5, 6, 7, 8, 9, -1, 10].map((i) => fieldAtColumn(i))).toEqual([null, null, 'date', 'payee', 'category', 'memo', 'out', 'in', null, null, null, null]);
  });
});

describe('fieldAtColumn on All accounts', () => {
  it('reads an Account column after Date, and no running total', () => {
    expect([0, 1, 2, 3, 4, 5, 6, 7, 8, 9].map((i) => fieldAtColumn(i, 'all'))).toEqual([null, null, 'date', 'account', 'payee', 'category', 'memo', 'out', 'in', null]);
    expect([0, 1, 2, 3, 4, 5, 6, 7, 8, 9].map((i) => lineFieldAtColumn(i, 'all'))).toEqual([null, null, null, null, null, 'category', 'memo', 'out', 'in', null]);
  });
});

/**
 * Which reconciled rows open with only their category to change. This mirrors the server's ReconciledLock (SPEC 4.4,
 * src/Api/Transactions/ReconciledLock.cs): a row's category or income, its existing split lines' categories, and a
 * transfer's category where the transfer carries one chosen in the box (cash with a tracking account), change without an
 * unlock; a card payment's category is the card's and a loan payment's the loan's (fixed, owner 4 December 2026: the lock
 * would take only that one, which a hand write already gives it), a transfer with no budget effect has none, and a starting
 * balance takes none.
 */
describe('categoryOnly', () => {
  const rec = (over: Partial<Transaction>) => tx({ state: 'reconciled', ...over });
  const cases: [string, Transaction, boolean][] = [
    ['a plain row', rec({}), true],
    ['a split', rec({ categoryId: null, splits: [{ id: 's1', categoryId: 'groceries', categoryName: 'Groceries', amountCents: -100, memo: '' }] }), true],
    // A reconciled loan payment may take only the loan's payment category (ReconciledLock with TransactionShape.LoanPaymentOnWrite):
    // Change category is offered while it holds anything else, and a row already holding it can only be unlocked (review A3).
    ['a loan payment holding its payment category', rec({ transferAccountId: 'loan', categoryId: 'homeloan', transferCategory: { categoryId: 'homeloan', categoryName: 'Home loan repayment', isIncome: false, fixed: true, onWriteCategoryId: null, onWriteCategoryName: null, paymentCategoryId: 'homeloan', paymentCategoryName: 'Home loan repayment', paymentCategoryHidden: false } }), false],
    ['a loan payment stored in another category', rec({ transferAccountId: 'loan', categoryId: 'holiday', transferCategory: { categoryId: 'holiday', categoryName: 'Holiday', isIncome: false, fixed: true, onWriteCategoryId: null, onWriteCategoryName: null, paymentCategoryId: 'homeloan', paymentCategoryName: 'Home loan repayment', paymentCategoryHidden: false } }), true],
    ['a loan payment stored as income', rec({ transferAccountId: 'loan', categoryId: null, isIncome: true, transferCategory: { categoryId: null, categoryName: null, isIncome: true, fixed: true, onWriteCategoryId: null, onWriteCategoryName: null, paymentCategoryId: 'homeloan', paymentCategoryName: 'Home loan repayment', paymentCategoryHidden: false } }), true],
    ['a tracking transfer with a category', rec({ transferAccountId: 'home', categoryId: 'holiday', transferCategory: { categoryId: 'holiday', categoryName: 'Holiday', isIncome: false, fixed: false, onWriteCategoryId: null, onWriteCategoryName: null, paymentCategoryId: null, paymentCategoryName: null, paymentCategoryHidden: false } }), true],
    ['a card payment', rec({ transferAccountId: 'card', categoryId: null, transferCategory: { categoryId: 'cardpay', categoryName: 'Credit card payment', isIncome: false, fixed: true, onWriteCategoryId: null, onWriteCategoryName: null, paymentCategoryId: null, paymentCategoryName: null, paymentCategoryHidden: false } }), false],
    ['a transfer with no budget effect', rec({ transferAccountId: 'bills', categoryId: null, transferCategory: null }), false],
    ['a starting balance', rec({ isStartingBalance: true, categoryId: null }), false],
    ['a row that is not reconciled', tx({}), false],
  ];
  for (const [name, t, want] of cases) it(`${want ? 'opens' : 'does not open'} ${name} on its category alone`, () => expect(categoryOnly(t)).toBe(want));
});

describe('bulkCategorySkip and takesBulkCategory: what bulk setCategory leaves alone', () => {
  // Mirrors TransactionRules.SkipForBulkCategory: a transfer, a starting balance, a split, in that order, whatever the state.
  const line = { id: 's1', categoryId: 'groceries', categoryName: 'Groceries', amountCents: -100, memo: '' };
  const cases: [string, Transaction, 'transfer' | 'startingBalance' | 'split' | null][] = [
    ['a plain row', tx({}), null],
    ['a reconciled plain row', tx({ state: 'reconciled' }), null],
    ['a transfer', tx({ transferAccountId: 'bills', categoryId: null }), 'transfer'],
    ['a reconciled transfer with a category of its own', tx({ state: 'reconciled', transferAccountId: 'loan' }), 'transfer'],
    ['a starting balance', tx({ isStartingBalance: true, categoryId: null }), 'startingBalance'],
    ['a split', tx({ categoryId: null, splits: [line] }), 'split'],
    ['a transfer that is a starting balance, as a transfer', tx({ transferAccountId: 'bills', isStartingBalance: true }), 'transfer'],
    ['a starting balance with lines, as a starting balance', tx({ isStartingBalance: true, splits: [line] }), 'startingBalance'],
  ];
  for (const [name, t, want] of cases) {
    it(`${want ? `leaves alone ${name} (${want})` : `reaches ${name}`}`, () => {
      expect(bulkCategorySkip(t)).toBe(want);
      expect(takesBulkCategory(t)).toBe(want === null);
    });
  }
});

describe('reconciledReached: what the change of category on ticked rows warns about', () => {
  // Mirrors bulk setCategory's skips (TransactionWriter) and TransactionQueries.ReconciledAndReachedByChangeOfCategory:
  // a reconciled row is counted only when the change reaches it.
  const rec = (over: Partial<Transaction>) => tx({ state: 'reconciled', ...over });
  const cases: [string, Transaction, boolean][] = [
    ['a reconciled plain row', rec({}), true],
    ['a reconciled row with no category', rec({ categoryId: null, categoryName: null, needsCategory: true }), true],
    ['a reconciled split', rec({ categoryId: null, splits: [{ id: 's1', categoryId: 'groceries', categoryName: 'Groceries', amountCents: -100, memo: '' }] }), false],
    ['a reconciled loan transfer with a category', rec({ transferAccountId: 'loan', categoryId: 'homeloan', transferCategory: { categoryId: 'homeloan', categoryName: 'Home loan repayment', isIncome: false, fixed: true, onWriteCategoryId: null, onWriteCategoryName: null, paymentCategoryId: null, paymentCategoryName: null, paymentCategoryHidden: false } }), false],
    ['a reconciled starting balance', rec({ isStartingBalance: true, categoryId: null }), false],
    ['a cleared plain row', tx({ state: 'cleared' }), false],
    ['an uncleared plain row', tx({}), false],
  ];
  for (const [name, t, want] of cases) it(`${want ? 'counts' : 'does not count'} ${name}`, () => expect(reconciledReached([t])).toBe(want ? 1 : 0));
  it('adds them up', () => expect(reconciledReached([rec({}), rec({}), tx({}), rec({ isStartingBalance: true })])).toBe(2));
});

describe('takesBulkIncome and reconciledReached for a change to Unallocated', () => {
  // Mirrors TransactionShape.AcceptsIncome over the rows bulk setCategory reaches: income only on a cash account.
  const rec = (over: Partial<Transaction>) => tx({ state: 'reconciled', ...over });
  const groups: Record<string, Account['group']> = { everyday: 'cash', card: 'credit', loan: 'loan', super: 'tracking' };
  const groupOf = (id: string) => groups[id];
  const cases: [string, Transaction, boolean][] = [
    ['a plain row on a cash account', tx({ accountId: 'everyday' }), true],
    ['a plain row on a card', tx({ accountId: 'card' }), false],
    ['a plain row on a loan', tx({ accountId: 'loan' }), false],
    ['a plain row on a tracking account', tx({ accountId: 'super' }), false],
    ['a row on an account not known', tx({ accountId: 'nowhere' }), false],
    ['a transfer on a cash account', tx({ accountId: 'everyday', transferAccountId: 'card' }), false],
    ['a starting balance on a cash account', tx({ accountId: 'everyday', isStartingBalance: true }), false],
  ];
  for (const [name, t, want] of cases) it(`${want ? 'takes' : 'does not take'} income: ${name}`, () => expect(takesBulkIncome(t, groupOf(t.accountId))).toBe(want));
  it('counts only the reconciled rows that may take income', () =>
    expect(reconciledReached([rec({ accountId: 'card' }), rec({ accountId: 'card' }), rec({ accountId: 'everyday' }), tx({ accountId: 'everyday' })], groupOf)).toBe(1));
});

describe('lineFieldAtColumn', () => {
  it("maps a split line's Category, Note, Out and In cells to that line's boxes, and nothing else", () => {
    expect([0, 1, 2, 3, 4, 5, 6, 7, 8, 9, -1].map((i) => lineFieldAtColumn(i))).toEqual([null, null, null, null, 'category', 'memo', 'out', 'in', null, null, null]);
  });
});

describe('a lone transfer leg (owner, 5 December 2026)', () => {
  // The server's loneLeg: a transfer leg whose other side is missing, the ordinary row it is in the budget.
  const lone = (over: Partial<Transaction> = {}) => tx({ payeeName: null, categoryId: null, categoryName: null, transferAccountId: 'bills', loneLeg: true, needsCategory: true, ...over });

  it('says in Payee that its other side is missing', () => {
    expect(payeeText(lone(), names, groups)).toBe('Transfer to Bills account (other side missing)');
    expect(payeeText(lone({ accountId: 'card', transferAccountId: 'a', amountCents: 100 }), names, groups)).toBe('Payment from Everyday (other side missing)');
  });

  it('shows its own category, takes a category, and may be split', () => {
    expect(categoryText(lone({ categoryId: 'groceries', categoryName: 'Groceries', needsCategory: false }))).toBe('Groceries');
    expect(takesCategory(lone())).toBe(true);
    expect(splitOff([lone()])).toBe('');
    expect(splitOff([tx({ transferAccountId: 'bills' })])).toBe('A transfer cannot be split.');
  });

  it('when reconciled offers Change category: its category is simply its own, which the lock leaves open', () => {
    expect(categoryOnly(lone({ state: 'reconciled' }))).toBe(true);
    expect(categoryOnly(tx({ state: 'reconciled', transferAccountId: 'bills' }))).toBe(false);
  });

  it('is reached by a change of category on ticked rows, as the plain row it is; a whole transfer leg is skipped', () => {
    expect(bulkCategorySkip(lone())).toBeNull();
    expect(bulkCategorySkip(tx({ transferAccountId: 'bills' }))).toBe('transfer');
    expect(takesBulkIncome(lone(), 'cash')).toBe(true);
  });
});
