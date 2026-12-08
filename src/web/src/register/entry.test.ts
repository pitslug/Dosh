import { describe, expect, it } from 'vitest';
import {
  choosesCategory, columnsOf, transferCarriesEffect, createBody, editBody, entryOptions, findOption, fixedCategoryNote, fixedCategoryText, formFromTransaction, hiddenLineOptions, hiddenRowOptions, labelFor, loneLegNote,
  MISSING_CATEGORY, newLine,
  payeeOptions, payeeTextFor, plainRowTakesNoCategory, readEntry, leftToSplit, leftToSplitText,
  type Entry, type EntryForm, type LineForm, type RowContext,
} from './entry';
import type { Account, Transaction } from '../api/types';

const plainRowFiles = import.meta.glob<string>('./plainRowTakesNoCategory.cases.json', { query: '?raw', import: 'default', eager: true });
const plainRowCases: Record<string, boolean> = JSON.parse(Object.values(plainRowFiles)[0] ?? '').cases;

const acct = (id: string, name: string, over: Partial<Account> = {}): Account => ({
  id, budgetId: 'b1', name, group: 'cash', trackingKind: null, balanceCents: 0, clearedBalanceCents: 0, isClosed: false, hasTransactions: true,
  attentionCount: 0, paymentCategoryId: null, lastReconciledAt: null, loan: null, bankFeed: null, bankFeedStopped: false, ...over,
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
  memo: '', state: 'uncleared', needsApproval: false, needsAttention: false, needsCategory: false, countsToCategorise: false, countsForAttention: false, tickGivesCategory: false, loneLeg: false, proposedMatch: false, matchRole: null, isIncome: false, isStartingBalance: false, transferAccountId: null, splits: [], runningBalanceCents: 0,
  undoStepId: null, transferCategory: null, ...over,
});
/** A plain transfer to another cash account, as payeeOptions describes it. */
const cashTransfer = (accountId: string) => ({ accountId, carriesEffect: false, payment: false, fixedCategoryId: null });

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
  it('lets a plain row go without a category exactly where the server’s cases say, and never on an unknown account', () => {
    // The server's TransactionRules.PlainRowTakesNoCategory, which PlainRowTakesNoCategoryTests checks against this file.
    const groups = ['cash', 'credit', 'loan', 'tracking'] as const satisfies readonly Account['group'][];
    expect(Object.keys(plainRowCases).sort()).toEqual([...groups].sort());
    for (const group of groups) expect(plainRowTakesNoCategory(group), group).toBe(plainRowCases[group]);
    expect(plainRowTakesNoCategory(undefined)).toBe(false);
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
  // A payment is the client's own word (owner, 1 December 2026): cash with a card or a loan, from either side. Its
  // category is fixed (owner, 4 December 2026), the card's or loan's payment category, shown and never sent; only a
  // transfer with a tracking account takes a category chosen in the box (TransactionShape.LoanPaymentCategory).
  const payment = new Set(['cash-credit', 'credit-cash', 'cash-loan', 'loan-cash']);
  const chosen = new Set(['cash-tracking', 'tracking-cash']);
  for (const a of groups) for (const b of groups) {
    it(`${a} to ${b}: ${serverSaysEffect[`${a}-${b}`] ? 'carries one' : 'carries none'}`, () => {
      expect(transferCarriesEffect(a, b)).toBe(serverSaysEffect[`${a}-${b}`]);
      const accts = [acct('x', 'This', { group: a, paymentCategoryId: 'px' }), acct('y', 'That', { group: b, paymentCategoryId: 'py' })];
      const target = payeeOptions(accts, 'x', []).find((o) => o.transfer);
      expect(target?.transfer?.carriesEffect).toBe(serverSaysEffect[`${a}-${b}`]);
      expect(target?.label).toBe(`${payment.has(`${a}-${b}`) ? 'Payment' : 'Transfer'}: That`);
      expect(target?.transfer?.fixedCategoryId).toBe(payment.has(`${a}-${b}`) ? (a === 'cash' ? 'py' : 'px') : null);
      expect(target?.transfer && choosesCategory(target.transfer)).toBe(chosen.has(`${a}-${b}`));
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
  const trackingSide: RowContext = { payees: payeeOptions(accounts, 'h', []) };
  /** Reads a row as the register would: a new row needs a payee; `requireCategory` is false for a plain row on a loan. */
  const readWith = (ctx: RowContext, over: Partial<EntryForm>, from: Transaction | null, requireCategory = true): Entry => {
    const r = readEntry(form(over), cats, from === null, from ? columnsOf(from) : null, requireCategory, [], ctx);
    if ('error' in r) throw new Error(r.error);
    return r;
  };
  const effect = (categoryId: string | null, isIncome = false, fixed = false) => ({ categoryId, categoryName: null, isIncome, fixed, onWriteCategoryId: null, onWriteCategoryName: null, paymentCategoryId: null, paymentCategoryName: null, paymentCategoryHidden: false });
  // A transfer with a tracking account: its category is chosen and sits on the cash leg.
  const cashLeg = tx({ amountCents: -3000, transferAccountId: 'h', categoryId: 'g', payeeName: null, transferCategory: effect('g') });
  // The tracking leg stores no category: the server says on it what the cash leg holds.
  const trackingLeg = tx({ accountId: 'h', amountCents: 3000, transferAccountId: 'e', categoryId: null, categoryName: null, payeeName: null, transferCategory: effect('g') });
  // A loan payment: its category is fixed (owner, 4 December 2026), the loan's payment category, which the server sets.
  const loanCashLeg = tx({ amountCents: -3000, transferAccountId: 'l', categoryId: 'rp', payeeName: null, transferCategory: effect('rp', false, true) });
  const loanLeg = tx({ accountId: 'l', amountCents: 3000, transferAccountId: 'e', categoryId: null, categoryName: null, payeeName: null, transferCategory: effect('rp', false, true) });

  it('marks a loan payment as a payment with its fixed category, and a transfer with a tracking account as one whose category is chosen', () => {
    expect(findOption(cashSide.payees ?? [], 'Payment: Home loan')?.transfer).toEqual({ accountId: 'l', carriesEffect: true, payment: true, fixedCategoryId: 'rp' });
    expect(findOption(cashSide.payees ?? [], 'Transfer: Home')?.transfer).toEqual({ accountId: 'h', carriesEffect: true, payment: false, fixedCategoryId: null });
    expect(findOption(loanSide.payees ?? [], 'Payment: Everyday')?.transfer).toEqual({ accountId: 'e', carriesEffect: true, payment: true, fixedCategoryId: 'rp' });
  });
  it('sends no category for a new loan payment from either side, a payment into the loan or a redraw, whatever the box held', () => {
    expect(createBody('e', readWith(cashSide, { payee: 'Payment: Home loan', category: '' }, null)))
      .toEqual({ accountId: 'e', date: '2026-12-10', amountCents: -1250, transferAccountId: 'l' });
    expect(createBody('e', readWith(cashSide, { payee: 'Payment: Home loan', category: 'Groceries' }, null)))
      .toEqual({ accountId: 'e', date: '2026-12-10', amountCents: -1250, transferAccountId: 'l' });
    expect(createBody('e', readWith(cashSide, { payee: 'Payment: Home loan', category: 'Unallocated', out: '', in: '500' }, null)))
      .toEqual({ accountId: 'e', date: '2026-12-10', amountCents: 50000, transferAccountId: 'l' });
    expect(createBody('l', readWith(loanSide, { payee: 'Payment: Everyday', category: '', out: '200' }, null, false)))
      .toEqual({ accountId: 'l', date: '2026-12-10', amountCents: -20000, transferAccountId: 'e' });
    // Text that names nothing is not read either: the box is not there.
    expect(readEntry(form({ payee: 'Payment: Home loan', category: 'Nothing like it' }), cats, true, null, true, [], cashSide)).not.toHaveProperty('error');
  });
  it('refuses a transfer with a tracking account with no category, and sends the one chosen', () => {
    expect(readEntry(form({ payee: 'Transfer: Home', category: '' }), cats, true, null, true, [], cashSide))
      .toEqual({ error: 'Choose a category for this transfer.', field: 'category' });
    expect(createBody('e', readWith(cashSide, { payee: 'Transfer: Home', category: 'Groceries' }, null)))
      .toEqual({ accountId: 'e', date: '2026-12-10', amountCents: -1250, transferAccountId: 'h', categoryId: 'g' });
  });
  it('accepts Unallocated on a transfer with a tracking account, as money in from a sale', () => {
    expect(createBody('e', readWith(cashSide, { payee: 'Transfer: Home', category: 'Unallocated', out: '', in: '500' }, null)))
      .toEqual({ accountId: 'e', date: '2026-12-10', amountCents: 50000, transferAccountId: 'h', isIncome: true });
  });
  it('refuses Split on a transfer', () => {
    expect(readEntry(form({ payee: 'Transfer: Home', category: 'Split', lines: [line({ category: 'Groceries', out: '12.50' })] }), cats, true, null, true, [], cashSide))
      .toEqual({ error: 'A transfer cannot be split.', field: 'category' });
  });
  it('still asks for the category of a stored tracking transfer edited on the cash side, which holds it', () => {
    expect(readEntry(form({ payee: 'Transfer: Home', category: '', out: '30' }), cats, false, columnsOf(cashLeg), true, [], cashSide))
      .toEqual({ error: 'Choose a category for this transfer.', field: 'category' });
  });
  it('asks for the category on the tracking account\'s side too: the server puts it on the cash side', () => {
    expect(readEntry(form({ payee: 'Transfer: Everyday', category: '' }), cats, true, null, false, [], trackingSide))
      .toEqual({ error: 'Choose a category for this transfer.', field: 'category' });
    expect(createBody('h', readWith(trackingSide, { payee: 'Transfer: Everyday', category: 'Groceries', out: '', in: '500' }, null, false)))
      .toEqual({ accountId: 'h', date: '2026-12-10', amountCents: 50000, transferAccountId: 'e', categoryId: 'g' });
    expect(readWith(loanSide, { payee: 'Interest added', category: '' }, null, false).choice).toEqual({ kind: 'none' });
  });
  it('opens a stored tracking transfer showing the category the server reports, on either leg', () => {
    const labelOf = (c: Parameters<typeof labelFor>[1]) => labelFor(cats, c);
    expect(formFromTransaction(cashLeg, labelOf).category).toBe('Groceries');
    expect(formFromTransaction(trackingLeg, labelOf).category).toBe('Groceries');
    expect(formFromTransaction({ ...trackingLeg, transferCategory: effect(null, true) }, labelOf).category).toBe('Unallocated');
    expect(formFromTransaction({ ...trackingLeg, transferCategory: effect(null) }, labelOf).category).toBe('');
  });
  it('sends from the tracking side only what changed against the category the server reports, and changes it to another or to income', () => {
    const edited = (over: Partial<EntryForm>, from = trackingLeg) => editBody(from, readWith(trackingSide, { payee: 'Transfer: Everyday', out: '', in: '30', ...over }, from, false));
    expect(edited({ category: 'Groceries', memo: 'extra' })).toEqual({ memo: 'extra' });
    expect(edited({ category: 'Home loan repayment' })).toEqual({ categoryId: 'rp' });
    expect(edited({ category: 'Unallocated' })).toEqual({ isIncome: true });
    expect(edited({ category: 'Groceries' }, { ...trackingLeg, transferCategory: effect(null, true) })).toEqual({ categoryId: 'g' });
  });
  it('opens a stored loan payment with no box and sends nothing about its category from either leg, whatever it holds', () => {
    const labelOf = (c: Parameters<typeof labelFor>[1]) => labelFor(cats, c);
    expect(formFromTransaction(loanLeg, labelOf).category).toBe('');
    const ctx = { ...loanSide, payeeMustExist: true };
    const save = (from: Transaction) => {
      const e = readEntry(form({ payee: 'Payment: Everyday', category: '', out: '', in: '30', memo: 'extra' }), cats, true, columnsOf(from), false, [], ctx);
      if ('error' in e) throw new Error(e.error);
      return editBody(from, e);
    };
    expect(save(loanLeg)).toEqual({ memo: 'extra' });
    // Stored before 4 December 2026 with income or nothing: the server gives it the payment category on this save.
    expect(save({ ...loanLeg, transferCategory: effect(null, true, true) })).toEqual({ memo: 'extra' });
    expect(save({ ...loanLeg, transferCategory: effect(null, false, true) })).toEqual({ memo: 'extra' });
    expect(editBody(loanCashLeg, readWith(cashSide, { payee: 'Payment: Home loan', category: '', out: '45' }, loanCashLeg))).toEqual({ amountCents: -4500 });
  });
  it('asks for the category of a stored tracking transfer that has none: an empty box is never read as "keep"', () => {
    const none = { ...trackingLeg, transferCategory: effect(null) };
    expect(readEntry(form({ payee: 'Transfer: Everyday', category: '', out: '', in: '30' }), cats, true, columnsOf(none), false, [], { ...trackingSide, payeeMustExist: true }))
      .toEqual({ error: 'Choose a category for this transfer.', field: 'category' });
  });
  it('opens the tracking leg of an imported transfer with no category empty, and asks for one (tracking accounts have no register in the web client, so it is checked only here)', () => {
    const imported = tx({ accountId: 'h', amountCents: 3000, transferAccountId: 'e', categoryId: null, categoryName: null, payeeName: null, transferCategory: effect(null) });
    const tracking: RowContext = { payees: payeeOptions(accounts, 'h', []), payeeMustExist: true };
    const f = formFromTransaction(imported, (c) => labelFor(cats, c), payeeTextFor(tracking.payees ?? [], imported));
    expect(f.payee).toBe('Transfer: Everyday');
    expect(f.category).toBe('');
    expect(readEntry({ ...f, memo: 'note' }, cats, true, columnsOf(imported), false, [], tracking))
      .toEqual({ error: 'Choose a category for this transfer.', field: 'category' });
  });
  it('turns the loan side of a loan payment into a plain loan row, clearing the category or income the cash side held', () => {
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
  it('sends nothing about the category when a row becomes a loan payment: the server gives it the payment category', () => {
    const row = tx({ amountCents: -3000 });
    expect(editBody(row, readWith(cashSide, { payee: 'Payment: Home loan', out: '30' }, row))).toEqual({ transferAccountId: 'l' });
    const income = tx({ amountCents: 3000, categoryId: null, isIncome: true });
    expect(editBody(income, readWith(cashSide, { payee: 'Payment: Home loan', category: 'Unallocated', out: '', in: '30' }, income))).toEqual({ transferAccountId: 'l' });
    expect(editBody(cashLeg, readWith(cashSide, { payee: 'Payment: Home loan', category: 'Groceries', out: '30' }, cashLeg))).toEqual({ transferAccountId: 'l' });
  });
  it('asks for a category when a loan payment becomes a transfer with a tracking account, its box starting empty', () => {
    expect(formFromTransaction(loanCashLeg, (c) => labelFor(cats, c)).category).toBe('');
    expect(readEntry(form({ payee: 'Transfer: Home', category: '', out: '30' }), cats, false, columnsOf(loanCashLeg), true, [], { ...cashSide, payeeMustExist: true }))
      .toEqual({ error: 'Choose a category for this transfer.', field: 'category' });
    expect(editBody(loanCashLeg, readWith(cashSide, { payee: 'Transfer: Home', category: 'Groceries', out: '30' }, loanCashLeg))).toEqual({ transferAccountId: 'h', categoryId: 'g' });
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
    expect(findOption(ctx.payees ?? [], 'Payment: Visa')?.transfer).toEqual({ accountId: 'c', carriesEffect: false, payment: true, fixedCategoryId: 'cp' });
    expect(findOption(payeeOptions(accounts, 'c', []), 'Payment: Everyday')?.transfer?.fixedCategoryId).toBe('cp');
    const e = readEntry(form({ payee: 'Payment: Visa', category: 'Groceries' }), cats, true, null, true, [], ctx);
    if ('error' in e) throw new Error(e.error);
    expect(createBody('e', e)).toEqual({ accountId: 'e', date: '2026-12-10', amountCents: -1250, transferAccountId: 'c' });
  });
  it('gives a loan payment the loan\'s payment category to show, from either side', () => {
    expect(findOption(payeeOptions(accounts, 'e', []), 'Payment: Home loan')?.transfer?.fixedCategoryId).toBe('rp');
    expect(findOption(payeeOptions(accounts, 'l', []), 'Payment: Everyday')?.transfer?.fixedCategoryId).toBe('rp');
  });

  describe('the greyed words in a payment\'s Category cell, and the line saying what Save changes (fixedCategoryText, fixedCategoryNote)', () => {
    const cashSide = payeeOptions(accounts, 'e', []);
    const target = (label: string) => findOption(cashSide, label)?.transfer;
    const nameOf = (c: Parameters<typeof labelFor>[1]) => labelFor(cats, c);
    // `gives`: the server says a hand write stores the loan's payment category (onWriteCategoryId, TransactionShape.LoanPaymentOnWrite).
    const fixedEffect = (categoryId: string | null, categoryName: string | null, isIncome = false, gives = false) =>
      ({ categoryId, categoryName, isIncome, fixed: true, onWriteCategoryId: gives ? 'rp' : null, onWriteCategoryName: gives ? 'Home loan repayment' : null, paymentCategoryId: null, paymentCategoryName: null, paymentCategoryHidden: false });
    const storedTo = (accountId: string, effect: ReturnType<typeof fixedEffect> | null) => ({ transferAccountId: accountId, transferCategory: effect });
    // [what, Payee answer, the stored row, the words, the line]
    const cases: [string, string, Parameters<typeof fixedCategoryText>[1], string | null, string | null][] = [
      ['a new card payment', 'Payment: Visa', undefined, 'Card payment', null],
      ['a new loan payment', 'Payment: Home loan', undefined, 'Home loan repayment', null],
      ['a stored loan payment in its payment category', 'Payment: Home loan', storedTo('l', fixedEffect('rp', 'Home loan repayment', false, true)), 'Home loan repayment', null],
      ['a stored loan payment in another category that a write gives the payment category', 'Payment: Home loan', storedTo('l', fixedEffect('g', 'Groceries', false, true)),
        'Home loan repayment', 'Was Groceries. Save gives it Home loan repayment.'],
      ['a stored income redraw that a write gives the payment category', 'Payment: Home loan', storedTo('l', fixedEffect(null, null, true, true)),
        'Home loan repayment', 'Was Unallocated. Save gives it Home loan repayment.'],
      ['a stored loan payment holding nothing that a write gives the payment category', 'Payment: Home loan', storedTo('l', fixedEffect(null, null, false, true)),
        'Home loan repayment', 'Had no category. Save gives it Home loan repayment.'],
      ['a reconciled loan payment in another category, which a write keeps', 'Payment: Home loan', storedTo('l', fixedEffect('g', 'Groceries')), 'Groceries', null],
      ['a kept category the server names not', 'Payment: Home loan', storedTo('l', fixedEffect('g', null)), 'Groceries', null],
      ['a reconciled income redraw, which a write keeps', 'Payment: Home loan', storedTo('l', fixedEffect(null, null, true)), 'Unallocated', null],
      ['a closed loan\'s payment holding nothing, which a write keeps', 'Payment: Home loan', storedTo('l', fixedEffect(null, null)), '', null],
      ['a stored payment to another account', 'Payment: Home loan', storedTo('c', fixedEffect('cp', 'Visa')), 'Home loan repayment', null],
      ['a stored card payment', 'Payment: Visa', storedTo('c', fixedEffect('cp', 'Visa')), 'Visa', null],
      ['a transfer with a tracking account', 'Transfer: Home', undefined, null, null],
      ['a transfer with no budget effect', 'Transfer: Savings', undefined, null, null],
    ];
    for (const [what, payee, stored, words, line] of cases) {
      it(what, () => {
        expect(fixedCategoryText(target(payee), stored, nameOf)).toBe(words);
        expect(fixedCategoryNote(target(payee), stored, nameOf)).toBe(line);
      });
    }
    it('says nothing for an ordinary row', () => {
      expect(fixedCategoryText(undefined, undefined, nameOf)).toBeNull();
      expect(fixedCategoryNote(undefined, undefined, nameOf)).toBeNull();
    });
  });
});

describe('a stored row on a hidden category', () => {
  // `options` offers Unallocated, Groceries and Fuel; 'old' and 'rp' are hidden, so the box does not offer them.
  const plain = tx({ categoryId: 'old', categoryName: 'Old fuel' });
  const accounts = [acct('e', 'Everyday'), acct('l', 'Car loan', { group: 'loan', paymentCategoryId: 'rp', isClosed: true })];
  // A closed loan: a hand write keeps what is stored, so the server sends no category a write would give it.
  const effect = { categoryId: 'rp', categoryName: 'Car loan', isIncome: false, fixed: true, onWriteCategoryId: null, onWriteCategoryName: null, paymentCategoryId: null, paymentCategoryName: null, paymentCategoryHidden: false };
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
  it('shows a payment to a closed loan its hidden payment category as words, with no box, from the cash leg and from the loan\'s', () => {
    // A loan payment's category is fixed (owner, 4 December 2026): no extra answer, and a note-only save sends only the note.
    expect(hiddenRowOptions(cashLeg, options)).toEqual([]);
    expect(noteOnly(cashLeg)).toEqual({ category: '', body: { memo: 'note' } });
    expect(noteOnly(loanLeg, false)).toEqual({ category: '', body: { memo: 'note' } });
    const transfer = findOption(ctx(loanLeg).payees ?? [], 'Payment: Everyday')?.transfer;
    expect(fixedCategoryText(transfer, loanLeg, (c) => labelFor(options, c))).toBe('Car loan');
  });
  it('offers nothing extra for a category the box offers, a split, income, a row with none, or a card payment', () => {
    expect(hiddenRowOptions(tx({}), options)).toEqual([]);
    expect(hiddenRowOptions(stored({}), options)).toEqual([]);
    expect(hiddenRowOptions(tx({ categoryId: null, isIncome: true }), options)).toEqual([]);
    expect(hiddenRowOptions(tx({ categoryId: null }), options)).toEqual([]);
    expect(hiddenRowOptions(tx({ transferAccountId: 'c', categoryId: null, transferCategory: { categoryId: 'cp', categoryName: 'Visa', isIncome: false, fixed: true, onWriteCategoryId: null, onWriteCategoryName: null, paymentCategoryId: null, paymentCategoryName: null, paymentCategoryHidden: false } }), options)).toEqual([]);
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

describe('a lone transfer leg in the edit row (owner, 5 December 2026)', () => {
  const lone = tx({ payeeId: null, payeeName: null, categoryId: null, categoryName: null, transferAccountId: 's', loneLeg: true, needsCategory: true });

  it('opens as the ordinary row it is: no payee, no category', () => {
    expect(payeeTextFor(payees, lone)).toBe('');
    expect(formFromTransaction(lone, (c) => labelFor(options, c), payeeTextFor(payees, lone))).toMatchObject({ payee: '', category: '' });
  });

  it('a category with Payee left empty sends the category alone: its stored transfer is left as it is', () => {
    const e = read2(form({ payee: '', category: 'Groceries' }), columnsOf(lone));
    expect(editBody(lone, e)).toEqual({ categoryId: 'g' });
  });

  it('a payee named in Payee makes it an ordinary row: the transfer cleared and the payee sent', () => {
    const e = read2(form({ payee: 'Corner shop', category: 'Groceries' }), columnsOf(lone));
    expect(editBody(lone, e)).toEqual({ transferAccountId: null, payeeName: 'Corner shop', categoryId: 'g' });
  });

  it('naming its account again in Payee makes the transfer whole, even though it is the account it names', () => {
    const e = read2(form({ payee: 'Transfer: Savings', category: '' }), columnsOf(lone));
    expect(editBody(lone, e)).toEqual({ transferAccountId: 's' });
  });

  it('opens on its own category, hidden or not, as an ordinary row does', () => {
    const withCategory = { ...lone, categoryId: 'g', categoryName: 'Groceries', needsCategory: false };
    expect(formFromTransaction(withCategory, (c) => labelFor(options, c), payeeTextFor(payees, withCategory)).category).toBe('Groceries');
    const hiddenOne = { ...lone, categoryId: 'h', categoryName: 'Old hobby', needsCategory: false };
    expect(hiddenRowOptions(hiddenOne, options).map((o) => o.label)).toEqual(['Old hobby (hidden)']);
  });

  it('becoming a split sends its lines alone, nothing about a category it never had or its transfer', () => {
    const e = read2(form({ payee: '', category: 'Split', lines: [{ ...newLine('Groceries'), out: '12.50' }] }), columnsOf(lone));
    expect(editBody(lone, e)).toEqual({ splits: [{ categoryId: 'g', amountCents: -1250 }] });
  });

  it('says what it is and what answers it, naming the Payee answer that makes the transfer whole', () => {
    expect(loneLegNote('Transfer: Savings')).toBe(
      'The other side of this transfer is missing, so it counts as an ordinary transaction. Choose a category for it, or choose Transfer: Savings in Payee to make the transfer whole.');
  });
});
