import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';
import { FIXTURE_MONTH } from './seed';
import type { BudgetCategory, BudgetMonth, UpdateTransactionRequest } from '../types';

const home = () => createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);
const find = (m: BudgetMonth, id: string): BudgetCategory => {
  const c = m.groups.flatMap((g) => g.categories).flatMap((x) => [x, ...x.items]).find((x) => x.id === id);
  if (!c) throw new Error('missing');
  return c;
};

// Three places the invented server once answered differently from the real one, so a web test could pass on behaviour
// the app does not have. Each answers here as the server does, in its status and words.
describe('the fixtures answer as the server does', () => {
  // TransactionShape.Check, HandNew: a transfer between cash and a tracking account carries a budget effect on its cash leg,
  // so it needs a category from whichever side it is entered (TransactionRules.ChooseCategory). A loan payment takes the
  // loan's payment category (below).
  it.each([
    ['cash to a tracking account', 'everyday', 'super-a'],
    ['a tracking account to cash', 'super-a', 'everyday'],
  ])('refuses a hand-entered transfer from %s with no category, and saves nothing', async (_, accountId, transferAccountId) => {
    const api = home();
    const before = (await api.getRegister(accountId, {})).transactions.length;
    await expect(api.createTransaction({ accountId, date: '2026-12-10', amountCents: -40000, transferAccountId }))
      .rejects.toMatchObject({ status: 400, message: 'Choose a category for this transaction.' });
    expect((await api.getRegister(accountId, {})).transactions.length).toBe(before);
  });

  // TransactionWriter.CreateAsync and TransactionShape (owner, 4 December 2026): a loan payment, either way, takes the loan's
  // payment category on its cash leg; any other category, or income, is refused with the server's code and words.
  it.each([
    ['cash to a loan', 'bills', 'mortgage', -40000],
    ['a loan to cash (a redraw)', 'mortgage', 'bills', -40000],
    ['cash from a loan (a redraw)', 'bills', 'mortgage', 40000],
  ])('gives a hand-entered loan payment from %s the loan\'s payment category, and refuses any other', async (_, accountId, transferAccountId, amountCents) => {
    const api = home();
    const made = await api.createTransaction({ accountId, date: '2026-12-10', amountCents, transferAccountId });
    expect(made.transferCategory).toEqual({
      categoryId: 'homeloan', categoryName: 'Home loan repayment', isIncome: false, fixed: true, onWriteCategoryId: 'homeloan', onWriteCategoryName: 'Home loan repayment',
      paymentCategoryId: 'homeloan', paymentCategoryName: 'Home loan repayment', paymentCategoryHidden: false,
    });
    const before = (await api.getRegister(accountId, {})).transactions.length;
    for (const extra of [{ categoryId: 'groceries' }, { isIncome: true }]) {
      await expect(api.createTransaction({ accountId, date: '2026-12-10', amountCents, transferAccountId, ...extra }))
        .rejects.toMatchObject({ status: 400, code: 'loan_payment_category', message: "A payment to or from a loan always uses the loan's payment category, so it takes no other category or income." });
    }
    for (const change of [{ categoryId: 'groceries' }, { categoryId: null }, { isIncome: true }]) {
      await expect(api.updateTransaction(made.id, change)).rejects.toMatchObject({ status: 400, code: 'loan_payment_category', message: "A payment to or from a loan always uses the loan's payment category, so it takes no other category or income." });
    }
    expect((await api.getRegister(accountId, {})).transactions.length).toBe(before);
  });

  // TransactionWriter.EditAsync and BulkAsync: a tick, a bulk clear or any edit is a hand write, so a stored loan payment
  // with another category, income or none takes the loan's payment category on its cash leg, from either leg.
  it('gives a stored loan payment the payment category when it is ticked, bulk cleared, bulk uncleared or edited', async () => {
    const api = createFixtureApi({
      signedIn: true,
      importedTransfers: [
        { budgetId: FIXTURE_BUDGET_ID, accountId: 'bills', transferAccountId: 'mortgage', date: '2026-12-13', amountCents: -1000 },
        { budgetId: FIXTURE_BUDGET_ID, accountId: 'bills', transferAccountId: 'mortgage', date: '2026-12-14', amountCents: 2000, isIncome: true },
        { budgetId: FIXTURE_BUDGET_ID, accountId: 'bills', transferAccountId: 'mortgage', date: '2026-12-15', amountCents: -3000, categoryId: 'groceries' },
        { budgetId: FIXTURE_BUDGET_ID, accountId: 'bills', transferAccountId: 'mortgage', date: '2026-12-16', amountCents: -4000, categoryId: 'groceries', state: 'cleared' },
      ],
    }).forBudget(FIXTURE_BUDGET_ID);
    const legOn = async (accountId: string, date: string) => {
      const t = (await api.getRegister(accountId, {})).transactions.find((x) => x.date === date && x.transferAccountId);
      if (!t) throw new Error('missing');
      return t;
    };
    await api.updateTransaction((await legOn('mortgage', '2026-12-13')).id, { state: 'cleared' });
    await api.bulkTransactions({ ids: [(await legOn('mortgage', '2026-12-14')).id], action: 'clear' });
    await api.updateTransaction((await legOn('mortgage', '2026-12-15')).id, { memo: 'December' });
    await api.bulkTransactions({ ids: [(await legOn('bills', '2026-12-16')).id], action: 'unclear' });
    for (const date of ['2026-12-13', '2026-12-14', '2026-12-15', '2026-12-16']) expect(await legOn('bills', date)).toMatchObject({ categoryId: 'homeloan', isIncome: false });
  });

  // TransactionShape.LoanPaymentOnWrite (review B1, A1): a hand write keeps what a reconciled cash leg or a closed loan's
  // payment holds, and the reconciled cash leg is not touched; naming the payment category itself still changes it.
  it.each([['tick'], ['approve'], ['memo'], ['bulkClear'], ['bulkUnclear']])('keeps the income on a reconciled cash leg on a %s from the loan leg', async (action) => {
    const api = createFixtureApi({
      signedIn: true,
      importedTransfers: [{ budgetId: FIXTURE_BUDGET_ID, accountId: 'bills', transferAccountId: 'mortgage', date: '2026-12-17', amountCents: 6000, isIncome: true, state: 'cleared',
        otherNeedsApproval: action === 'approve' }],
    }).forBudget(FIXTURE_BUDGET_ID);
    const legOn = async (accountId: string) => {
      const t = (await api.getRegister(accountId, {})).transactions.find((x) => x.date === '2026-12-17' && x.transferAccountId);
      if (!t) throw new Error('missing');
      return t;
    };
    const bills = (await api.listAccounts()).find((a) => a.id === 'bills');
    await api.reconcileAccount('bills', { bankBalanceCents: bills?.clearedBalanceCents ?? 0, addBalancingTransaction: false });
    expect((await legOn('bills')).state).toBe('reconciled');
    const loanLeg = await legOn('mortgage');
    if (action === 'bulkUnclear') await api.updateTransaction(loanLeg.id, { state: 'cleared' });
    if (action === 'tick') await api.updateTransaction(loanLeg.id, { state: 'cleared' });
    if (action === 'approve') await api.updateTransaction(loanLeg.id, { approveIfReady: true } as UpdateTransactionRequest);
    if (action === 'memo') await api.updateTransaction(loanLeg.id, { memo: 'noted' });
    if (action === 'bulkClear') await api.bulkTransactions({ ids: [loanLeg.id], action: 'clear' });
    if (action === 'bulkUnclear') await api.bulkTransactions({ ids: [loanLeg.id], action: 'unclear' });
    expect(await legOn('bills')).toMatchObject({ categoryId: null, isIncome: true, state: 'reconciled', transferCategory: { onWriteCategoryId: null } });
    await expect(api.updateTransaction(loanLeg.id, { categoryId: 'groceries' })).rejects.toMatchObject({ status: 400, code: 'loan_payment_category' });
    await api.updateTransaction(loanLeg.id, { categoryId: 'homeloan' });
    expect(await legOn('bills')).toMatchObject({ categoryId: 'homeloan', isIncome: false, state: 'reconciled' });
  });

  it('keeps the payment of a closed loan as it is stored on a note edit, and says a write gives the payment category only on an open loan', async () => {
    const api = createFixtureApi({
      signedIn: true,
      importedTransfers: [{ budgetId: FIXTURE_BUDGET_ID, accountId: 'bills', transferAccountId: 'mortgage', date: '2026-12-18', amountCents: 6000, isIncome: true }],
    }).forBudget(FIXTURE_BUDGET_ID);
    const cashLeg = async () => {
      const t = (await api.getRegister('bills', {})).transactions.find((x) => x.date === '2026-12-18' && x.transferAccountId);
      if (!t) throw new Error('missing');
      return t;
    };
    expect((await cashLeg()).transferCategory).toMatchObject({ onWriteCategoryId: 'homeloan', onWriteCategoryName: 'Home loan repayment' });
    // Closing needs a zero balance: a plain row on the loan pays it off first.
    const owing = (await api.listAccounts()).find((a) => a.id === 'mortgage')?.balanceCents ?? 0;
    await api.createTransaction({ accountId: 'mortgage', date: '2026-12-19', amountCents: -owing, payeeName: 'Paid off' });
    await api.closeAccount('mortgage');
    expect((await cashLeg()).transferCategory).toMatchObject({ onWriteCategoryId: null });
    await api.updateTransaction((await cashLeg()).id, { memo: 'noted' });
    expect(await cashLeg()).toMatchObject({ categoryId: null, isIncome: true, memo: 'noted' });
  });

  it('still saves a transfer with no budget effect, and a cash-to-loan transfer that has a category, with no category refusal', async () => {
    const api = home();
    await expect(api.createTransaction({ accountId: 'everyday', date: '2026-12-10', amountCents: -1000, transferAccountId: 'offset' }))
      .resolves.toMatchObject({ transferAccountId: 'offset' });
    await expect(api.createTransaction({ accountId: 'bills', date: '2026-12-10', amountCents: -40000, transferAccountId: 'mortgage', categoryId: 'homeloan' }))
      .resolves.toMatchObject({ transferAccountId: 'mortgage' });
  });

  // TransactionWriter.UpdateAsync: approveIfReady decides the state itself, so it is refused beside cleared as well as state.
  it('refuses approveIfReady beside cleared, as it does beside state, and changes nothing', async () => {
    const api = home();
    const grocer = (await api.getRegister('everyday', {})).transactions.find((t) => t.payeeName === 'Harvest Lane Grocer');
    if (!grocer) throw new Error('missing');
    const body = { categoryId: 'groceries', state: 'cleared', approveIfReady: true } as unknown as UpdateTransactionRequest;
    await expect(api.updateTransaction(grocer.id, body))
      .rejects.toMatchObject({ status: 400, message: 'Send approveIfReady without cleared or state: it decides the state itself.' });
    const after = (await api.getRegister('everyday', {})).transactions.find((t) => t.id === grocer.id);
    expect([after?.state, after?.needsApproval, after?.categoryId]).toEqual([grocer.state, grocer.needsApproval, grocer.categoryId]);
  });

  // BudgetMonthShaper.LeafFigures: underfunded is read only from a need's allocation target; a leaf with no need reads 0
  // whatever is allocated, a negative allocation included.
  it('reads a leaf with no need and a negative allocation as not underfunded', async () => {
    const c = find(await home().setAllocation(FIXTURE_MONTH, 'cardpay', -5000), 'cardpay');
    expect(c.figures).toMatchObject({ allocatedCents: -5000, underfundedCents: 0, status: 'covered' });
  });
});

// Round two (review of 3 December 2026, fixtures advisories): four more places the invented server answered differently.
describe('the fixtures answer as the server does, round two', () => {
  const grocerRow = async (api: ReturnType<typeof home>) => {
    const t = (await api.getRegister('everyday', {})).transactions.find((x) => x.payeeName === 'Harvest Lane Grocer');
    if (!t) throw new Error('missing');
    return t;
  };

  // TransactionWriter.UpdateAsync: unlock with other fields is Unlock and save (owner, 8 December 2026): the row is unlocked and the
  // edit saved in one write, and a refusal of the edit leaves it reconciled.
  const reconciledGrocer = async (api: ReturnType<typeof home>) => {
    const t = (await api.getRegister('everyday', {})).transactions.find((x) => x.payeeName === 'Harvest Lane Grocer' && x.state === 'reconciled');
    if (!t) throw new Error('missing');
    return t;
  };

  it('unlocks and saves an unlock sent beside a memo', async () => {
    const api = home();
    const before = await reconciledGrocer(api);
    expect(before.state).toBe('reconciled');
    const after = await api.updateTransaction(before.id, { unlock: true, memo: 'later' });
    expect([after.state, after.memo]).toEqual(['cleared', 'later']);
  });

  it('refuses an unlock beside approveIfReady and cleared in the edit’s words, and leaves the row reconciled', async () => {
    const api = home();
    const before = await grocerRow(api);
    await expect(api.updateTransaction(before.id, { unlock: true, approveIfReady: true, cleared: true } as unknown as UpdateTransactionRequest))
      .rejects.toMatchObject({ status: 400, message: 'Send approveIfReady without cleared or state: it decides the state itself.' });
    const after = await grocerRow(api);
    expect([after.state, after.memo, after.needsApproval]).toEqual([before.state, before.memo, before.needsApproval]);
  });

  it('leaves the row reconciled when Unlock and save’s edit is refused after the unlock', async () => {
    const api = home();
    const before = await reconciledGrocer(api);
    await expect(api.updateTransaction(before.id, { unlock: true, splits: [{ categoryId: 'groceries', amountCents: -1 }] })).rejects.toMatchObject({ status: 400 });
    const after = (await api.getRegister('everyday', {})).transactions.find((x) => x.id === before.id);
    expect([after?.state, after?.date]).toEqual(['reconciled', before.date]);
  });

  // ReconciledLock.RequireForEdit: a change to a locked field is refused with its code and words naming the fields.
  it('words the lock’s refusal as the server does', async () => {
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    const source = fs.readFileSync(`${cwd}/../Api/Transactions/ReconciledLock.cs`, 'utf8');
    expect(source).toContain('public const string Code = "reconciled_locked";');
    expect(source).toContain('is reconciled. Saving changes its {list}, so it will be unlocked and go back to cleared, and the account will need reconciling again.');
    expect(source).toContain('"This transaction"');
    const api = home();
    const row = await reconciledGrocer(api);
    await expect(api.updateTransaction(row.id, { amountCents: -1 })).rejects.toMatchObject({
      status: 409, code: 'reconciled_locked',
      message: 'Harvest Lane Grocer is reconciled. Saving changes its amount, so it will be unlocked and go back to cleared, and the account will need reconciling again.',
    });
  });

  it('refuses an unlock that is not true with the server’s words', async () => {
    const api = home();
    const row = await grocerRow(api);
    await expect(api.updateTransaction(row.id, { unlock: false } as unknown as UpdateTransactionRequest))
      .rejects.toMatchObject({ status: 400, message: 'unlock can only be true.' });
  });

  // TransactionShape.CheckCategoryPresent: a transfer is as settled as its more settled leg, whichever leg the request names.
  // A tracking account: a loan payment never loses its category by hand (owner, 4 December 2026).
  it.each([
    ['cash', 'super-a'],
    ['tracking', 'bills'],
  ])('refuses taking the category off a transfer from its uncleared %s leg while the other leg is cleared', async (_, cleared) => {
    const api = home();
    await api.createTransaction({ accountId: 'bills', date: '2026-12-12', amountCents: -40000, transferAccountId: 'super-a', categoryId: 'homeloan' });
    const legOn = async (accountId: string, other: string) => {
      const t = (await api.getRegister(accountId, {})).transactions.find((x) => x.transferAccountId === other && x.date === '2026-12-12');
      if (!t) throw new Error('missing');
      return t;
    };
    const [clearedLeg, editedLeg] = cleared === 'super-a'
      ? [await legOn('super-a', 'bills'), await legOn('bills', 'super-a')]
      : [await legOn('bills', 'super-a'), await legOn('super-a', 'bills')];
    await api.updateTransaction(clearedLeg.id, { state: 'cleared' });
    expect(editedLeg.state).toBe('uncleared');
    await expect(api.updateTransaction(editedLeg.id, { categoryId: null }))
      .rejects.toMatchObject({ status: 409, message: 'The other side of this transfer is cleared, so it needs a category.' });
    expect((await legOn('bills', 'super-a')).categoryId).toBe('homeloan');
  });

  // TransactionShape.Check on a new row by hand: the category is checked (income, exists, a leaf, not a payment category on
  // a card) before the transfer rules, and only a cash account receives income.
  it.each([
    ['income with a category', { accountId: 'everyday', categoryId: 'groceries', isIncome: true }, 'Income goes to Unallocated, so it takes no category.'],
    ['an unknown category', { accountId: 'everyday', categoryId: 'no-such-category' }, 'There is no category with id no-such-category.'],
    ['a category that holds line items', { accountId: 'everyday', categoryId: 'utilities' }, 'Utilities holds line items. Choose one of its line items instead.'],
    ['a payment category on a card', { accountId: 'card', categoryId: 'homeloan' }, 'Home loan repayment is a payment category. Spending on a card must use a normal category.'],
    ['income on a card', { accountId: 'card', isIncome: true }, 'Only a cash account receives income.'],
  ])('refuses a new row with %s in the server’s words, and saves nothing', async (_, fields, message) => {
    const api = home();
    const before = (await api.getRegister(fields.accountId, {})).transactions.length;
    await expect(api.createTransaction({ date: '2026-12-10', amountCents: -1000, payeeName: 'Parity Shop', ...fields }))
      .rejects.toMatchObject({ status: 400, message });
    expect((await api.getRegister(fields.accountId, {})).transactions.length).toBe(before);
  });

  it('refuses an edit to an unknown category or one that holds line items in the server’s words', async () => {
    const api = home();
    const row = await grocerRow(api);
    await expect(api.updateTransaction(row.id, { categoryId: 'no-such-category' }))
      .rejects.toMatchObject({ status: 400, message: 'There is no category with id no-such-category.' });
    await expect(api.updateTransaction(row.id, { categoryId: 'utilities' }))
      .rejects.toMatchObject({ status: 400, message: 'Utilities holds line items. Choose one of its line items instead.' });
    expect((await grocerRow(api)).categoryId).toBe(row.categoryId);
  });

  // LoanRepaymentBill.SyncAsync on a new loan: its payment category (Critical, CategoryRules) gets a top up need by a date
  // from the terms, monthly on the next-due date's day or every one or two weeks from it, starting on that date.
  it('gives a new loan’s payment category its repayment as a need by a date, and makes it Critical', async () => {
    const api = home();
    const loan = await api.createAccount({
      name: 'Car loan', group: 'loan', openingCents: -1500000, asAt: '2026-12-01',
      loan: { rateBasisPoints: 750, repaymentCents: 45000, frequency: 'monthly', nextDue: '2026-12-20', offsetAccountId: null },
    });
    const categoryId = loan.paymentCategoryId ?? '';
    const need = await api.getNeed(categoryId);
    expect(need).toMatchObject({
      kind: 'byDate', amountCents: 45000, mode: 'topUp', priority: 'critical',
      byDate: { nextDue: '2026-12-20', repeat: 'months', everyMonths: 1, dayOfMonth: 20, isActive: true },
      loan: { isRepayment: true, followsLoan: true, amountFollows: true, scheduleFollows: true },
    });
    const item = (await api.listScheduledItems()).find((s) => s.categoryId === categoryId);
    expect(item).toMatchObject({ kind: 'bill', name: 'Car loan', amountCents: 45000, startDate: '2026-12-20', mode: 'topUp', nextDue: '2026-12-20' });
    expect(find(await api.getBudget(FIXTURE_MONTH, 'month', 'now'), categoryId).figures).toMatchObject({ monthNeededCents: 45000, underfundedCents: 45000 });
  });

  it('gives a new fortnightly loan a need by a date every two weeks from its next-due date', async () => {
    const api = home();
    const loan = await api.createAccount({
      name: 'Boat loan', group: 'loan', openingCents: -800000, asAt: '2026-12-01',
      loan: { rateBasisPoints: 900, repaymentCents: 12000, frequency: 'fortnightly', nextDue: '2026-12-12', offsetAccountId: null },
    });
    const item = (await api.listScheduledItems()).find((s) => s.categoryId === loan.paymentCategoryId);
    expect(item).toMatchObject({ amountCents: 12000, startDate: '2026-12-12', nextDue: '2026-12-12', schedule: { pattern: 'everyNWeeks', anchor: '2026-12-12', everyN: 2 } });
    expect((await api.getNeed(loan.paymentCategoryId ?? '')).byDate).toMatchObject({ repeat: 'keep', stored: { offered: false, words: 'Every 2 weeks' } });
  });

  // BudgetSnapshot.BuildNeeds: a category whose need by a date is deleted has no need, so its Needed reads 0.
  it('reads Needed 0 once a category’s need by a date is deleted', async () => {
    const api = home();
    expect(find(await api.getBudget(FIXTURE_MONTH, 'month', 'now'), 'streaming').figures.monthNeededCents).toBe(2299);
    await api.deleteScheduledItem('si-streaming');
    const after = find(await api.getBudget(FIXTURE_MONTH, 'month', 'now'), 'streaming');
    expect(after.need).toBeNull();
    expect(after.figures).toMatchObject({ neededCents: 0, monthNeededCents: 0, underfundedCents: 0, planCents: 0 });
  });
});

// Round three: an edit is judged on the state it asks for (TransactionShape's HandEdit rule reads
// Stricter(draft state, other leg)), never on the stored state alone; the words still come from the stored state.
describe('the fixtures judge an edit on the state it asks for', () => {
  const rowOf = async (api: ReturnType<typeof home>, payeeName: string) => {
    const row = (await api.getRegister('everyday', {})).transactions.find((t) => t.payeeName === payeeName);
    if (!row) throw new Error('missing');
    return row;
  };
  const edit = (body: Record<string, unknown>) => body as unknown as UpdateTransactionRequest;

  it('refuses clearing an uncleared row while removing its category, and changes nothing', async () => {
    const api = home();
    const row = await rowOf(api, 'Corner Fruit Shop');
    await expect(api.updateTransaction(row.id, edit({ cleared: true, categoryId: null })))
      .rejects.toMatchObject({ status: 409, message: 'Choose a category before clearing this transaction.' });
    const after = await rowOf(api, 'Corner Fruit Shop');
    expect([after.state, after.categoryId]).toEqual(['uncleared', 'groceries']);
  });

  it('clears a row whose edit asks for it with cleared', async () => {
    const api = home();
    const row = await rowOf(api, 'Corner Fruit Shop');
    expect(await api.updateTransaction(row.id, edit({ cleared: true, memo: 'checked' }))).toMatchObject({ state: 'cleared', memo: 'checked' });
  });

  it('refuses state cleared on an uncategorised row in the server’s status and words', async () => {
    const api = home();
    const row = await rowOf(api, 'EFTPOS 4471 Bayside News');
    await expect(api.updateTransaction(row.id, { state: 'cleared' }))
      .rejects.toMatchObject({ status: 409, message: 'Choose a category before clearing this transaction.' });
    expect((await rowOf(api, 'EFTPOS 4471 Bayside News')).state).toBe('uncleared');
  });

  it('judges an approveIfReady save on the edited row: a category removed keeps it waiting, a category given clears it', async () => {
    const api = home();
    const evergas = await rowOf(api, 'Evergas');
    expect(await api.updateTransaction(evergas.id, { categoryId: null, approveIfReady: true }))
      .toMatchObject({ state: 'uncleared', needsApproval: true, categoryId: null });
    expect(await api.updateTransaction(evergas.id, { categoryId: 'gas', approveIfReady: true }))
      .toMatchObject({ state: 'cleared', needsApproval: false, categoryId: 'gas' });
  });
});

// TransactionRules.PlainRowTakesNoCategory, from the table of cases PlainRowTakesNoCategoryTests checks against the server:
// a plain row on an account of a group the table exempts is saved and cleared with no category; on any other it is refused
// in the server's words, both when typed in and when a cleared row loses its category.
describe('the fixtures let a plain row go without a category exactly where the server does', () => {
  const plainRowFiles = import.meta.glob<string>('../../register/plainRowTakesNoCategory.cases.json', { query: '?raw', import: 'default', eager: true });
  const plainRowCases: Record<string, boolean> = JSON.parse(Object.values(plainRowFiles)[0] ?? '').cases;
  const accountOf: Record<string, string> = { cash: 'everyday', credit: 'card', loan: 'mortgage', tracking: 'super-a' };
  it('covers every group in the table', () => {
    expect(Object.keys(accountOf).sort()).toEqual(Object.keys(plainRowCases).sort());
  });
  it.each(Object.entries(plainRowCases))('a plain row on a %s account (takes none: %s)', async (group, takesNone) => {
    const api = home();
    const accountId = accountOf[group] ?? '';
    const typed = api.createTransaction({ accountId, date: '2026-12-10', amountCents: -1000, payeeName: 'Plain Row Shop' });
    if (takesNone) {
      const made = await typed;
      expect(made).toMatchObject({ categoryId: null, needsCategory: false });
      await expect(api.updateTransaction(made.id, { state: 'cleared' })).resolves.toMatchObject({ state: 'cleared', categoryId: null });
      return;
    }
    await expect(typed).rejects.toMatchObject({ status: 400, message: 'Choose a category for this transaction.' });
    if (group === 'tracking') return;
    const kept = await api.createTransaction({ accountId, date: '2026-12-10', amountCents: -1000, payeeName: 'Plain Row Shop', categoryId: 'groceries', cleared: true });
    await expect(api.updateTransaction(kept.id, { categoryId: null }))
      .rejects.toMatchObject({ status: 409, message: 'This transaction is cleared, so it needs a category. Un-clear it before removing its category.' });
  });
});
