import { describe, expect, it } from 'vitest';
import { categoryText, isTodo, matchesSearch, needsCategory, orderRegister, payeeText, projectExpected, rangeBetween, tickCheck } from './logic';
import type { Transaction } from '../api/types';

const tx = (over: Partial<Transaction>): Transaction => ({
  id: 'x', budgetId: 'b1', accountId: 'a', date: '2026-12-01', amountCents: -100, payeeId: null, payeeName: 'Shop', categoryId: 'groceries', categoryName: 'Groceries',
  memo: '', state: 'uncleared', needsApproval: false, isIncome: false, isStartingBalance: false, transferAccountId: null, splits: [], runningBalanceCents: 0,
  scheduledItemId: null, scheduledDate: null, expectedAmountCents: null, ...over,
});
const names = (id: string) => ({ bills: 'Bills account' }[id]);

describe('needsCategory and tickCheck', () => {
  it('a row with no category, transfer, split or income needs a category', () => {
    expect(needsCategory(tx({ categoryId: null, categoryName: null }))).toBe(true);
    expect(needsCategory(tx({ categoryId: null, transferAccountId: 'bills' }))).toBe(false);
    expect(needsCategory(tx({ categoryId: null, isIncome: true }))).toBe(false);
    expect(needsCategory(tx({ categoryId: null, splits: [{ id: 's', categoryId: 'g', categoryName: 'G', amountCents: -1, memo: '' }] }))).toBe(false);
  });
  it('cannot tick a transaction without a category', () => {
    expect(tickCheck(tx({ categoryId: null, categoryName: null }))).toBe('needsCategory');
  });
  it('can untick a cleared row even without a category', () => {
    expect(tickCheck(tx({ categoryId: null, state: 'cleared' }))).toBe('ok');
  });
  it('cannot change a reconciled row', () => {
    expect(tickCheck(tx({ state: 'reconciled' }))).toBe('reconciled');
  });
  it('a row waiting for approval is on the to-do list', () => {
    expect(isTodo(tx({ needsApproval: true }))).toBe(true);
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

describe('projectExpected', () => {
  it('continues the running total from the balance, oldest expected first, shown newest first', () => {
    const rows = projectExpected([
      { scheduledItemId: 'i', date: '2026-12-18', name: 'Internet', amountCents: -8900, categoryId: 'internet', kind: 'bill' },
      { scheduledItemId: 's', date: '2026-12-14', name: 'Streaming', amountCents: -2299, categoryId: 'streaming', kind: 'bill' },
    ], 100000);
    expect(rows.map((r) => [r.name, r.runningCents])).toEqual([['Internet', 88801], ['Streaming', 97701]]);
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
  it('searches payee and category, ignoring case', () => {
    expect(matchesSearch(tx({ payeeName: 'Harvest Lane Grocer' }), 'harvest', names)).toBe(true);
    expect(matchesSearch(tx({ payeeName: 'Harvest Lane Grocer' }), 'groceries', names)).toBe(true);
    expect(matchesSearch(tx({ payeeName: 'Harvest Lane Grocer' }), 'fuel', names)).toBe(false);
  });
});
