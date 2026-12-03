import { describe, expect, it } from 'vitest';
import {
  columnsOf, transferCarriesEffect, createBody, editBody, entryOptions, findOption, formFromTransaction, hiddenLineOptions, hiddenRowOptions, labelFor, loanPaymentDefault, MISSING_CATEGORY, newLine,
  payeeOptions, payeeTextFor, plainRowTakesNoCategory, readEntry, leftToSplit, leftToSplitText,
  type Entry, type EntryForm, type LineForm, type RowContext,
} from './entry';
import type { Account, Transaction } from '../api/types';

const acct = (id: string, name: string, over: Partial<Account> = {}): Account => ({
  id, budgetId: 'b1', name, group: 'cash', trackingKind: null, balanceCents: 0, clearedBalanceCents: 0, isClosed: false, hasTransactions: true,
  attentionCount: 0, paymentCategoryId: null, lastReconciledAt: null, loan: null, ...over,
});
const options = entryOptions(
  [{ value: '__u', label: 'Unallocated', unallocated: true }, { value: 'g', label: 'Groceries' }, { value: 'f', label: 'Fuel' }],
);
const everydayAccounts = [acct('e', 'Everyday'), acct('s', 'Savings'), acct('old', 'Old', { isClosed: true })];
const payees = payeeOptions(everydayAccounts, 'e', [{ name: 'Corner shop', lastCategoryId: 'g' }]);
const row: RowContext = { payees };
const form = (over: Partial<EntryForm>): EntryForm => ({ date: '2026-12-10', payee: 'Corner shop', category: 'Groceries', memo: '', out: '12.50', in: '', lines: [], ...over });
const read = (f: EntryForm): Entry => {
  const r = readEntry(f, options, true, null, true, [], row);
  if ('error' in r) throw new Error(r.error);
  return r;
};
const read2 = (f: EntryForm, existing: { outCents: number; inCents: number }): Entry => {
  const r = readEntry(f, options, false, existing, true, [], row);
  if ('error' in r) throw new Error(r.error);
  return r;
};
const tx = (over: Partial<Transaction>): Transaction => ({
  id: 't', budgetId: 'b1', accountId: 'e', date: '2026-12-10', amountCents: -1250, payeeId: 'p', payeeName: 'Corner shop', categoryId: 'g', categoryName: 'Groceries',
  memo: '', state: 'uncleared', needsApproval: false, needsAttention: false, needsCategory: false, countsToCategorise: false, countsForAttention: false, isIncome: false, isStartingBalance: false, transferAccountId: null, splits: [], runningBalanceCents: 0,
  undoStepId: null, transferCategory: null, ...over,
});
/** A plain transfer to another cash account, as payeeOptions describes it. */
const cashTransfer = (accountId: string) => ({ accountId, carriesEffect: false, repayment: false, payment: false, fixedCategoryId: null, loanDefault: null });

describe('entryOptions', () => {
  it('offers categories, Unallocated and Split, and never a transfer', () => {
    expect(options.map((o) => o.label)).toEqual(['Unallocated', 'Groceries', 'Fuel', 'Split']);
  });
});

describe('payeeOptions', () => {
  it('offers a transfer to each other open account first, then the saved payees', () => {
    expect(payees.map((o) => o.label)).toEqual(['Transfer: Savings', 'Corner shop']);
    expect(findOption(payees, 'transfer: savings')?.transfer).toEqual(cashTransfer('s'));
    expect(findOption(payees, 'CORNER SHOP')?.payee).toEqual({ name: 'Corner shop', lastCategoryId: 'g', usedCategories: [] });
  });
  it('offers a closed account only for the transfer being edited, and no transfer at all when asked not to', () => {
    expect(payeeOptions(everydayAccounts, 'e', [], { include: 'old' }).map((o) => o.label)).toEqual(['Transfer: Savings', 'Transfer: Old']);
    expect(payeeOptions(everydayAccounts, 'e', [{ name: 'Corner shop' }], { offerTransfers: false }).map((o) => o.label)).toEqual(['Corner shop']);
  });
  it('lists a saved payee named like a transfer as "(payee)", so no two answers read alike, case ignored', () => {
    const clash = payeeOptions(everydayAccounts, 'e', [{ name: 'transfer: savings', lastCategoryId: 'g' }, { name: 'Market' }]);
    expect(clash.map((o) => o.label)).toEqual(['Transfer: Savings', 'transfer: savings (payee)', 'Market']);
    expect(findOption(clash, 'Transfer: Savings')?.transfer?.accountId).toBe('s');
    expect(findOption(clash, 'transfer: savings (payee)')?.payee?.name).toBe('transfer: savings');
    const labels = clash.map((o) => o.label.toLowerCase());
    expect(new Set(labels).size).toBe(labels.length);
  });
  it('sends a "(payee)" answer as the payee\'s own name, and shows it that way when editing', () => {
    const clash = payeeOptions(everydayAccounts, 'e', [{ name: 'Transfer: Savings' }]);
    const e = readEntry(form({ payee: 'Transfer: Savings (payee)' }), options, true, null, true, [], { payees: clash });
    expect(e).toMatchObject({ payeeName: 'Transfer: Savings', transfer: null, choice: { kind: 'category', id: 'g' } });
    expect(payeeTextFor(clash, tx({ payeeName: 'Transfer: Savings' }))).toBe('Transfer: Savings (payee)');
    expect(payeeTextFor(clash, tx({ payeeName: null, transferAccountId: 's', categoryId: null }))).toBe('Transfer: Savings');
    expect(payeeTextFor(clash, tx({ payeeName: 'Someone new' }))).toBe('Someone new');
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
  it('makes a transfer chosen in Payee, with no payee and no category when it has no budget effect', () => {
    expect(createBody('e', read(form({ payee: 'Transfer: Savings', category: '' })))).toEqual({ accountId: 'e', date: '2026-12-10', amountCents: -1250, transferAccountId: 's' });
    // Whatever the hidden Category box still holds is not sent.
    expect(createBody('e', read(form({ payee: 'transfer: savings', category: 'Groceries' })))).toEqual({ accountId: 'e', date: '2026-12-10', amountCents: -1250, transferAccountId: 's' });
  });
  it('refuses text that starts like a transfer but names no account in the list, rather than making a payee of it', () => {
    for (const payee of ['Transfer: Savngs', 'transfer:', '  TRANSFER: Old ']) {
      expect(readEntry(form({ payee }), options, true, null, true, [], row), payee).toEqual({ error: 'Choose the account from the list.', field: 'payee' });
    }
    expect(read(form({ payee: 'Transferwise' })).payeeName).toBe('Transferwise');
  });
  it('on a stored transfer, refuses Payee text that would make a new payee, and takes an existing one or a transfer', () => {
    const stored: RowContext = { ...row, payeeMustExist: true };
    const was = { outCents: 1250, inCents: 0 };
    expect(readEntry(form({ payee: '5Transfer: Savings' }), options, true, was, true, [], stored))
      .toEqual({ error: 'Choose a payee or an account from the list.', field: 'payee' });
    expect(readEntry(form({ payee: 'corner shop' }), options, true, was, true, [], stored)).toMatchObject({ payeeName: 'Corner shop', transfer: null });
    expect(readEntry(form({ payee: 'Transfer: Savings', category: '' }), options, true, was, true, [], stored)).toMatchObject({ transfer: { accountId: 's' } });
    expect(readEntry(form({ payee: '' }), options, true, was, true, [], stored)).toEqual({ error: 'Enter a payee.', field: 'payee' });
  });
  it('refuses a row with no category before saving, and names the field to mark', () => {
    expect(readEntry(form({ category: '' }), options)).toEqual({ error: MISSING_CATEGORY, field: 'category' });
    expect(readEntry(form({ category: '  ' }), options, false, { outCents: 1250, inCents: 0 })).toEqual({ error: MISSING_CATEGORY, field: 'category' });
  });
  it('counts Unallocated (income) as a category, and asks for none on a transfer with no budget effect', () => {
    expect('error' in readEntry(form({ category: 'Unallocated', out: '', in: '5' }), options)).toBe(false);
    expect('error' in readEntry(form({ payee: 'Transfer: Savings', category: '' }), options, true, null, true, [], row)).toBe(false);
  });
  it('says where a transfer is chosen when the category is missing', () => {
    expect(MISSING_CATEGORY).toBe('Choose a category. Use Unallocated for income. For a transfer, choose the account in Payee.');
  });
  it('lets a plain row on a loan go without a category, and no other kind of account', () => {
    expect(plainRowTakesNoCategory('loan')).toBe(true);
    for (const group of ['cash', 'credit', 'tracking', undefined] as const) expect(plainRowTakesNoCategory(group), String(group)).toBe(false);
  });
  it('never turns a stored transfer into a plain row through an emptied Payee box', () => {
    // A stored transfer is edited with a payee required (the register passes requirePayee for it).
    expect(readEntry(form({ payee: '', category: '' }), options, true, { outCents: 1250, inCents: 0 }, false, [], row)).toEqual({ error: 'Enter a payee.', field: 'payee' });
  });
  it('lets a row the server allows without one, such as a starting balance, keep none', () => {
    expect(readEntry(form({ category: '' }), options, false, { outCents: 1250, inCents: 0 }, false)).toMatchObject({ choice: { kind: 'none' } });
  });
  it('says what is missing', () => {
    expect(readEntry(form({ out: '' }), options)).toEqual({ error: 'Enter an amount out or in.' });
    expect(readEntry(form({ out: 'abc' }), options)).toEqual({ error: 'Could not read that amount.' });
    expect(readEntry(form({ category: 'Nope' }), options)).toEqual({ error: 'Choose a category from the list.' });
    expect(readEntry(form({ category: 'Transfer: Savings' }), options, true, null, true, [], row)).toEqual({ error: 'Choose a category from the list.' });
    expect(readEntry(form({ payee: ' ' }), options)).toEqual({ error: 'Enter a payee.', field: 'payee' });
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
  it('turns a transfer back into a categorised row when Payee changes to an ordinary payee', () => {
    expect(editBody(tx({ transferAccountId: 's', categoryId: null, payeeName: null }), read(form({ category: 'Fuel' }))))
      .toEqual({ transferAccountId: null, categoryId: 'f', payeeName: 'Corner shop' });
  });
  it('turns an ordinary row into a transfer when Payee changes to one, leaving the payee to go with it', () => {
    expect(editBody(tx({}), read(form({ payee: 'Transfer: Savings' })))).toEqual({ transferAccountId: 's', categoryId: null });
  });
  it('sends nothing about the transfer when only its note changes', () => {
    const t = tx({ transferAccountId: 's', categoryId: null, categoryName: null, payeeName: null });
    expect(editBody(t, read(form({ payee: 'Transfer: Savings', category: '', memo: 'top up' })))).toEqual({ memo: 'top up' });
  });
});

describe('formFromTransaction', () => {
  it('fills the edit row from a transaction, a transfer showing in Payee', () => {
    const t = tx({ transferAccountId: 's', categoryId: null, payeeName: null, amountCents: 5000 });
    expect(formFromTransaction(t, (c) => labelFor(options, c), payeeTextFor(payees, t)))
      .toEqual({ date: '10/12/2026', payee: 'Transfer: Savings', category: '', memo: '', out: '', in: '50.00', lines: [], storedLines: 0 });
  });
});

// ---------- Splits ----------

const at = <T,>(xs: readonly T[], i: number): T => { const v = xs[i]; if (v === undefined) throw new Error(`nothing at ${i}`); return v; };

const line = (over: Partial<LineForm>): LineForm => ({ ...newLine(), ...over });
const splitForm = (lines: Partial<LineForm>[], over: Partial<EntryForm> = {}): EntryForm =>
  form({ category: 'Split', out: '30', lines: lines.map(line), ...over });
const readSplit = (f: EntryForm, existing: { outCents: number; inCents: number } | null = null): Entry => {
  const r = readEntry(f, options, !existing, existing);
  if ('error' in r) throw new Error(r.error);
  return r;
};
const stored = (over: Partial<Transaction> = {}) => tx({
  categoryId: null, categoryName: null, amountCents: -3000, splits: [
    { id: 's1', categoryId: 'g', categoryName: 'Groceries', amountCents: -2000, memo: 'food' },
    { id: 's2', categoryId: 'f', categoryName: 'Fuel', amountCents: -1000, memo: '' },
  ], ...over,
});
const storedForm = (t: Transaction) => formFromTransaction(t, (c) => labelFor(options, c));
const was3000 = { outCents: 3000, inCents: 0 };

describe('split lines', () => {
  it('reads each line with parseAmountEntry in integer cents and leaves out a line with nothing typed in it', () => {
    const e = readSplit(splitForm([{ category: 'Groceries', out: '10+10' }, {}, { category: 'fuel', out: '10', memo: ' gas ' }, { memo: '   ' }]));
    expect(e.choice).toEqual({ kind: 'split' });
    expect(e.lines).toEqual([{ categoryId: 'g', amountCents: -2000, memo: '' }, { categoryId: 'f', amountCents: -1000, memo: 'gas' }]);
  });
  it('lets a line hold money in, so a refund can be split', () => {
    const e = readSplit(splitForm([{ category: 'Groceries', in: '20' }, { category: 'Fuel', in: '5' }], { out: '', in: '25' }));
    expect(e.lines.map((l) => l.amountCents)).toEqual([2000, 500]);
  });
  it('applies a leading operator only on a line that already had a figure', () => {
    const f = storedForm(stored());
    f.lines[0] = { ...at(f.lines, 0), out: '+5' };
    expect(at(readSplit(f, was3000).lines, 0).amountCents).toBe(-2500);
    const added = { ...f, lines: [...f.lines, line({ category: 'Fuel', out: '+5' })] };
    expect(readEntry(added, options, false, was3000)).toEqual({ error: expect.stringMatching(/^Line 3: Type the amount itself in a new line/) });
  });
  it('refuses before the round trip only what cannot become a request', () => {
    expect(readEntry(splitForm([{ category: 'Groceries', out: 'abc' }]), options)).toEqual({ error: 'Line 1: Could not read that amount.' });
    expect(readEntry(splitForm([{ category: 'Groceries', out: '5', in: '5' }]), options)).toEqual({ error: 'Line 1: Fill in Out or In, not both. Clear one of them.' });
    expect(readEntry(splitForm([{ category: 'Groceries', out: '5' }, { out: '25' }]), options)).toEqual({ error: 'Choose a category for line 2.', field: 'category', line: 1 });
    expect(readEntry(splitForm([{ category: 'Groceries', out: '5' }, { memo: 'kids' }]), options)).toEqual({ error: 'Choose a category for line 2.', field: 'category', line: 1 });
    expect(readEntry(splitForm([{ category: 'Nope', out: '5' }]), options)).toEqual({ error: 'Line 1: Choose a category from the list.', field: 'category', line: 0 });
    expect(readEntry(splitForm([{}, {}]), options)).toEqual({ error: 'A split needs at least one line.' });
  });
  it('offers a line only leaf categories: Unallocated and transfers are not in the list', () => {
    expect(readEntry(splitForm([{ category: 'Unallocated', out: '30' }]), options)).toEqual({ error: 'Line 1: Choose a category from the list.', field: 'category', line: 0 });
    expect(readEntry(splitForm([{ category: 'Transfer: Savings', out: '30' }]), options, true, null, true, [], row)).toEqual({ error: 'Line 1: Choose a category from the list.', field: 'category', line: 0 });
    expect(readEntry(splitForm([{ category: 'Split', out: '30' }]), options)).toEqual({ error: 'Line 1: Choose a category from the list.', field: 'category', line: 0 });
  });
  it('never refuses lines that do not add up: the server decides', () => {
    expect(readSplit(splitForm([{ category: 'Groceries', out: '1' }])).lines).toEqual([{ categoryId: 'g', amountCents: -100, memo: '' }]);
  });
  it('sends a line with a category and no amount as 0', () => {
    expect(readSplit(splitForm([{ category: 'Groceries' }])).lines).toEqual([{ categoryId: 'g', amountCents: 0, memo: '' }]);
  });
  it('leaves out the hidden lines of a row that is no longer a split', () => {
    expect(readSplit(splitForm([{ category: 'Fuel', out: '30' }], { category: 'Groceries' })).lines).toEqual([]);
  });
});

describe('the body sent for a split', () => {
  it('sends a new split as its lines in the order shown, with no category, income or transfer', () => {
    const e = readSplit(splitForm([{ category: 'Fuel', out: '10', memo: 'car' }, { category: 'Groceries', out: '20' }]));
    expect(createBody('e', e)).toEqual({
      accountId: 'e', date: '2026-12-10', amountCents: -3000, payeeName: 'Corner shop',
      splits: [{ categoryId: 'f', amountCents: -1000, memo: 'car' }, { categoryId: 'g', amountCents: -2000 }],
    });
  });
  it('turns a category, income or transfer into a split by clearing what it had', () => {
    const lines = [{ category: 'Groceries', out: '20' }, { category: 'Fuel', out: '10' }];
    const splits = [{ categoryId: 'g', amountCents: -2000 }, { categoryId: 'f', amountCents: -1000 }];
    const asSplit = readSplit(splitForm(lines), was3000);
    expect(editBody(tx({ amountCents: -3000 }), asSplit)).toEqual({ splits, categoryId: null });
    expect(editBody(tx({ amountCents: -3000, categoryId: null, isIncome: true }), asSplit)).toEqual({ splits, isIncome: false });
    expect(editBody(tx({ amountCents: -3000, categoryId: null, transferAccountId: 's', payeeName: null }), asSplit))
      .toEqual({ splits, transferAccountId: null, categoryId: null, isIncome: false, payeeName: 'Corner shop' });
  });
  it('sends every line, and the amount if it changed, when a split\'s lines or amount change', () => {
    const t = stored();
    const f = storedForm(t);
    const changed = { ...f, lines: [at(f.lines, 0), { ...at(f.lines, 1), out: '5' }, line({ category: 'Groceries', out: '5' })] };
    expect(editBody(t, readSplit(changed, was3000))).toEqual({
      splits: [{ categoryId: 'g', amountCents: -2000, memo: 'food' }, { categoryId: 'f', amountCents: -500 }, { categoryId: 'g', amountCents: -500 }],
    });
    const bigger = { ...f, out: '40', lines: [at(f.lines, 0), { ...at(f.lines, 1), out: '20' }] };
    expect(editBody(t, readSplit(bigger, was3000))).toEqual({
      amountCents: -4000, splits: [{ categoryId: 'g', amountCents: -2000, memo: 'food' }, { categoryId: 'f', amountCents: -2000 }],
    });
  });
  it('compares lines in order, so reordering them is a change', () => {
    const t = stored();
    const f = storedForm(t);
    expect(editBody(t, readSplit({ ...f, lines: [at(f.lines, 1), at(f.lines, 0)] }, was3000))).toHaveProperty('splits');
  });
  it('sends no lines when only the date, payee or note of a split changed, so they keep their ids', () => {
    const t = stored();
    const f = storedForm(t);
    expect(editBody(t, readSplit({ ...f, date: '2026-12-11', payee: 'Market', memo: 'weekly shop' }, was3000)))
      .toEqual({ date: '2026-12-11', payeeName: 'Market', memo: 'weekly shop' });
  });
  it('turns a split back into a category, Unallocated or a transfer with an empty list of lines', () => {
    const t = stored();
    const f = storedForm(t);
    const as = (category: string, over: Partial<EntryForm> = {}) => editBody(t, readSplit({ ...f, category, ...over }, was3000));
    expect(as('Fuel')).toEqual({ splits: [], categoryId: 'f' });
    expect(as('Unallocated', { out: '', in: '30' })).toEqual({ amountCents: 3000, splits: [], isIncome: true });
    expect(editBody(t, readEntry({ ...f, payee: 'Transfer: Savings' }, options, false, was3000, true, [], row) as Entry)).toEqual({ splits: [], transferAccountId: 's' });
  });
  it('fills the edit row of a split with Split and its lines', () => {
    const f = storedForm(stored());
    expect(f.category).toBe('Split');
    expect(f.lines.map(({ category, memo, out, in: inn, existing }) => ({ category, memo, out, in: inn, existing }))).toEqual([
      { category: 'Groceries', memo: 'food', out: '20.00', in: '', existing: { outCents: 2000, inCents: 0 } },
      { category: 'Fuel', memo: '', out: '10.00', in: '', existing: { outCents: 1000, inCents: 0 } },
    ]);
  });
});

describe('left to split', () => {
  it('is the row\'s amount less the lines\', in integer cents, for money out', () => {
    expect(leftToSplit(splitForm([{ category: 'Groceries', out: '10.10' }, { out: '7.50' }]), null)).toBe(1240);
    expect(leftToSplit(splitForm([{ out: '20' }, { out: '10' }]), null)).toBe(0);
    expect(leftToSplit(splitForm([{ out: '20' }, { out: '13' }]), null)).toBe(-300);
  });
  it('works the same for money in, and counts a line the other way as taking from it', () => {
    const f = (lines: Partial<LineForm>[]) => splitForm(lines, { out: '', in: '25' });
    expect(leftToSplit(f([{ in: '20' }]), null)).toBe(500);
    expect(leftToSplit(f([{ in: '30' }, { out: '5' }]), null)).toBe(0);
  });
  it('counts anything assigned to a row with no amount yet as over the total', () => {
    expect(leftToSplit(splitForm([{ out: '5' }], { out: '' }), null)).toBe(-500);
  });
  it('cannot be worked out while any amount cannot be read', () => {
    expect(leftToSplit(splitForm([{ out: 'abc' }]), null)).toBeNull();
    expect(leftToSplit(splitForm([{ out: '5' }], { out: '30', in: '1' }), null)).toBeNull();
    expect(leftToSplit(splitForm([{ out: '+5' }]), null)).toBeNull();
  });
  it('applies a leading operator to a line that had a figure and to the row being edited', () => {
    const f = storedForm(stored());
    expect(leftToSplit({ ...f, out: '+1', lines: [{ ...at(f.lines, 0), out: '+1' }, at(f.lines, 1)] }, was3000)).toBe(0);
  });
  it('says it in words with formatMoney', () => {
    expect(leftToSplitText(1240)).toBe('Left to split $12.40');
    expect(leftToSplitText(0)).toBe('All split');
    expect(leftToSplitText(-300)).toBe('$3.00 over the total');
    expect(leftToSplitText(null)).toBe('Check the amounts');
  });
});

describe('every answer in the Category box has its own words', () => {
  const clash = entryOptions([
    { value: '__u', label: 'Unallocated', unallocated: true },
    { value: 'sp', label: 'Split', group: 'Bills' }, { value: 'sp2', label: 'split', group: 'Home' },
    { value: 'ua', label: 'unallocated', group: 'Odd' }, { value: 'ts', label: 'Transfer: Savings', group: 'Odd' },
    { value: 'g', label: 'Groceries', group: 'Food' }, { value: 'g2', label: 'Groceries', group: 'Food' },
  ]);
  const choiceOfLabel = (label: string) => clash.find((o) => o.label === label)?.choice;

  it('never gives two answers the same label, case ignored', () => {
    const labels = clash.map((o) => o.label.toLowerCase());
    expect(new Set(labels).size).toBe(labels.length);
  });
  it('keeps a reserved word for its own answer and shows a category that takes one with its group', () => {
    expect(choiceOfLabel('Split')).toEqual({ kind: 'split' });
    expect(choiceOfLabel('Unallocated')).toEqual({ kind: 'income' });
    expect(choiceOfLabel('Split (Bills)')).toEqual({ kind: 'category', id: 'sp' });
    expect(choiceOfLabel('split (Home)')).toEqual({ kind: 'category', id: 'sp2' });
    expect(choiceOfLabel('unallocated (Odd)')).toEqual({ kind: 'category', id: 'ua' });
    // Transfers are answers of the Payee box, so a category named like one keeps its own name here.
    expect(choiceOfLabel('Transfer: Savings')).toEqual({ kind: 'category', id: 'ts' });
    expect(choiceOfLabel('Groceries (Food)')).toEqual({ kind: 'category', id: 'g' });
    expect(choiceOfLabel('Groceries (Food, 2)')).toEqual({ kind: 'category', id: 'g2' });
  });
  it('lets a category named Split be chosen, on the row and on a line, by its qualified label', () => {
    expect(readEntry(form({ category: 'split (bills)' }), clash)).toMatchObject({ choice: { kind: 'category', id: 'sp' } });
    const s = readEntry(form({ category: 'Split', out: '30', lines: [line({ category: 'Split (Bills)', out: '30' })] }), clash);
    expect(s).toMatchObject({ choice: { kind: 'split' }, lines: [{ categoryId: 'sp', amountCents: -3000 }] });
  });
  it('keeps a split\'s lines when only its note changes, whatever its categories are called', () => {
    const t = stored({ splits: [
      { id: 'a', categoryId: 'sp', categoryName: 'Split', amountCents: -2000, memo: '' },
      { id: 'b', categoryId: 'g', categoryName: 'Groceries', amountCents: -1000, memo: '' },
    ] });
    const f = formFromTransaction(t, (c) => labelFor(clash, c));
    expect(f.category).toBe('Split');
    expect(f.lines.map((l) => l.category)).toEqual(['Split (Bills)', 'Groceries (Food)']);
    const e = readEntry({ ...f, memo: 'weekly' }, clash, false, was3000);
    if ('error' in e) throw new Error(e.error);
    expect(editBody(t, e)).toEqual({ memo: 'weekly' });
  });
  it('keeps the lines of a new split', () => {
    const e = readEntry(form({ category: 'Split', out: '30', lines: [line({ category: 'Split (Bills)', out: '20' }), line({ category: 'Groceries (Food)', out: '10' })] }), clash);
    if ('error' in e) throw new Error(e.error);
    expect(createBody('e', e).splits).toEqual([{ categoryId: 'sp', amountCents: -2000 }, { categoryId: 'g', amountCents: -1000 }]);
  });
});

describe('which transfers carry a budget effect', () => {
  // Copied from the server's rule, src/Api/Transactions/TransactionRules.cs: LegCarriesBudgetEffect(leg, other) is
  // leg == Cash && other is Loan or Tracking, and IsTransferWithoutBudgetEffect(a, b) is neither leg carrying it.
  // A change on either side that is not mirrored on the other fails here.
  const groups = ['cash', 'credit', 'loan', 'tracking'] as const;
  const serverSaysEffect: Record<string, boolean> = {
    'cash-cash': false, 'cash-credit': false, 'cash-loan': true, 'cash-tracking': true,
    'credit-cash': false, 'credit-credit': false, 'credit-loan': false, 'credit-tracking': false,
    'loan-cash': true, 'loan-credit': false, 'loan-loan': false, 'loan-tracking': false,
    'tracking-cash': true, 'tracking-credit': false, 'tracking-loan': false, 'tracking-tracking': false,
  };
  // A payment is the client's own word (owner, 1 December 2026): cash with a card or a loan, from either side. A card
  // payment's category is the card's, shown and never sent.
  const payment = new Set(['cash-credit', 'credit-cash', 'cash-loan', 'loan-cash']);
  const fixed = new Set(['cash-credit', 'credit-cash']);
  for (const a of groups) for (const b of groups) {
    it(`${a} to ${b}: ${serverSaysEffect[`${a}-${b}`] ? 'carries one' : 'carries none'}`, () => {
      expect(transferCarriesEffect(a, b)).toBe(serverSaysEffect[`${a}-${b}`]);
      const accts = [acct('x', 'This', { group: a, paymentCategoryId: 'px' }), acct('y', 'That', { group: b, paymentCategoryId: 'py' })];
      const target = payeeOptions(accts, 'x', []).find((o) => o.transfer);
      expect(target?.transfer?.carriesEffect).toBe(serverSaysEffect[`${a}-${b}`]);
      expect(target?.label).toBe(`${payment.has(`${a}-${b}`) ? 'Payment' : 'Transfer'}: That`);
      expect(target?.transfer?.fixedCategoryId).toBe(fixed.has(`${a}-${b}`) ? (a === 'credit' ? 'px' : 'py') : null);
    });
  }
  it('may carry one when the row\'s own account is not known, so nothing is cleared on a guess', () => {
    expect(transferCarriesEffect(undefined, 'cash')).toBe(true);
  });
});

describe('a transfer chosen in Payee and its category', () => {
  const cats = entryOptions([{ value: '__u', label: 'Unallocated', unallocated: true }, { value: 'g', label: 'Groceries' }, { value: 'rp', label: 'Home loan repayment' }]);
  const accounts = [acct('e', 'Everyday'), acct('s', 'Savings'), acct('l', 'Home loan', { group: 'loan', paymentCategoryId: 'rp' }), acct('h', 'Home', { group: 'tracking' })];
  const cashSide: RowContext = { payees: payeeOptions(accounts, 'e', [{ name: 'Corner shop', lastCategoryId: 'g' }]) };
  const loanSide: RowContext = { payees: payeeOptions(accounts, 'l', []) };
  /** Reads a row as the register would: a new row needs a payee; `requireCategory` is false for a plain row on a loan. */
  const readWith = (ctx: RowContext, over: Partial<EntryForm>, from: Transaction | null, requireCategory = true): Entry => {
    const r = readEntry(form(over), cats, from === null, from ? columnsOf(from) : null, requireCategory, [], ctx);
    if ('error' in r) throw new Error(r.error);
    return r;
  };
  const effect = (categoryId: string | null, isIncome = false) => ({ categoryId, categoryName: null, isIncome, fixed: false });
  const cashLeg = tx({ amountCents: -3000, transferAccountId: 'l', categoryId: 'g', payeeName: null, transferCategory: effect('g') });
  // The loan leg stores no category: the server says on it what the cash leg holds.
  const loanLeg = tx({ accountId: 'l', amountCents: 3000, transferAccountId: 'e', categoryId: null, categoryName: null, payeeName: null, transferCategory: effect('g') });

  it('marks a transfer between cash and a loan as a repayment, and one with a tracking account as a transfer, both carrying an effect', () => {
    expect(findOption(cashSide.payees ?? [], 'Payment: Home loan')?.transfer).toEqual(
      { accountId: 'l', carriesEffect: true, repayment: true, payment: true, fixedCategoryId: null, loanDefault: { categoryId: 'rp', redrawColumn: 'in' } });
    expect(findOption(cashSide.payees ?? [], 'Transfer: Home')?.transfer).toEqual(
      { accountId: 'h', carriesEffect: true, repayment: false, payment: false, fixedCategoryId: null, loanDefault: null });
    expect(findOption(loanSide.payees ?? [], 'Payment: Everyday')?.transfer).toEqual(
      { accountId: 'e', carriesEffect: true, repayment: true, payment: true, fixedCategoryId: null, loanDefault: { categoryId: 'rp', redrawColumn: 'out' } });
  });
  it('refuses a cash-to-loan repayment with no category, and sends the one chosen', () => {
    expect(readEntry(form({ payee: 'Payment: Home loan', category: '' }), cats, true, null, true, [], cashSide))
      .toEqual({ error: 'Choose a category for this repayment.', field: 'category' });
    expect(readEntry(form({ payee: 'Transfer: Home', category: '' }), cats, true, null, true, [], cashSide))
      .toEqual({ error: 'Choose a category for this transfer.', field: 'category' });
    expect(createBody('e', readWith(cashSide, { payee: 'Payment: Home loan', category: 'Home loan repayment' }, null)))
      .toEqual({ accountId: 'e', date: '2026-12-10', amountCents: -1250, transferAccountId: 'l', categoryId: 'rp' });
  });
  it('accepts Unallocated on a transfer with a loan, as money in from a redraw', () => {
    expect(createBody('e', readWith(cashSide, { payee: 'Payment: Home loan', category: 'Unallocated', out: '', in: '500' }, null)))
      .toEqual({ accountId: 'e', date: '2026-12-10', amountCents: 50000, transferAccountId: 'l', isIncome: true });
  });
  it('refuses Split on a transfer', () => {
    expect(readEntry(form({ payee: 'Payment: Home loan', category: 'Split', lines: [line({ category: 'Groceries', out: '12.50' })] }), cats, true, null, true, [], cashSide))
      .toEqual({ error: 'A transfer cannot be split.', field: 'category' });
  });
  it('still asks for the category of a stored repayment edited on the cash side, which holds it', () => {
    expect(readEntry(form({ payee: 'Payment: Home loan', category: '', out: '30' }), cats, false, columnsOf(cashLeg), true, [], cashSide))
      .toEqual({ error: 'Choose a category for this repayment.', field: 'category' });
  });
  it('asks for the category on the loan\'s own register too, where a plain row needs none: the server puts it on the cash side', () => {
    expect(readEntry(form({ payee: 'Payment: Everyday', category: '' }), cats, true, null, false, [], loanSide))
      .toEqual({ error: 'Choose a category for this repayment.', field: 'category' });
    expect(createBody('l', readWith(loanSide, { payee: 'Payment: Everyday', category: 'Home loan repayment', out: '', in: '500' }, null, false)))
      .toEqual({ accountId: 'l', date: '2026-12-10', amountCents: 50000, transferAccountId: 'e', categoryId: 'rp' });
    expect(readWith(loanSide, { payee: 'Interest added', category: '' }, null, false).choice).toEqual({ kind: 'none' });
  });
  it('opens a stored repayment showing the category the server reports, on either leg', () => {
    const labelOf = (c: Parameters<typeof labelFor>[1]) => labelFor(cats, c);
    expect(formFromTransaction(cashLeg, labelOf).category).toBe('Groceries');
    expect(formFromTransaction(loanLeg, labelOf).category).toBe('Groceries');
    expect(formFromTransaction({ ...loanLeg, transferCategory: effect(null, true) }, labelOf).category).toBe('Unallocated');
    expect(formFromTransaction({ ...loanLeg, transferCategory: effect(null) }, labelOf).category).toBe('');
  });
  it('sends from the loan side only what changed against the category the server reports, and changes it to another or to income', () => {
    expect(editBody(loanLeg, readWith(loanSide, { payee: 'Payment: Everyday', category: 'Groceries', out: '', in: '30', memo: 'extra' }, loanLeg, false))).toEqual({ memo: 'extra' });
    expect(editBody(loanLeg, readWith(loanSide, { payee: 'Payment: Everyday', category: 'Home loan repayment', out: '', in: '30' }, loanLeg, false))).toEqual({ categoryId: 'rp' });
    expect(editBody(loanLeg, readWith(loanSide, { payee: 'Payment: Everyday', category: 'Unallocated', out: '', in: '30' }, loanLeg, false))).toEqual({ isIncome: true });
    const income = { ...loanLeg, transferCategory: effect(null, true) };
    expect(editBody(income, readWith(loanSide, { payee: 'Payment: Everyday', category: 'Groceries', out: '', in: '30' }, income, false))).toEqual({ categoryId: 'g' });
  });
  it('asks for the category of a stored repayment that has none, on either leg: an empty box is never read as "keep"', () => {
    const none = { ...loanLeg, transferCategory: effect(null) };
    expect(readEntry(form({ payee: 'Payment: Everyday', category: '', out: '', in: '30' }), cats, true, columnsOf(none), false, [], { ...loanSide, payeeMustExist: true }))
      .toEqual({ error: 'Choose a category for this repayment.', field: 'category' });
    const tracking: RowContext = { payees: payeeOptions(accounts, 'h', []), payeeMustExist: true };
    expect(readEntry(form({ payee: 'Transfer: Everyday', category: '', out: '', in: '30' }), cats, true, columnsOf(none), false, [], tracking))
      .toEqual({ error: 'Choose a category for this transfer.', field: 'category' });
  });
  it('opens the tracking leg of an imported transfer with no category empty, and asks for one (tracking accounts have no register in the web client, so it is checked only here)', () => {
    const trackingLeg = tx({ accountId: 'h', amountCents: 3000, transferAccountId: 'e', categoryId: null, categoryName: null, payeeName: null, transferCategory: effect(null) });
    const tracking: RowContext = { payees: payeeOptions(accounts, 'h', []), payeeMustExist: true };
    const f = formFromTransaction(trackingLeg, (c) => labelFor(cats, c), payeeTextFor(tracking.payees ?? [], trackingLeg));
    expect(f.payee).toBe('Transfer: Everyday');
    expect(f.category).toBe('');
    expect(readEntry({ ...f, memo: 'note' }, cats, true, columnsOf(trackingLeg), false, [], tracking))
      .toEqual({ error: 'Choose a category for this transfer.', field: 'category' });
  });
  it('turns the loan side of a repayment into a plain loan row, clearing the category or income the cash side held', () => {
    expect(editBody(loanLeg, readWith(loanSide, { payee: 'Interest added', category: '', out: '', in: '30' }, loanLeg, false)))
      .toEqual({ transferAccountId: null, payeeName: 'Interest added', categoryId: null, isIncome: false });
  });
  it('clears the category and income a transfer carried when it becomes a split, from either leg', () => {
    const lines = [line({ category: 'Groceries', out: '30' })];
    expect(editBody(cashLeg, readWith(cashSide, { category: 'Split', out: '30', lines }, cashLeg)))
      .toMatchObject({ splits: [{ categoryId: 'g', amountCents: -3000 }], transferAccountId: null, categoryId: null, isIncome: false });
    expect(editBody(loanLeg, readWith(loanSide, { category: 'Split', out: '', in: '30', lines: [line({ category: 'Groceries', in: '30' })] }, loanLeg)))
      .toMatchObject({ transferAccountId: null, categoryId: null, isIncome: false });
  });
  it('clears a category or income when a row becomes a transfer with no budget effect', () => {
    const row = tx({ amountCents: -3000 });
    expect(editBody(row, readWith(cashSide, { payee: 'Transfer: Savings', out: '30' }, row))).toEqual({ transferAccountId: 's', categoryId: null });
    const income = tx({ amountCents: 3000, categoryId: null, isIncome: true });
    expect(editBody(income, readWith(cashSide, { payee: 'Transfer: Savings', category: 'Unallocated', out: '', in: '30' }, income)))
      .toEqual({ transferAccountId: 's', isIncome: false });
  });
  it('clears what a transfer that carried an effect had when it becomes one with none, from either leg', () => {
    expect(editBody(cashLeg, readWith(cashSide, { payee: 'Transfer: Savings', out: '30' }, cashLeg)))
      .toEqual({ transferAccountId: 's', categoryId: null, isIncome: false });
    expect(editBody(loanLeg, readWith(loanSide, { payee: 'Transfer: Home', category: '', out: '', in: '30' }, loanLeg)))
      .toEqual({ transferAccountId: 'h', categoryId: null, isIncome: false });
  });
  it('clears nothing on a guess when the row\'s own account is not known', () => {
    const unknown: RowContext = { payees: payeeOptions([acct('s', 'Savings')], 'gone', []) };
    expect(unknown.payees?.[0]?.transfer?.carriesEffect).toBe(true);
    const row = tx({ accountId: 'gone', amountCents: -3000 });
    expect(editBody(row, readWith(unknown, { payee: 'Transfer: Savings', out: '30' }, row))).toEqual({ transferAccountId: 's' });
  });
  it('keeps the category of a row that becomes a transfer to a loan, which carries it', () => {
    const row = tx({ amountCents: -3000 });
    expect(editBody(row, readWith(cashSide, { payee: 'Payment: Home loan', out: '30' }, row))).toEqual({ transferAccountId: 'l' });
  });
});

describe('payments', () => {
  const cats = entryOptions([{ value: '__u', label: 'Unallocated', unallocated: true }, { value: 'g', label: 'Groceries' },
    { value: 'rp', label: 'Home loan repayment' }, { value: 'cp', label: 'Card payment' }]);
  const accounts = [acct('e', 'Everyday'), acct('c', 'Visa', { group: 'credit', paymentCategoryId: 'cp' }), acct('s', 'Savings'),
    acct('l', 'Home loan', { group: 'loan', paymentCategoryId: 'rp' }), acct('c2', 'Store card', { group: 'credit', paymentCategoryId: 'cp2' }),
    acct('h', 'Home', { group: 'tracking' })];
  const labels = (here: string, saved: { name: string }[] = []) => payeeOptions(accounts, here, saved).map((o) => o.label);

  it('lists a payment to each card and loan first, then the transfers, then the saved payees', () => {
    expect(labels('e', [{ name: 'Corner shop' }])).toEqual(
      ['Payment: Visa', 'Payment: Home loan', 'Payment: Store card', 'Transfer: Savings', 'Transfer: Home', 'Corner shop']);
  });
  it('names the cash account as the payment from a card or loan, and every other pair a transfer', () => {
    expect(labels('l')).toEqual(['Payment: Everyday', 'Payment: Savings', 'Transfer: Visa', 'Transfer: Store card', 'Transfer: Home']);
    expect(labels('c')).toEqual(['Payment: Everyday', 'Payment: Savings', 'Transfer: Home loan', 'Transfer: Store card', 'Transfer: Home']);
    expect(labels('h')).toEqual(['Transfer: Everyday', 'Transfer: Visa', 'Transfer: Savings', 'Transfer: Home loan', 'Transfer: Store card']);
  });
  it('lists a saved payee named like a payment as "(payee)"', () => {
    expect(labels('e', [{ name: 'payment: visa' }])).toContain('payment: visa (payee)');
  });
  it('refuses typed text starting "Payment:" that names no account, as for "Transfer:"', () => {
    for (const payee of ['Payment: Ho', 'payment:', '  PAYMENT: Visaa ']) {
      expect(readEntry(form({ payee }), cats, true, null, true, [], { payees: payeeOptions(accounts, 'e', []) }))
        .toEqual({ error: 'Choose the account from the list.', field: 'payee' });
    }
  });
  it('gives a card payment its card\'s payment category to show, and sends none', () => {
    const ctx: RowContext = { payees: payeeOptions(accounts, 'e', []) };
    expect(findOption(ctx.payees ?? [], 'Payment: Visa')?.transfer).toEqual(
      { accountId: 'c', carriesEffect: false, repayment: false, payment: true, fixedCategoryId: 'cp', loanDefault: null });
    expect(findOption(payeeOptions(accounts, 'c', []), 'Payment: Everyday')?.transfer?.fixedCategoryId).toBe('cp');
    const e = readEntry(form({ payee: 'Payment: Visa', category: 'Groceries' }), cats, true, null, true, [], ctx);
    if ('error' in e) throw new Error(e.error);
    expect(createBody('e', e)).toEqual({ accountId: 'e', date: '2026-12-10', amountCents: -1250, transferAccountId: 'c' });
  });
  it('fills a loan payment with the loan\'s payment category, and Unallocated for a redraw, from either side', () => {
    const cashSide = payeeOptions(accounts, 'e', []);
    const loanSide = payeeOptions(accounts, 'l', []);
    const fill = (opts: typeof cashSide, payee: string, out: string, inn: string) =>
      loanPaymentDefault(findOption(opts, payee)?.transfer, form({ payee, out, in: inn }), cats);
    expect(fill(cashSide, 'Payment: Home loan', '1500', '')).toBe('Home loan repayment');
    expect(fill(cashSide, 'Payment: Home loan', '', '')).toBe('Home loan repayment');
    expect(fill(cashSide, 'Payment: Home loan', '', '200')).toBe('Unallocated');
    expect(fill(loanSide, 'Payment: Everyday', '', '1500')).toBe('Home loan repayment');
    expect(fill(loanSide, 'Payment: Everyday', '200', '')).toBe('Unallocated');
    expect(fill(cashSide, 'Payment: Visa', '10', '')).toBeNull();
    expect(fill(cashSide, 'Transfer: Home', '10', '')).toBeNull();
    expect(loanPaymentDefault(undefined, form({}), cats)).toBeNull();
    // A loan whose payment category is not offered (hidden) fills nothing.
    expect(loanPaymentDefault(findOption(cashSide, 'Payment: Home loan')?.transfer, form({}), options)).toBeNull();
  });
});

describe('a stored row on a hidden category', () => {
  // `options` offers Unallocated, Groceries and Fuel; 'old' and 'rp' are hidden, so the box does not offer them.
  const plain = tx({ categoryId: 'old', categoryName: 'Old fuel' });
  const accounts = [acct('e', 'Everyday'), acct('l', 'Car loan', { group: 'loan', paymentCategoryId: 'rp', isClosed: true })];
  const effect = { categoryId: 'rp', categoryName: 'Car loan', isIncome: false, fixed: false };
  const cashLeg = tx({ amountCents: -50000, transferAccountId: 'l', categoryId: 'rp', categoryName: 'Car loan', payeeName: null, transferCategory: effect });
  const loanLeg = tx({ accountId: 'l', amountCents: 50000, transferAccountId: 'e', categoryId: null, categoryName: null, payeeName: null, transferCategory: effect });
  const ctx = (t: Transaction): RowContext => ({ payees: payeeOptions(accounts, t.accountId, [{ name: 'Corner shop' }], { include: t.transferAccountId }), payeeMustExist: !!t.transferAccountId });
  /** Opens the row as the register does, with the row's own extra answer, and saves it with only the note changed. */
  const noteOnly = (t: Transaction, requireCategory = true) => {
    const opts = [...options, ...hiddenRowOptions(t, options)];
    const c = ctx(t);
    const f = formFromTransaction(t, (x) => labelFor(opts, x), payeeTextFor(c.payees ?? [], t));
    const e = readEntry({ ...f, memo: 'note' }, opts, !!t.transferAccountId, columnsOf(t), requireCategory, [], c);
    if ('error' in e) throw new Error(e.error);
    return { category: f.category, body: editBody(t, e) };
  };

  it('offers a plain row\'s own hidden category as an extra answer, marked hidden, so a note-only save sends only the note', () => {
    expect(hiddenRowOptions(plain, options)).toEqual([{ label: 'Old fuel (hidden)', choice: { kind: 'category', id: 'old' } }]);
    expect(noteOnly(plain)).toEqual({ category: 'Old fuel (hidden)', body: { memo: 'note' } });
  });
  it('offers a payment to a closed loan its hidden payment category, from the cash leg and from the loan\'s', () => {
    expect(noteOnly(cashLeg)).toEqual({ category: 'Car loan (hidden)', body: { memo: 'note' } });
    expect(noteOnly(loanLeg, false)).toEqual({ category: 'Car loan (hidden)', body: { memo: 'note' } });
  });
  it('offers nothing extra for a category the box offers, a split, income, a row with none, or a card payment', () => {
    expect(hiddenRowOptions(tx({}), options)).toEqual([]);
    expect(hiddenRowOptions(stored({}), options)).toEqual([]);
    expect(hiddenRowOptions(tx({ categoryId: null, isIncome: true }), options)).toEqual([]);
    expect(hiddenRowOptions(tx({ categoryId: null }), options)).toEqual([]);
    expect(hiddenRowOptions(tx({ transferAccountId: 'c', categoryId: null, transferCategory: { categoryId: 'cp', categoryName: 'Visa', isIncome: false, fixed: true } }), options)).toEqual([]);
  });
  it('gives the extra answer a label no other answer has', () => {
    const clash = entryOptions([{ value: '__u', label: 'Unallocated', unallocated: true }, { value: 'x', label: 'Old fuel (hidden)' }]);
    expect(hiddenRowOptions(plain, clash).map((o) => o.label)).toEqual(['Old fuel (hidden) (2)']);
  });
});

describe('a split line on a hidden category', () => {
  const t = stored({ splits: [
    { id: 'a', categoryId: 'old', categoryName: 'Old fuel', amountCents: -2000, memo: '' },
    { id: 'b', categoryId: 'g', categoryName: 'Groceries', amountCents: -1000, memo: '' },
  ] });
  const extra = hiddenLineOptions(t, options);
  const f = formFromTransaction(t, (c) => labelFor([...options, ...extra], c));

  it('opens showing the hidden category, marked hidden, as an extra answer for its line', () => {
    expect(extra).toEqual([{ label: 'Old fuel (hidden)', choice: { kind: 'category', id: 'old' } }]);
    expect(at(f.lines, 0).category).toBe('Old fuel (hidden)');
  });
  it('sends the hidden category again when other lines change', () => {
    const e = readEntry({ ...f, lines: [at(f.lines, 0), { ...at(f.lines, 1), memo: 'milk' }] }, options, false, was3000, true, extra);
    if ('error' in e) throw new Error(e.error);
    expect(editBody(t, e).splits).toEqual([{ categoryId: 'old', amountCents: -2000 }, { categoryId: 'g', amountCents: -1000, memo: 'milk' }]);
  });
  it('does not read the lines at all when a save sends none', () => {
    const blank = stored({ splits: [{ id: 'a', categoryId: null, categoryName: null, amountCents: -3000, memo: '' }] });
    const bf = formFromTransaction(blank, (c) => labelFor(options, c));
    const e = readEntry({ ...bf, memo: 'weekly' }, options, false, was3000);
    if ('error' in e) throw new Error(e.error);
    expect(editBody(blank, e)).toEqual({ memo: 'weekly' });
    expect(readEntry({ ...bf, memo: 'weekly', lines: [] }, options, false, was3000)).toEqual({ error: 'A split needs at least one line.' });
  });
});
