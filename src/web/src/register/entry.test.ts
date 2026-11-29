import { describe, expect, it } from 'vitest';
import { createBody, editBody, entryOptions, formFromTransaction, labelFor, readEntry, type Entry, type EntryForm } from './entry';
import type { Account, Transaction } from '../api/types';

const acct = (id: string, name: string, over: Partial<Account> = {}): Account => ({
  id, name, group: 'cash', trackingKind: null, balanceCents: 0, clearedBalanceCents: 0, isClosed: false, hasTransactions: true,
  paymentCategoryId: null, lastReconciledAt: null, loan: null, ...over,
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
const tx = (over: Partial<Transaction>): Transaction => ({
  id: 't', accountId: 'e', date: '2026-12-10', amountCents: -1250, payeeId: 'p', payeeName: 'Corner shop', categoryId: 'g', categoryName: 'Groceries',
  memo: '', state: 'uncleared', needsApproval: false, isIncome: false, isStartingBalance: false, transferAccountId: null, splits: [], runningBalanceCents: 0,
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
  it('allows no category, which the register then asks for', () => {
    expect(createBody('e', read(form({ category: '' })))).toEqual({ accountId: 'e', date: '2026-12-10', amountCents: -1250, payeeName: 'Corner shop' });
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

describe('editBody', () => {
  it('sends only what changed', () => {
    expect(editBody(tx({}), read(form({ memo: 'milk' })))).toEqual({ memo: 'milk' });
    expect(editBody(tx({}), read(form({ category: 'Fuel', out: '20' })))).toEqual({ amountCents: -2000, categoryId: 'f' });
  });
  it('clears a category back to none', () => {
    expect(editBody(tx({}), read(form({ category: '' })))).toEqual({ categoryId: null });
  });
  it('turns a transfer back into a categorised row', () => {
    expect(editBody(tx({ transferAccountId: 's', categoryId: null, payeeName: null }), read(form({ category: 'Fuel' }))))
      .toEqual({ transferAccountId: null, categoryId: 'f', payeeName: 'Corner shop' });
  });
  it('leaves the lines of a split alone', () => {
    const split = tx({ categoryId: null, splits: [{ id: 's1', categoryId: 'g', categoryName: 'Groceries', amountCents: -1250, memo: '' }] });
    expect(editBody(split, read(form({ category: '', memo: 'weekly shop' })))).toEqual({ memo: 'weekly shop' });
  });
});

describe('formFromTransaction', () => {
  it('fills the edit row from a transaction', () => {
    const t = tx({ transferAccountId: 's', categoryId: null, payeeName: null, amountCents: 5000 });
    expect(formFromTransaction(t, (c) => labelFor(options, c))).toEqual({ date: '2026-12-10', payee: '', category: 'Transfer: Savings', memo: '', out: '', in: '50.00' });
  });
});
