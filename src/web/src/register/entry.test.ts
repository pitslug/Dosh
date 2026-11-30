import { describe, expect, it } from 'vitest';
import { createBody, editBody, entryOptions, formFromTransaction, labelFor, MISSING_CATEGORY, readEntry, type Entry, type EntryForm } from './entry';
import type { Account, Transaction } from '../api/types';

const acct = (id: string, name: string, over: Partial<Account> = {}): Account => ({
  id, budgetId: 'b1', name, group: 'cash', trackingKind: null, balanceCents: 0, clearedBalanceCents: 0, isClosed: false, hasTransactions: true,
  attentionCount: 0, paymentCategoryId: null, lastReconciledAt: null, loan: null, ...over,
});
const options = entryOptions(
  [{ value: '__u', label: 'Unallocated', unallocated: true }, { value: 'g', label: 'Groceries' }, { value: 'f', label: 'Fuel' }],
  [acct('e', 'Everyday'), acct('s', 'Savings'), acct('old', 'Old', { isClosed: true })], 'e',
);
const form = (over: Partial<EntryForm>): EntryForm => ({ date: '2026-12-10', payee: 'Corner shop', category: 'Groceries', memo: '', out: '12.50', in: '', ...over });
const read = (f: EntryForm): Entry => {
  const r = readEntry(f, options);
  if ('error' in r) throw new Error(r.error);
  return r;
};
const read2 = (f: EntryForm, existing: { outCents: number; inCents: number }): Entry => {
  const r = readEntry(f, options, false, existing);
  if ('error' in r) throw new Error(r.error);
  return r;
};
const tx = (over: Partial<Transaction>): Transaction => ({
  id: 't', budgetId: 'b1', accountId: 'e', date: '2026-12-10', amountCents: -1250, payeeId: 'p', payeeName: 'Corner shop', categoryId: 'g', categoryName: 'Groceries',
  memo: '', state: 'uncleared', needsApproval: false, needsAttention: false, needsCategory: false, isIncome: false, isStartingBalance: false, transferAccountId: null, splits: [], runningBalanceCents: 0,
  scheduledItemId: null, scheduledDate: null, expectedAmountCents: null, ...over,
});

describe('entryOptions', () => {
  it('offers categories, Unallocated and a transfer to each other open account', () => {
    expect(options.map((o) => o.label)).toEqual(['Unallocated', 'Groceries', 'Fuel', 'Transfer: Savings']);
  });
});

describe('readEntry and createBody', () => {
  it('reads money out as a negative amount in integer cents', () => {
    expect(createBody('e', read(form({})))).toEqual({ accountId: 'e', date: '2026-12-10', amountCents: -1250, payeeName: 'Corner shop', categoryId: 'g' });
  });
  it('takes a sum in the amount box', () => {
    expect(read(form({ out: '10+2.5' })).amountCents).toBe(-1250);
  });
  it('makes Unallocated an income row', () => {
    expect(createBody('e', read(form({ category: 'unallocated', out: '', in: '100' })))).toMatchObject({ amountCents: 10000, isIncome: true });
  });
  it('makes a transfer with no payee', () => {
    expect(createBody('e', read(form({ category: 'Transfer: Savings', payee: '' })))).toEqual({ accountId: 'e', date: '2026-12-10', amountCents: -1250, transferAccountId: 's' });
  });
  it('refuses a row with no category before saving, and names the field to mark', () => {
    expect(readEntry(form({ category: '' }), options)).toEqual({ error: MISSING_CATEGORY, field: 'category' });
    expect(readEntry(form({ category: '  ' }), options, false, { outCents: 1250, inCents: 0 })).toEqual({ error: MISSING_CATEGORY, field: 'category' });
  });
  it('counts Unallocated (income) and a transfer as a category', () => {
    expect('error' in readEntry(form({ category: 'Unallocated', out: '', in: '5' }), options)).toBe(false);
    expect('error' in readEntry(form({ category: 'Transfer: Savings', payee: '' }), options)).toBe(false);
  });
  it('lets a row the server allows without one, such as a starting balance, keep none', () => {
    expect(readEntry(form({ category: '' }), options, false, { outCents: 1250, inCents: 0 }, false)).toMatchObject({ choice: { kind: 'none' } });
  });
  it('says what is missing', () => {
    expect(readEntry(form({ out: '' }), options)).toEqual({ error: 'Enter an amount out or in.' });
    expect(readEntry(form({ out: 'abc' }), options)).toEqual({ error: 'Could not read that amount.' });
    expect(readEntry(form({ category: 'Nope' }), options)).toEqual({ error: 'Choose a category from the list.' });
    expect(readEntry(form({ payee: ' ' }), options)).toEqual({ error: 'Enter a payee.' });
  });
  it('lets an existing row keep no payee, such as a starting balance', () => {
    expect(readEntry(form({ payee: '' }), options, false)).toMatchObject({ payeeName: null });
  });
});

describe('amount columns', () => {
  const editing = { outCents: 4550, inCents: 0 };
  it('applies a leading operator to the existing figure when editing: +5 on 45.50 is 50.50 out', () => {
    expect(read2(form({ out: '+5' }), editing).amountCents).toBe(-5050);
    expect(read2(form({ out: '-0.50' }), editing).amountCents).toBe(-4500);
    expect(read2(form({ out: '*2' }), editing).amountCents).toBe(-9100);
  });
  it('refuses a leading operator in a new row, so -50 or *2 cannot become money in or a 0.00 row', () => {
    for (const out of ['-50', '+5', '*2', '/2', ' $-50', '=*2', '= -50']) {
      expect(readEntry(form({ out }), options), out).toMatchObject({ error: expect.stringMatching(/Type the amount itself/) });
    }
  });
  it('refuses a column that works out negative', () => {
    expect(readEntry(form({ out: '5-10' }), options)).toMatchObject({ error: expect.stringMatching(/cannot be negative/) });
    expect(readEntry(form({ out: '-50' }), options, true, editing)).toMatchObject({ error: expect.stringMatching(/cannot be negative/) });
  });
  it('refuses both Out and In', () => {
    expect(readEntry(form({ out: '10', in: '5' }), options)).toEqual({ error: 'Fill in Out or In, not both. Clear one of them.' });
  });
  it('lets an edit move money to the other column when the first is cleared', () => {
    expect(read2(form({ out: '', in: '20' }), editing).amountCents).toBe(2000);
  });
});

describe('editBody', () => {
  it('sends only what changed', () => {
    expect(editBody(tx({}), read(form({ memo: 'milk' })))).toEqual({ memo: 'milk' });
    expect(editBody(tx({}), read(form({ category: 'Fuel', out: '20' })))).toEqual({ amountCents: -2000, categoryId: 'f' });
  });
  it('clears a category back to none', () => {
    const none = readEntry(form({ category: '' }), options, false, { outCents: 1250, inCents: 0 }, false);
    if ('error' in none) throw new Error(none.error);
    expect(editBody(tx({}), none)).toEqual({ categoryId: null });
  });
  it('turns a transfer back into a categorised row', () => {
    expect(editBody(tx({ transferAccountId: 's', categoryId: null, payeeName: null }), read(form({ category: 'Fuel' }))))
      .toEqual({ transferAccountId: null, categoryId: 'f', payeeName: 'Corner shop' });
  });
  it('leaves the lines of a split alone', () => {
    const split = tx({ categoryId: null, splits: [{ id: 's1', categoryId: 'g', categoryName: 'Groceries', amountCents: -1250, memo: '' }] });
    const e = readEntry(form({ category: '', memo: 'weekly shop' }), options, false, { outCents: 1250, inCents: 0 }, false);
    if ('error' in e) throw new Error(e.error);
    expect(editBody(split, e)).toEqual({ memo: 'weekly shop' });
  });
});

describe('formFromTransaction', () => {
  it('fills the edit row from a transaction', () => {
    const t = tx({ transferAccountId: 's', categoryId: null, payeeName: null, amountCents: 5000 });
    expect(formFromTransaction(t, (c) => labelFor(options, c))).toEqual({ date: '2026-12-10', payee: '', category: 'Transfer: Savings', memo: '', out: '', in: '50.00' });
  });
});
