import { describe, expect, it } from 'vitest';
import {
  columnsOf, transferCarriesEffect, createBody, editBody, entryOptions, formFromTransaction, hiddenLineOptions, labelFor, MISSING_CATEGORY, newLine, plainRowTakesNoCategory, readEntry, leftToSplit, leftToSplitText,
  type Entry, type EntryForm, type LineForm,
} from './entry';
import type { Account, Transaction } from '../api/types';

const acct = (id: string, name: string, over: Partial<Account> = {}): Account => ({
  id, budgetId: 'b1', name, group: 'cash', trackingKind: null, balanceCents: 0, clearedBalanceCents: 0, isClosed: false, hasTransactions: true,
  attentionCount: 0, paymentCategoryId: null, lastReconciledAt: null, loan: null, ...over,
});
const options = entryOptions(
  [{ value: '__u', label: 'Unallocated', unallocated: true }, { value: 'g', label: 'Groceries' }, { value: 'f', label: 'Fuel' }],
  [acct('e', 'Everyday'), acct('s', 'Savings'), acct('old', 'Old', { isClosed: true })], 'e',
);
const form = (over: Partial<EntryForm>): EntryForm => ({ date: '2026-12-10', payee: 'Corner shop', category: 'Groceries', memo: '', out: '12.50', in: '', lines: [], ...over });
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
  undoStepId: null, ...over,
});

describe('entryOptions', () => {
  it('offers categories, Unallocated and a transfer to each other open account', () => {
    expect(options.map((o) => o.label)).toEqual(['Unallocated', 'Groceries', 'Fuel', 'Split', 'Transfer: Savings']);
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
  it('lets a plain row on a loan go without a category, and no other kind of account', () => {
    expect(plainRowTakesNoCategory('loan')).toBe(true);
    for (const group of ['cash', 'credit', 'tracking', undefined] as const) expect(plainRowTakesNoCategory(group), String(group)).toBe(false);
    expect(plainRowTakesNoCategory('loan', { transferAccountId: null })).toBe(true);
    // A transfer being edited: an empty box is unanswered, so it is refused rather than sent as "no longer a transfer".
    expect(plainRowTakesNoCategory('loan', { transferAccountId: 'bills' })).toBe(false);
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
});

describe('formFromTransaction', () => {
  it('fills the edit row from a transaction', () => {
    const t = tx({ transferAccountId: 's', categoryId: null, payeeName: null, amountCents: 5000 });
    expect(formFromTransaction(t, (c) => labelFor(options, c))).toEqual({ date: '2026-12-10', payee: '', category: 'Transfer: Savings', memo: '', out: '', in: '50.00', lines: [], storedLines: 0 });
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
    expect(readEntry(splitForm([{ category: 'Transfer: Savings', out: '30' }]), options)).toEqual({ error: 'Line 1: Choose a category from the list.', field: 'category', line: 0 });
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
    expect(as('Transfer: Savings')).toEqual({ splits: [], transferAccountId: 's' });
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
  ], [acct('e', 'Everyday'), acct('s', 'Savings')], 'e');
  const choiceOfLabel = (label: string) => clash.find((o) => o.label === label)?.choice;

  it('never gives two answers the same label, case ignored', () => {
    const labels = clash.map((o) => o.label.toLowerCase());
    expect(new Set(labels).size).toBe(labels.length);
  });
  it('keeps a reserved word for its own answer and shows a category that takes one with its group', () => {
    expect(choiceOfLabel('Split')).toEqual({ kind: 'split' });
    expect(choiceOfLabel('Unallocated')).toEqual({ kind: 'income' });
    expect(choiceOfLabel('Transfer: Savings')).toEqual({ kind: 'transfer', accountId: 's' });
    expect(choiceOfLabel('Split (Bills)')).toEqual({ kind: 'category', id: 'sp' });
    expect(choiceOfLabel('split (Home)')).toEqual({ kind: 'category', id: 'sp2' });
    expect(choiceOfLabel('unallocated (Odd)')).toEqual({ kind: 'category', id: 'ua' });
    expect(choiceOfLabel('Transfer: Savings (Odd)')).toEqual({ kind: 'category', id: 'ts' });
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
  for (const a of groups) for (const b of groups) {
    it(`${a} to ${b}: ${serverSaysEffect[`${a}-${b}`] ? 'carries one' : 'carries none'}`, () => {
      expect(transferCarriesEffect(a, b)).toBe(serverSaysEffect[`${a}-${b}`]);
      const opts = entryOptions([], [acct('x', 'This', { group: a }), acct('y', 'That', { group: b })], 'x');
      expect(opts.find((o) => o.choice.kind === 'transfer')?.carriesEffect).toBe(serverSaysEffect[`${a}-${b}`]);
    });
  }
  it('may carry one when the row\'s own account is not known, so nothing is cleared on a guess', () => {
    expect(transferCarriesEffect(undefined, 'cash')).toBe(true);
  });
});

describe('a transfer and its category', () => {
  const withLoan = entryOptions(
    [{ value: '__u', label: 'Unallocated', unallocated: true }, { value: 'g', label: 'Groceries' }],
    [acct('e', 'Everyday'), acct('s', 'Savings'), acct('l', 'Home loan', { group: 'loan' })], 'e',
  );
  const loanSide = entryOptions(
    [{ value: '__u', label: 'Unallocated', unallocated: true }, { value: 'g', label: 'Groceries' }],
    [acct('e', 'Everyday'), acct('l', 'Home loan', { group: 'loan' })], 'l',
  );
  const readWith = (opts: typeof withLoan, over: Partial<EntryForm>, from: Transaction) => {
    const r = readEntry(form(over), opts, false, columnsOf(from));
    if ('error' in r) throw new Error(r.error);
    return r;
  };
  it('clears the category and income a transfer carried when it becomes a split, from either leg', () => {
    const lines = [line({ category: 'Groceries', out: '30' })];
    const cashLeg = tx({ amountCents: -3000, transferAccountId: 'l', categoryId: 'g', payeeName: null });
    expect(editBody(cashLeg, readWith(withLoan, { category: 'Split', out: '30', lines }, cashLeg)))
      .toMatchObject({ splits: [{ categoryId: 'g', amountCents: -3000 }], transferAccountId: null, categoryId: null, isIncome: false });
    const loanLeg = tx({ accountId: 'l', amountCents: 3000, transferAccountId: 'e', categoryId: null, payeeName: null });
    expect(editBody(loanLeg, readWith(loanSide, { category: 'Split', out: '', in: '30', lines: [line({ category: 'Groceries', in: '30' })] }, loanLeg)))
      .toMatchObject({ transferAccountId: null, categoryId: null, isIncome: false });
  });
  it('clears a category or income when a row becomes a transfer with no budget effect', () => {
    const row = tx({ amountCents: -3000 });
    expect(editBody(row, readWith(withLoan, { category: 'Transfer: Savings', payee: '', out: '30' }, row)))
      .toEqual({ transferAccountId: 's', categoryId: null });
    const income = tx({ amountCents: 3000, categoryId: null, isIncome: true });
    expect(editBody(income, readWith(withLoan, { category: 'Transfer: Savings', payee: '', out: '', in: '30' }, income)))
      .toEqual({ transferAccountId: 's', isIncome: false });
  });
  it('clears what a transfer that carried an effect had when it becomes one with none, from either leg', () => {
    const withCash = entryOptions(
      [{ value: 'g', label: 'Groceries' }],
      [acct('e', 'Everyday'), acct('s', 'Savings'), acct('l', 'Home loan', { group: 'loan' }), acct('h', 'Home', { group: 'tracking' })], 'e',
    );
    const cashLeg = tx({ amountCents: -3000, transferAccountId: 'l', categoryId: 'g', payeeName: null });
    expect(editBody(cashLeg, readWith(withCash, { category: 'Transfer: Savings', payee: '', out: '30' }, cashLeg)))
      .toEqual({ transferAccountId: 's', categoryId: null, isIncome: false });
    const fromLoan = entryOptions([{ value: 'g', label: 'Groceries' }],
      [acct('e', 'Everyday'), acct('l', 'Home loan', { group: 'loan' }), acct('h', 'Home', { group: 'tracking' })], 'l');
    const loanLeg = tx({ accountId: 'l', amountCents: 3000, transferAccountId: 'e', categoryId: null, payeeName: null });
    expect(editBody(loanLeg, readWith(fromLoan, { category: 'Transfer: Home', payee: '', out: '', in: '30' }, loanLeg)))
      .toEqual({ transferAccountId: 'h', categoryId: null, isIncome: false });
  });
  it('clears nothing on a guess when the row\'s own account is not known', () => {
    const unknown = entryOptions([{ value: 'g', label: 'Groceries' }], [acct('s', 'Savings')], 'gone');
    expect(unknown.find((o) => o.choice.kind === 'transfer')?.carriesEffect).toBe(true);
    const row = tx({ accountId: 'gone', amountCents: -3000 });
    expect(editBody(row, readWith(unknown, { category: 'Transfer: Savings', payee: '', out: '30' }, row))).toEqual({ transferAccountId: 's' });
  });
  it('keeps the category of a row that becomes a transfer to a loan, which carries it', () => {
    const row = tx({ amountCents: -3000 });
    expect(editBody(row, readWith(withLoan, { category: 'Transfer: Home loan', payee: '', out: '30' }, row))).toEqual({ transferAccountId: 'l' });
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
