import { beforeEach, describe, expect, it, vi } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID, fixtureImageKind } from '.';
import type { Api, ApiError } from '../api';
import type { ScheduledItemRequest, SignInSettingsUpdate } from '../types';

function must<T>(v: T | undefined): T {
  if (v === undefined) throw new Error('missing fixture row');
  return v;
}
const signedIn = () => createFixtureApi({ signedIn: true });
/** The household budget of a signed-in fixture server. */
const home = () => signedIn().forBudget(FIXTURE_BUDGET_ID);
/**
 * The household budget with a transfer from Bills account to the home loan that an import brought across with no
 * category: hand entry refuses one (TransactionShape), so an import is the only way such a row arrives.
 */
const homeWithLoanTransfer = () => createFixtureApi({
  signedIn: true,
  importedTransfers: [{ budgetId: FIXTURE_BUDGET_ID, accountId: 'bills', transferAccountId: 'mortgage', date: '2026-12-10', amountCents: -40000 }],
}).forBudget(FIXTURE_BUDGET_ID);

describe('fixture api', () => {
  it('refuses data calls before sign-in and asks the app to redirect', async () => {
    const onUnauthorised = vi.fn();
    const api = createFixtureApi({ signedIn: false, onUnauthorised });
    await expect(api.forBudget(FIXTURE_BUDGET_ID).listAccounts()).rejects.toMatchObject({ status: 401 });
    expect(onUnauthorised).toHaveBeenCalled();
  });

  it('derives the Everyday balance from its transactions, matching the mock-up', async () => {
    const accounts = await home().listAccounts();
    const everyday = accounts.find((a) => a.id === 'everyday');
    expect(everyday?.balanceCents).toBe(481240);
    expect(everyday?.clearedBalanceCents).toBe(481240 - (-3460 - 6500 - 16730 - 1250 - 17130));
  });

  it('returns the register in the default order with the top row showing the balance', async () => {
    const register = await home().getRegister('everyday', {});
    const { transactions } = register;
    expect(transactions[0]?.state).toBe('uncleared');
    expect(transactions[0]?.runningBalanceCents).toBe(481240);
    expect(transactions.at(-1)?.isStartingBalance).toBe(true);
    // Real transactions only, as the server sends them (SPEC 4.15): no expected rows and no link fields.
    expect(Object.keys(register)).toEqual(['transactions']);
    expect(transactions.some((t) => 'scheduledItemId' in t || 'scheduledDate' in t || 'expectedAmountCents' in t)).toBe(false);
  });

  it('keeps the true running total when reconciled rows are filtered out', async () => {
    const { transactions } = await home().getRegister('everyday', { includeReconciled: false });
    expect(transactions.some((t) => t.state === 'reconciled')).toBe(false);
    expect(transactions[0]?.runningBalanceCents).toBe(481240);
  });

  it('will not clear a transaction that has no category, alone or in bulk', async () => {
    const api = home();
    const { transactions } = await api.getRegister('everyday', {});
    const nocat = must(transactions.find((t) => t.payeeName === 'EFTPOS 4471 Bayside News'));
    // As TransactionShape's hand-edit rule: 409 in the server's words (the fixture once answered an invented 400).
    await expect(api.updateTransaction(nocat.id, { state: 'cleared' }))
      .rejects.toMatchObject({ status: 409, message: 'Choose a category before clearing this transaction.' });
    const reconciled = must(transactions.find((t) => t.state === 'reconciled'));
    const evergas = must(transactions.find((t) => t.payeeName === 'Evergas'));
    const result = await api.bulkTransactions({ ids: [nocat.id, reconciled.id, evergas.id], action: 'clear' });
    expect(result).toEqual({
      changed: 1, skippedReconciled: 1, skippedNoCategory: 1, undoStepId: expect.any(String), deletedIds: [],
      unchanged: 0, skippedTransfers: 0, skippedSplits: 0, skippedStartingBalances: 0, skippedNoIncome: 0,
      // A clear says whether it left a past loan payment's allocations where they were (SPEC 4.4), as the server's answer does.
      allocationsStayed: false,
    });
  });

  it('counts each account\'s rows to approve or categorise, and the count falls as they are categorised and approved', async () => {
    const api = home();
    const count = async (id: string) => must((await api.listAccounts()).find((a) => a.id === id)).attentionCount;
    // Everyday: two rows from the bank with no category and one with a category, all waiting for approval.
    expect(await count('everyday')).toBe(3);
    expect(await count('bills')).toBe(0);
    const { transactions } = await api.getRegister('everyday', {});
    const grocer = must(transactions.find((t) => t.payeeName === 'Harvest Lane Grocer'));
    await api.updateTransaction(grocer.id, { categoryId: 'groceries' });
    expect(await count('everyday')).toBe(3);
    await api.updateTransaction(grocer.id, { state: 'cleared' });
    expect(await count('everyday')).toBe(2);
    const evergas = must(transactions.find((t) => t.payeeName === 'Evergas'));
    await api.bulkTransactions({ ids: [evergas.id], action: 'clear' });
    expect(await count('everyday')).toBe(1);
  });

  it('approves a waiting row on a save with approveIfReady only once it has a category, as the server does', async () => {
    const api = home();
    const count = async () => must((await api.listAccounts()).find((a) => a.id === 'everyday')).attentionCount;
    const { transactions } = await api.getRegister('everyday', {});
    const grocer = must(transactions.find((t) => t.payeeName === 'Harvest Lane Grocer'));
    const evergas = must(transactions.find((t) => t.payeeName === 'Evergas'));
    const still = await api.updateTransaction(grocer.id, { memo: 'ask about this', approveIfReady: true });
    expect([still.state, still.needsApproval]).toEqual(['uncleared', true]);
    const saved = await api.updateTransaction(grocer.id, { categoryId: 'groceries', approveIfReady: true });
    expect([saved.state, saved.needsApproval]).toEqual(['cleared', false]);
    const flagOnly = await api.updateTransaction(evergas.id, { approveIfReady: true });
    expect([flagOnly.state, flagOnly.needsApproval]).toEqual(['cleared', false]);
    expect(await count()).toBe(1);
    const typed = await api.createTransaction({ accountId: 'everyday', date: '2026-12-10', amountCents: -500, categoryId: 'groceries' });
    expect((await api.updateTransaction(typed.id, { memo: 'milk', approveIfReady: true })).state).toBe('uncleared');
  });

  it('flags a transfer with a loan that has no category on both legs and counts it on its cash leg, as the server does, and not a transfer between cash accounts', async () => {
    const api = homeWithLoanTransfer();
    const leg = must((await api.getRegister('bills', {})).transactions.find((t) => t.transferAccountId === 'mortgage'));
    expect([leg.needsCategory, leg.needsAttention]).toEqual([true, true]);
    const loanLeg = must((await api.getRegister('mortgage', {})).transactions.find((t) => t.transferAccountId === 'bills'));
    // Each leg asks for it; it is counted once, where its category sits (owner, 3 December 2026).
    expect([loanLeg.needsCategory, loanLeg.needsAttention]).toEqual([true, true]);
    expect([leg.countsToCategorise, loanLeg.countsToCategorise, loanLeg.countsForAttention]).toEqual([true, false, false]);
    const cashOnly = await api.createTransaction({ accountId: 'bills', date: '2026-12-10', amountCents: -1000, transferAccountId: 'offset' });
    expect([cashOnly.needsCategory, cashOnly.needsAttention]).toEqual([false, false]);
  });

  it('gives each account an attentionCount equal to the rows its register counts, with every kind of row', async () => {
    const api = homeWithLoanTransfer();
    await api.createTransaction({ accountId: 'bills', date: '2026-12-10', amountCents: -1000, transferAccountId: 'offset' });
    await api.reconcileAccount('card', { bankBalanceCents: -100000, addBalancingTransaction: true });
    const accounts = await api.listAccounts();
    for (const a of accounts.filter((x) => x.group !== 'tracking')) {
      const counted = (await api.getRegister(a.id, {})).transactions.filter((t) => t.countsForAttention).length;
      expect(a.attentionCount, a.name).toBe(counted);
    }
    expect(must(accounts.find((a) => a.id === 'bills')).attentionCount).toBe(1);
    // The uncategorised repayment is counted on its cash leg only (owner, 3 December 2026).
    expect(must(accounts.find((a) => a.id === 'mortgage')).attentionCount).toBe(0);
    expect(must(accounts.find((a) => a.id === 'card')).attentionCount).toBe(0);
  });

  it('reconciles when the bank agrees, locking every cleared row', async () => {
    const api = home();
    const before = must((await api.listAccounts()).find((a) => a.id === 'everyday'));
    const result = await api.reconcileAccount('everyday', { bankBalanceCents: before.clearedBalanceCents, addBalancingTransaction: false });
    expect(result).toEqual({ reconciled: true, differenceCents: 0, lockedCount: 7, undoStepId: expect.any(String) });
  });

  it('reports the difference and changes nothing when the bank disagrees', async () => {
    const api = home();
    const before = must((await api.listAccounts()).find((a) => a.id === 'everyday'));
    const result = await api.reconcileAccount('everyday', { bankBalanceCents: before.clearedBalanceCents + 500, addBalancingTransaction: false });
    expect(result).toEqual({ reconciled: false, differenceCents: 500, lockedCount: 0, undoStepId: null });
  });

  it('funds underfunded categories in list order until Unallocated runs out', async () => {
    const api = home();
    const result = await api.fundUnderfunded('2026-12');
    // Water needs 43.34 more, car registration 65.00, household 50.00 and the monthly buffer 203.33 (SPEC 2.2): 361.67
    // against 342.00 unallocated, so the buffer, last in the list, gets what is left.
    expect(result.funded).toEqual([
      { categoryId: 'water', amountCents: 4334 }, { categoryId: 'rego', amountCents: 6500 }, { categoryId: 'household', amountCents: 5000 },
      { categoryId: 'monthly-buffer', amountCents: 34200 - 15834 },
    ]);
    expect(result.month.unallocatedCents).toBe(0);
  });

  it('offers remembered payees, prefix matches first', async () => {
    const payees = await home().searchPayees('har');
    expect(payees[0]?.name).toBe('Harvest Lane Grocer');
    expect(payees[0]?.lastCategoryId).toBe('groceries');
  });

  it('ingests idempotently and never brings back a deleted import', async () => {
    const api = home();
    const batch = { source: 'test', transactions: [{ importId: 'test:1', date: '2026-12-10', amountCents: -500, payeeName: 'Corner Fruit Shop' }] };
    const first = await api.ingest('everyday', batch);
    expect(first.created).toBe(1);
    expect((await api.ingest('everyday', batch)).results[0]?.status).toBe('duplicate');
    await api.deleteTransaction(must(first.results[0]?.transactionId ?? undefined));
    expect((await api.ingest('everyday', batch)).results[0]?.status).toBe('previouslyDeleted');
  });

  it('returns the server figures the budget page shows, with no second fetch needed', async () => {
    const month = await home().getBudget('2026-12', 'month', 'now');
    const groceries = month.groups.flatMap((g) => g.categories).find((c) => c.id === 'groceries');
    // The table is the month only: Needed is the month's.
    expect(groceries?.figures.neededCents).toBe(160000);
    expect(groceries?.figures.monthNeededCents).toBe(160000);
    expect(month.planPayCents).toBeGreaterThan(0);
    expect(month.weeksToPay?.name).toBe('Alex');
    expect(month.uncategorisedCents).toBe(-(16730 + 1250));
  });

  it('keeps valuations for tracking accounts only, and never deletes the last', async () => {
    const api = home();
    const [only] = await api.listValuations('home');
    await expect(api.deleteValuation(must(only).id)).rejects.toMatchObject({ status: 409 });
    await api.addValuation('home', { date: '2026-12-01', amountCents: 79000000 });
    expect(must((await api.listAccounts()).find((a) => a.id === 'home')).balanceCents).toBe(79000000);
    await expect(api.listValuations('everyday')).rejects.toMatchObject({ status: 409 });
  });

  it('lists the latest spending, split lines included, newest first', async () => {
    const rows = await home().categoryTransactions('groceries', 5);
    expect(rows.map((r) => r.amountCents)).toEqual([-3460, -21840, -18420]);
  });

  it('keeps a need mode, top up by default, a need by a date included', async () => {
    const api = home();
    const leaves = (await api.listCategories()).flatMap((g) => g.categories.flatMap((c) => (c.items.length ? c.items : [c])));
    expect(leaves.find((c) => c.id === 'groceries')?.need?.mode).toBe('topUp');
    expect(leaves.find((c) => c.id === 'buffer')?.need?.mode).toBe('setAside');
    expect(leaves.find((c) => c.id === 'rates')?.need?.mode).toBe('topUp');
    await api.setNeed('fuel', { kind: 'weekly', amountCents: 7000, mode: 'setAside' });
    const fuel = (await api.listCategories()).flatMap((g) => g.categories).find((c) => c.id === 'fuel');
    expect(fuel?.need).toEqual({ kind: 'weekly', amountCents: 7000, mode: 'setAside', scheduledItemId: null });
  });

  it('answers a fortnightly need with the server rule: half the amount for each week of the month, a half cent up', async () => {
    const api = home();
    await api.setNeed('fuel', { kind: 'fortnightly', amountCents: 40001, mode: 'topUp' });
    const fuel = (await api.listCategories()).flatMap((g) => g.categories).find((c) => c.id === 'fuel');
    expect(fuel?.need).toEqual({ kind: 'fortnightly', amountCents: 40001, mode: 'topUp', scheduledItemId: null });
    const figures = (m: Awaited<ReturnType<typeof api.getBudget>>) => m.groups.flatMap((g) => g.categories).find((c) => c.id === 'fuel')?.figures;
    // December 2026 holds four Fridays: 400.01 × 4 / 2 = 800.02. A year is 26 fortnights; the table's Plan is a month of it.
    expect(figures(await api.getBudget('2026-12', 'month', 'now'))?.monthNeededCents).toBe(80002);
    expect(figures(await api.getBudget('2026-12', 'month', 'plan'))?.planCents).toBe(86669);
    await api.setNeed('fuel', { kind: 'fortnightly', amountCents: 1, mode: 'topUp' });
    expect(figures(await api.getBudget('2026-12', 'month', 'now'))?.monthNeededCents).toBe(2);
  });

  it('lets a plain row on a loan go without a category, as the server does, but never a card row', async () => {
    const api = home();
    const gift = await api.createTransaction({ accountId: 'mortgage', date: '2026-12-02', amountCents: 2500000, payeeName: 'Family gift', cleared: true });
    expect(gift).toMatchObject({ categoryId: null, state: 'cleared', needsCategory: false, needsAttention: false });
    const interest = await api.createTransaction({ accountId: 'mortgage', date: '2026-12-03', amountCents: -181000, payeeName: 'Interest added' });
    expect((await api.updateTransaction(interest.id, { state: 'cleared' })).state).toBe('cleared');
    const fee = await api.createTransaction({ accountId: 'mortgage', date: '2026-12-04', amountCents: -1500, payeeName: 'Fee' });
    expect(await api.bulkTransactions({ ids: [fee.id], action: 'clear' })).toMatchObject({ changed: 1, skippedNoCategory: 0 });
    const categorised = await api.createTransaction({ accountId: 'mortgage', date: '2026-12-05', amountCents: -900, payeeName: 'Bank fee', categoryId: 'groceries', cleared: true });
    expect(await api.updateTransaction(categorised.id, { categoryId: null })).toMatchObject({ categoryId: null, state: 'cleared', needsCategory: false });
    expect(must((await api.listAccounts()).find((a) => a.id === 'mortgage')).attentionCount).toBe(0);

    await expect(api.createTransaction({ accountId: 'card', date: '2026-12-02', amountCents: -500, payeeName: 'Corner Cafe' }))
      .rejects.toMatchObject({ status: 400, message: 'Choose a category for this transaction.' });
  });

  it('refuses a hand-entered transaction with no category', async () => {
    await expect(home().createTransaction({ accountId: 'everyday', date: '2026-12-10', amountCents: -500, payeeName: 'Corner Fruit Shop' }))
      .rejects.toMatchObject({ status: 400, message: 'Choose a category for this transaction.' });
  });

  it('refuses split writes with the server\'s status and words (TransactionShape)', async () => {
    const api = home();
    const base = { accountId: 'everyday', date: '2026-12-10', amountCents: -3000, payeeName: 'Market Hall' };
    const lines = [{ categoryId: 'groceries', amountCents: -2000 }, { categoryId: 'household', amountCents: -500 }];
    await expect(api.createTransaction({ ...base, splits: lines }))
      .rejects.toMatchObject({ status: 400, message: 'The split lines add up to -$25.00 but the transaction is -$30.00.' });
    await expect(api.createTransaction({ ...base, amountCents: -123456789, splits: lines }))
      .rejects.toMatchObject({ message: 'The split lines add up to -$25.00 but the transaction is -$1,234,567.89.' });
    await expect(api.createTransaction({ ...base, categoryId: 'fuel', splits: lines }))
      .rejects.toMatchObject({ status: 400, message: 'A split takes its categories from its lines, so leave categoryId empty.' });
    await expect(api.createTransaction({ ...base, isIncome: true, splits: lines }))
      .rejects.toMatchObject({ status: 400, message: 'Income cannot be split.' });
    await expect(api.createTransaction({ ...base, transferAccountId: 'bills', splits: lines }))
      .rejects.toMatchObject({ status: 400, message: 'A transfer cannot be split.' });
    // The server checks the transfer before the lines.
    await expect(api.createTransaction({ ...base, transferAccountId: 'everyday', splits: lines }))
      .rejects.toMatchObject({ status: 400, message: 'A transfer needs two different accounts.' });
    await expect(api.createTransaction({ ...base, splits: [{ categoryId: 'utilities', amountCents: -3000 }] }))
      .rejects.toMatchObject({ status: 400, message: 'Utilities holds line items. Choose one of its line items instead.' });
    await expect(api.createTransaction({ ...base, splits: [{ categoryId: 'nope', amountCents: -3000 }] }))
      .rejects.toMatchObject({ status: 400, message: 'There is no category with id nope.' });
  });

  it('accepts a split and changes it as the server does', async () => {
    const api = home();
    const made = await api.createTransaction({
      accountId: 'everyday', date: '2026-12-10', amountCents: -3000, payeeName: 'Market Hall',
      splits: [{ categoryId: 'groceries', amountCents: -2000, memo: 'food' }, { categoryId: 'household', amountCents: -1000 }],
    });
    expect(made.splits.map((s) => [s.categoryName, s.amountCents, s.memo])).toEqual([['Groceries', -2000, 'food'], ['Household', -1000, '']]);
    expect(made.needsCategory).toBe(false);
    // Only the date changes: the lines keep their ids.
    const ids = made.splits.map((s) => s.id);
    expect((await api.updateTransaction(made.id, { date: '2026-12-11' })).splits.map((s) => s.id)).toEqual(ids);
    // A new amount with the old lines no longer adds up.
    await expect(api.updateTransaction(made.id, { amountCents: -4000 }))
      .rejects.toMatchObject({ status: 400, message: 'The split lines add up to -$30.00 but the transaction is -$40.00.' });
    // Becoming a category needs the lines cleared; a category beside lines is refused.
    await expect(api.updateTransaction(made.id, { categoryId: 'fuel' }))
      .rejects.toMatchObject({ status: 400, message: 'A split takes its categories from its lines, so leave categoryId empty.' });
    const single = await api.updateTransaction(made.id, { splits: [], categoryId: 'fuel' });
    expect(single.splits).toEqual([]);
    expect(single.categoryId).toBe('fuel');
    // And back: the category must be cleared in the same request.
    const lines = [{ categoryId: 'groceries', amountCents: -3000 }];
    await expect(api.updateTransaction(made.id, { splits: lines }))
      .rejects.toMatchObject({ status: 400, message: 'A split takes its categories from its lines, so leave categoryId empty.' });
    expect((await api.updateTransaction(made.id, { splits: lines, categoryId: null })).splits).toHaveLength(1);
  });

  describe('PATCH with transferAccountId, as the server writes it', () => {
    const legsOn = async (api: ReturnType<typeof home>, accountId: string, from: string) =>
      (await api.getRegister(accountId, {})).transactions.filter((t) => t.transferAccountId === from);

    it('turns a plain row into a transfer: the payee goes, and a new uncleared leg mirrors it on the other account', async () => {
      const api = home();
      const made = await api.createTransaction({ accountId: 'everyday', date: '2026-12-10', amountCents: -2500, payeeName: 'Corner Shop', categoryId: 'groceries', cleared: true });
      const before = (await legsOn(api, 'bills', 'everyday')).length;
      const moved = await api.updateTransaction(made.id, { transferAccountId: 'bills', categoryId: null });
      expect(moved).toMatchObject({ transferAccountId: 'bills', payeeName: null, categoryId: null, isIncome: false });
      const legs = await legsOn(api, 'bills', 'everyday');
      expect(legs).toHaveLength(before + 1);
      expect(legs.find((l) => l.amountCents === 2500 && l.date === '2026-12-10')).toMatchObject({ state: 'uncleared', payeeName: null });
    });

    it('turns a transfer into a plain row: the other leg is removed', async () => {
      const api = home();
      const leg = await api.createTransaction({ accountId: 'everyday', date: '2026-12-12', amountCents: -1700, transferAccountId: 'bills' });
      const count = (await legsOn(api, 'bills', 'everyday')).length;
      const plain = await api.updateTransaction(leg.id, { transferAccountId: null, categoryId: 'fuel' });
      expect(plain).toMatchObject({ transferAccountId: null, categoryId: 'fuel' });
      expect(await legsOn(api, 'bills', 'everyday')).toHaveLength(count - 1);
      expect((await api.getRegister('everyday', {})).transactions.find((t) => t.id === leg.id)?.categoryId).toBe('fuel');
    });

    it('moves a transfer to another account: the old leg goes and a new one is made there', async () => {
      const api = home();
      const leg = await api.createTransaction({ accountId: 'everyday', date: '2026-12-13', amountCents: -900, transferAccountId: 'bills' });
      const onBills = (await legsOn(api, 'bills', 'everyday')).length;
      const onOffset = (await legsOn(api, 'offset', 'everyday')).length;
      await api.updateTransaction(leg.id, { transferAccountId: 'offset' });
      expect(await legsOn(api, 'bills', 'everyday')).toHaveLength(onBills - 1);
      const offsetLegs = await legsOn(api, 'offset', 'everyday');
      expect(offsetLegs).toHaveLength(onOffset + 1);
      expect(offsetLegs.filter((l) => l.amountCents === 900 && l.date === '2026-12-13')).toHaveLength(1);
    });

    it('keeps the other leg when the transfer stays, and mirrors a new date and amount on it', async () => {
      const api = home();
      const leg = await api.createTransaction({ accountId: 'everyday', date: '2026-12-14', amountCents: -1100, transferAccountId: 'bills' });
      const count = (await legsOn(api, 'bills', 'everyday')).length;
      await api.updateTransaction(leg.id, { date: '2026-12-15', amountCents: -1200 });
      const legs = await legsOn(api, 'bills', 'everyday');
      expect(legs).toHaveLength(count);
      expect(legs.filter((l) => l.date === '2026-12-15' && l.amountCents === 1200)).toHaveLength(1);
    });

    it('turns a split into a transfer when its lines are cleared in the same request, and refuses it otherwise', async () => {
      const api = home();
      const made = await api.createTransaction({
        accountId: 'everyday', date: '2026-12-16', amountCents: -3000, payeeName: 'Market Hall',
        splits: [{ categoryId: 'groceries', amountCents: -2000 }, { categoryId: 'household', amountCents: -1000 }],
      });
      await expect(api.updateTransaction(made.id, { transferAccountId: 'bills' }))
        .rejects.toMatchObject({ status: 400, message: 'A transfer cannot be split.' });
      const moved = await api.updateTransaction(made.id, { splits: [], transferAccountId: 'bills' });
      expect(moved).toMatchObject({ transferAccountId: 'bills', splits: [], payeeName: null });
      expect((await legsOn(api, 'bills', 'everyday')).filter((l) => l.date === '2026-12-16' && l.amountCents === 3000)).toHaveLength(1);
    });

    it('puts a transfer’s category on its cash leg, so the loan leg carries none', async () => {
      const api = home();
      const made = await api.createTransaction({ accountId: 'bills', date: '2026-12-17', amountCents: -40000, categoryId: 'fuel' });
      const moved = await api.updateTransaction(made.id, { transferAccountId: 'mortgage', categoryId: 'homeloan' });
      expect(moved).toMatchObject({ transferAccountId: 'mortgage', categoryId: 'homeloan', needsCategory: false });
      const loanLeg = must((await legsOn(api, 'mortgage', 'bills')).find((l) => l.date === '2026-12-17'));
      expect(loanLeg).toMatchObject({ categoryId: null, needsCategory: false });
    });

    it('refuses a transfer to the row’s own account, and changes nothing', async () => {
      const api = home();
      const made = await api.createTransaction({ accountId: 'everyday', date: '2026-12-18', amountCents: -500, categoryId: 'fuel' });
      await expect(api.updateTransaction(made.id, { transferAccountId: 'everyday' }))
        .rejects.toMatchObject({ status: 400, message: 'A transfer needs two different accounts.' });
      expect((await api.getRegister('everyday', {})).transactions.find((t) => t.id === made.id)).toMatchObject({ transferAccountId: null, categoryId: 'fuel' });
    });

    // The server's words (TransactionShape.Check, TransactionRules.OtherLegReconciled).
    const OTHER_LEG_RECONCILED = 'The other side of this transfer is reconciled. Unlock it before changing the transfer.';
    /** Clears a row on an account, then reconciles that account at its cleared balance, which locks the row. */
    async function reconcileWith(api: ReturnType<typeof home>, accountId: string, rowId: string) {
      await api.updateTransaction(rowId, { state: 'cleared' });
      const account = must((await api.listAccounts()).find((a) => a.id === accountId));
      await api.reconcileAccount(accountId, { bankBalanceCents: account.clearedBalanceCents, addBalancingTransaction: false });
      expect((await api.getRegister(accountId, {})).transactions.find((t) => t.id === rowId)?.state).toBe('reconciled');
    }

    it('refuses a card transfer with a loan or a tracking account, in the server’s words', async () => {
      const api = home();
      const made = await api.createTransaction({ accountId: 'card', date: '2026-12-19', amountCents: -800, categoryId: 'fuel' });
      for (const other of ['mortgage', 'super-a']) {
        await expect(api.updateTransaction(made.id, { transferAccountId: other, categoryId: null }))
          .rejects.toMatchObject({ status: 400, message: 'A card can only transfer to or from a cash account or another card, not a loan or tracking account.' });
      }
    });

    it('refuses a category or income on a transfer with no budget effect, in the server’s words', async () => {
      const api = home();
      const made = await api.createTransaction({ accountId: 'everyday', date: '2026-12-19', amountCents: -800, categoryId: 'fuel' });
      const words = 'This transfer takes no category or income. Only the cash side of a transfer with a loan or tracking account does.';
      await expect(api.updateTransaction(made.id, { transferAccountId: 'bills' })).rejects.toMatchObject({ status: 400, message: words });
      await expect(api.updateTransaction(made.id, { transferAccountId: 'bills', isIncome: true })).rejects.toMatchObject({ status: 400, message: words });
      expect((await api.getRegister('everyday', {})).transactions.find((t) => t.id === made.id)).toMatchObject({ transferAccountId: null, categoryId: 'fuel' });
    });

    it('refuses an unknown transfer account (400) and a closed one (409), in the server’s words', async () => {
      const api = home();
      const made = await api.createTransaction({ accountId: 'everyday', date: '2026-12-19', amountCents: -800, categoryId: 'fuel' });
      await expect(api.updateTransaction(made.id, { transferAccountId: 'nope', categoryId: null }))
        .rejects.toMatchObject({ status: 400, message: 'There is no account with id nope.' });
      await expect(api.updateTransaction(made.id, { transferAccountId: 'oldsave', categoryId: null }))
        .rejects.toMatchObject({ status: 409, message: 'Old savings is closed. Reopen it to transfer to it.' });
      await expect(api.createTransaction({ accountId: 'everyday', date: '2026-12-19', amountCents: -1, transferAccountId: 'nope' }))
        .rejects.toMatchObject({ status: 400, message: 'There is no account with id nope.' });
    });

    it('refuses turning a cleared row into a transfer that leaves it with no category, and allows it while uncleared', async () => {
      const api = home();
      const cleared = await api.createTransaction({ accountId: 'everyday', date: '2026-12-20', amountCents: -600, categoryId: 'fuel', cleared: true });
      // A tracking account: a loan payment always takes the loan's payment category (owner, 4 December 2026).
      await expect(api.updateTransaction(cleared.id, { transferAccountId: 'super-a', categoryId: null }))
        .rejects.toMatchObject({ status: 409, message: 'This transaction is cleared, so it needs a category. Un-clear it before removing its category.' });
      const uncleared = await api.createTransaction({ accountId: 'everyday', date: '2026-12-20', amountCents: -600, categoryId: 'fuel' });
      expect(await api.updateTransaction(uncleared.id, { transferAccountId: 'super-a', categoryId: null })).toMatchObject({ transferAccountId: 'super-a', needsCategory: true });
    });

    it('refuses to remove a reconciled other leg, by un-transferring or moving the transfer', async () => {
      const api = home();
      const leg = await api.createTransaction({ accountId: 'everyday', date: '2026-12-21', amountCents: -1300, transferAccountId: 'bills' });
      const other = must((await legsOn(api, 'bills', 'everyday')).find((l) => l.date === '2026-12-21' && l.amountCents === 1300));
      await reconcileWith(api, 'bills', other.id);
      await expect(api.updateTransaction(leg.id, { transferAccountId: null, categoryId: 'fuel' })).rejects.toMatchObject({ status: 409, message: OTHER_LEG_RECONCILED });
      await expect(api.updateTransaction(leg.id, { transferAccountId: 'offset' })).rejects.toMatchObject({ status: 409, message: OTHER_LEG_RECONCILED });
      expect((await legsOn(api, 'bills', 'everyday')).some((l) => l.id === other.id)).toBe(true);
    });

    it('refuses a change to a kept reconciled leg’s date or amount, and allows its category (ReconciledLock) or one that leaves it alone', async () => {
      const api = home();
      // Entered from the tracking side: the category sits on the cash leg, on Bills.
      const row = await api.createTransaction({ accountId: 'super-a', date: '2026-12-22', amountCents: 40000, transferAccountId: 'bills', categoryId: 'homeloan' });
      const cashLeg = must((await legsOn(api, 'bills', 'super-a')).find((l) => l.date === '2026-12-22'));
      expect(cashLeg.categoryId).toBe('homeloan');
      await reconcileWith(api, 'bills', cashLeg.id);
      for (const change of [{ date: '2026-12-23' }, { amountCents: 41000 }]) {
        await expect(api.updateTransaction(row.id, change)).rejects.toMatchObject({ status: 409, message: OTHER_LEG_RECONCILED });
      }
      // A transfer's category or income on a reconciled leg changes without an unlock (owner, 2 December 2026).
      await api.updateTransaction(row.id, { categoryId: 'fuel' });
      expect(must((await legsOn(api, 'bills', 'super-a')).find((l) => l.id === cashLeg.id))).toMatchObject({ categoryId: 'fuel', state: 'reconciled' });
      expect(await api.updateTransaction(row.id, { memo: 'June contribution' })).toMatchObject({ memo: 'June contribution' });
    });

    it('takes only the loan\'s payment category on a loan payment whose cash leg is reconciled, from the loan\'s side (owner, 4 December 2026)', async () => {
      const api = home();
      const row = await api.createTransaction({ accountId: 'mortgage', date: '2026-12-22', amountCents: 40000, transferAccountId: 'bills' });
      const cashLeg = must((await legsOn(api, 'bills', 'mortgage')).find((l) => l.date === '2026-12-22'));
      expect(cashLeg.categoryId).toBe('homeloan');
      await reconcileWith(api, 'bills', cashLeg.id);
      await expect(api.updateTransaction(row.id, { categoryId: 'fuel' })).rejects.toMatchObject({ status: 400, code: 'loan_payment_category', message: "A payment to or from a loan always uses the loan's payment category, so it takes no other category or income." });
      await expect(api.updateTransaction(row.id, { isIncome: true })).rejects.toMatchObject({ status: 400, code: 'loan_payment_category' });
      expect(await api.updateTransaction(row.id, { categoryId: 'homeloan' })).toMatchObject({ transferCategory: { categoryId: 'homeloan', fixed: true } });
      expect(must((await legsOn(api, 'bills', 'mortgage')).find((l) => l.id === cashLeg.id))).toMatchObject({ categoryId: 'homeloan', state: 'reconciled' });
    });
  });

  describe('POST /transactions with transferAccountId, as the server writes it', () => {
    it('starts the other leg uncleared, with an empty memo and no payee', async () => {
      const api = home();
      await api.createTransaction({ accountId: 'everyday', date: '2026-12-24', amountCents: -1400, transferAccountId: 'bills', memo: 'to savings', cleared: true });
      const leg = must((await api.getRegister('bills', {})).transactions.find((t) => t.transferAccountId === 'everyday' && t.date === '2026-12-24'));
      expect(leg).toMatchObject({ amountCents: 1400, memo: '', payeeName: null, state: 'uncleared' });
    });

    it('keeps the category or income on the leg that carries the budget effect', async () => {
      const api = home();
      const fromLoan = await api.createTransaction({ accountId: 'mortgage', date: '2026-12-25', amountCents: 40000, transferAccountId: 'bills', categoryId: 'homeloan' });
      expect(fromLoan).toMatchObject({ categoryId: null, isIncome: false, needsCategory: false });
      expect((await api.getRegister('bills', {})).transactions.find((t) => t.transferAccountId === 'mortgage' && t.date === '2026-12-25')).toMatchObject({ categoryId: 'homeloan' });
      const fromCash = await api.createTransaction({ accountId: 'bills', date: '2026-12-26', amountCents: 5000, transferAccountId: 'super-a', isIncome: true });
      expect(fromCash).toMatchObject({ isIncome: true });
      expect((await api.getRegister('super-a', {})).transactions.find((t) => t.transferAccountId === 'bills' && t.date === '2026-12-26')).toMatchObject({ categoryId: null, isIncome: false });
    });
  });

  it('gives no funded-ahead figure when no category has a need', async () => {
    const api = home();
    expect((await api.getBudget('2026-12', 'month', 'now')).fundedAhead).not.toBeNull();
    const all = (await api.listCategories()).flatMap((g) => g.categories.flatMap((c) => (c.items.length ? c.items : [c])));
    for (const c of all) {
      if (c.need?.kind === 'bill' && c.need.scheduledItemId) await api.deleteScheduledItem(c.need.scheduledItemId);
      else if (c.need) await api.setNeed(c.id, null);
    }
    expect((await api.getBudget('2026-12', 'month', 'now')).fundedAhead).toBeNull();
  });

  it('funds the most critical first and reports what is left short', async () => {
    const api = home();
    await api.setNeed('gifts', { kind: 'monthly', amountCents: 100000, mode: 'topUp' });
    await api.updateCategory('gifts', { priority: 'critical' });
    const r = await api.fundUnderfunded('2026-12');
    // Gifts needs 900.00 more and is critical, so it takes all 342.00 and the rest stay short.
    expect(r.funded).toEqual([{ categoryId: 'gifts', amountCents: 34200 }]);
    expect(r.leftShort).toEqual([
      { categoryId: 'gifts', amountCents: 55800 }, { categoryId: 'water', amountCents: 4334 },
      { categoryId: 'rego', amountCents: 6500 }, { categoryId: 'household', amountCents: 5000 }, { categoryId: 'monthly-buffer', amountCents: 20333 },
    ]);
    expect(r.month.unallocatedCents).toBe(0);
  });

  it('reads the fund figures from the same plan the write follows, and funds everything below zero by choice', async () => {
    const api = home();
    const before = await api.getBudget('2026-12', 'month', 'now');
    expect(before.fund).toMatchObject({ underfundedCents: 36167, fromUnallocatedCents: 34200 });
    const r = await api.fundUnderfunded('2026-12', undefined, 'month', 'now', true);
    expect(r.allocatedCents).toBe(before.fund.underfundedCents);
    expect(r.leftShort).toEqual([]);
    expect(r.month.unallocatedCents).toBe(34200 - 36167);
    expect(r.month.fund).toMatchObject({ underfundedCents: 0, fromUnallocatedCents: 0 });
    // A second press funds nothing and records no step.
    const again = await api.fundUnderfunded('2026-12', undefined, 'month', 'now', true);
    expect([again.allocatedCents, again.undoStepId]).toEqual([0, null]);
  });

  it('leaves hidden categories and the line items of a hidden category out of the fund figures', async () => {
    const api = home();
    const before = (await api.getBudget('2026-12', 'month', 'now')).fund.underfundedCents;
    await api.updateCategory('utilities', { isHidden: true });
    // Water (43.34 short) is a line item of Utilities.
    expect((await api.getBudget('2026-12', 'month', 'now')).fund.underfundedCents).toBe(before - 4334);
  });

  it('allocates more than is unallocated, like the server, and Unallocated reads below zero', async () => {
    const api = home();
    await expect(api.setAllocation('2026-12', 'household', 10000 + 34201)).resolves.toMatchObject({ unallocatedCents: -1 });
    // Raising again while below zero is saved too, and taking money back works as before.
    await expect(api.setAllocation('2026-12', 'household', 10000 + 34300)).resolves.toMatchObject({ unallocatedCents: -100 });
    await expect(api.setAllocation('2026-12', 'household', 5000)).resolves.toMatchObject({ unallocatedCents: 39200 });
  });

  it('funds nothing from an Unallocated already below zero and reports everything left short', async () => {
    const api = home();
    await api.setAllocation('2026-12', 'household', 10000 + 44200);
    const r = await api.fundUnderfunded('2026-12');
    expect(r.allocatedCents).toBe(0);
    expect(r.funded).toEqual([]);
    expect(r.leftShort.length).toBeGreaterThan(0);
    expect(r.month.unallocatedCents).toBe(-10000);
  });

  it('undoes a decrease after the money went elsewhere, taking Unallocated below zero', async () => {
    const api = home();
    const down = await api.setAllocation('2026-12', 'household', 0);
    expect(down.unallocatedCents).toBe(44200);
    const step = down.undoStepId ?? '';
    const gifts = down.groups.flatMap((g) => g.categories.flatMap((c) => (c.items.length ? c.items : [c]))).find((c) => c.id === 'gifts');
    expect(gifts).toBeDefined();
    await expect(api.setAllocation('2026-12', 'gifts', (gifts?.figures.allocatedCents ?? 0) + 44200)).resolves.toMatchObject({ unallocatedCents: 0 });
    await api.undoStep(step);
    expect((await api.getBudget('2026-12', 'month', 'now')).unallocatedCents).toBe(-10000);
    await api.redoStep(step);
    expect((await api.getBudget('2026-12', 'month', 'now')).unallocatedCents).toBe(0);
  });

  /** A sign-in settings save as the form makes it: with the version just read. */
  const putSignIn = async (api: Api, body: Omit<SignInSettingsUpdate, 'version'>) =>
    api.updateSignInSettings({ ...body, version: (await api.getSignInSettings()).version });

  it('asks for the current password before a sign-in change, and keeps the secret write-only', async () => {
    const api = signedIn();
    await expect(putSignIn(api, { oidc: { issuer: 'https://id.example.test', clientId: 'budget', clientSecret: 's3cret' } }))
      .rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    const saved = await putSignIn(api, { currentPassword: 'right', oidc: { issuer: 'https://id.example.test', clientId: 'budget', clientSecret: 's3cret' } });
    expect(saved.oidc.secretSet).toBe(true);
    expect(JSON.stringify(saved)).not.toContain('s3cret');
    // A label is not sensitive: no password needed.
    await expect(putSignIn(api, { oidc: { label: 'Household sign-in' } })).resolves.toMatchObject({ oidc: { label: { value: 'Household sign-in' } } });
  });

  it('refuses a sign-in settings save made from settings someone else has saved over, as the server does', async () => {
    const api = signedIn();
    const opened = (await api.getSignInSettings()).version;
    const saved = await api.updateSignInSettings({ version: opened, oidc: { label: 'First' } });
    expect(saved.version).toBe(opened + 1);
    await expect(api.updateSignInSettings({ version: opened, oidc: { label: 'Second' } })).rejects.toMatchObject({
      status: 409, code: 'settings_changed',
      message: 'The sign-in settings were changed by someone else while you were editing them. Reload and try again.',
    });
    expect((await api.getSignInSettings()).oidc.label.value).toBe('First');
    // A save that changes nothing moves no version, as on the server.
    expect((await api.updateSignInSettings({ version: opened + 1, oidc: { label: 'First' } })).version).toBe(opened + 1);
    // Judged on the values in effect, as the server judges it: clearing the scopes to their default, or naming the default
    // label, changes nothing in effect, though it changes what is stored.
    expect((await api.updateSignInSettings({ version: opened + 1, oidc: { scopes: 'openid profile email' } })).version).toBe(opened + 1);
    expect((await api.updateSignInSettings({ version: opened + 1, oidc: { scopes: null } })).version).toBe(opened + 1);
  });

  it('refuses to turn password sign-in off before your own account is connected', async () => {
    const api = signedIn();
    await putSignIn(api, { currentPassword: 'right', oidc: { issuer: 'https://id.example.test', clientId: 'budget' } });
    await expect(putSignIn(api, { currentPassword: 'right', passwordEnabled: false })).rejects.toMatchObject({ status: 409 });
    await api.startOidcLink({ currentPassword: 'right', returnUrl: '/budget?settings=me' });
    await expect(putSignIn(api, { currentPassword: 'right', passwordEnabled: false })).resolves.toMatchObject({ passwordEnabled: { value: false } });
    // Now single sign-on is the way in: a change needs the provider round trip instead of a password.
    await expect(putSignIn(api, { oidc: { autoCreate: true } })).rejects.toMatchObject({ status: 403, freshSignIn: 'oidc' });
  });

  it('refuses to disconnect when it would leave no way in', async () => {
    const api = signedIn();
    await putSignIn(api, { currentPassword: 'right', oidc: { issuer: 'https://id.example.test', clientId: 'budget' } });
    await api.startOidcLink({ currentPassword: 'right', returnUrl: '/' });
    await expect(api.unlinkOidc({})).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    await expect(api.unlinkOidc({ currentPassword: 'right' })).resolves.toBeUndefined();
    expect((await api.getMe()).hasOidc).toBe(false);
  });

  it('asks the administrator to confirm it is them before adding a person or giving more access, not for renaming or turning off', async () => {
    const api = signedIn();
    const newcomer = { username: 'sam', displayName: 'Sam', password: 'temporary-pass-1', isAdmin: false };
    await expect(api.createUser(newcomer)).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    const sam = await api.createUser({ ...newcomer, currentPassword: 'right' });
    await expect(api.updateUser(sam.id, { isAdmin: true })).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    await expect(api.updateUser(sam.id, { password: 'another-pass-1' })).rejects.toMatchObject({ status: 403 });
    await expect(api.updateUser(sam.id, { displayName: 'Samantha' })).resolves.toMatchObject({ displayName: 'Samantha' });
    await expect(api.updateUser(sam.id, { isDisabled: true })).resolves.toMatchObject({ isDisabled: true });
    await expect(api.updateUser(sam.id, { isDisabled: false })).rejects.toMatchObject({ status: 403 });
    await expect(api.updateUser(sam.id, { isDisabled: false, currentPassword: 'right' })).resolves.toMatchObject({ isDisabled: false });
  });

  it('refuses to delete a category that holds money', async () => {
    await expect(home().deleteCategory('groceries')).rejects.toMatchObject({ status: 409 });
  });
});

describe('fixture sign-in button icon', () => {
  const bytes = (...b: number[]) => new Uint8Array(b);
  const text = (s: string) => new TextEncoder().encode(s);

  it('decides the kind from the bytes, like the server', () => {
    expect(fixtureImageKind(bytes(0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a))).toBe('image/png');
    expect(fixtureImageKind(bytes(0xff, 0xd8, 0xff, 0xe0))).toBe('image/jpeg');
    expect(fixtureImageKind(bytes(0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x45, 0x42, 0x50))).toBe('image/webp');
    expect(fixtureImageKind(text('<?xml version="1.0"?>\n<!-- hand made -->\n<svg viewBox="0 0 20 20"/>'))).toBe('image/svg+xml');
    expect(fixtureImageKind(text('<html><svg/></html>'))).toBeNull();
    expect(fixtureImageKind(text('just text'))).toBeNull();
  });

  beforeEach(() => sessionStorage.clear());

  it('refuses a file over 64 KB with 413 and keeps the icon for the sign-in page until it is removed', async () => {
    const api = signedIn();
    const big = new Uint8Array(64 * 1024 + 1);
    big.set([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);
    await expect(api.uploadSignInIcon(new Blob([big]))).rejects.toMatchObject({ status: 413 });
    const saved = await api.uploadSignInIcon(new Blob([big.subarray(0, 64 * 1024)]));
    expect(saved.iconUrl).toMatch(/^data:image\/png;base64,/);
    expect((await createFixtureApi().getAuthConfig()).oidcIconUrl).toBe(saved.iconUrl);
    expect((await api.removeSignInIcon()).iconUrl).toBeNull();
    expect((await api.getAuthConfig()).oidcIconUrl).toBeNull();
  });
});

describe('fixture runway', () => {
  it('has eight weeks from the week holding the fixtures day, pay where it lands, and a row per leaf with a need', async () => {
    const r = await home().getRunway('2026-12', 'week');
    expect(r.periods.map((p) => p.label)).toEqual(['7 Dec', '14 Dec', '21 Dec', '28 Dec', '4 Jan', '11 Jan', '18 Jan', '25 Jan']);
    expect(r.periods[0]).toMatchObject({ start: '2026-12-07', end: '2026-12-13', payCents: 0 });
    expect(r.periods[1]?.payCents).toBe(245000);
    expect(r.periods[3]?.payCents).toBe(245000 + 790000);
    expect(r.fundedUntil).toBe('2027-01-21');
    const groceries = must(r.rows.find((x) => x.categoryId === 'groceries'));
    expect(groceries.cells.map((c) => c.neededCents)).toEqual(Array(8).fill(40000));
    expect(groceries.cells.map((c) => c.funded)).toEqual([true, true, false, false, false, false, false, false]);
    const gas = must(r.rows.find((x) => x.categoryId === 'gas'));
    expect(gas.cells.map((c) => c.hasBill)).toEqual([false, false, true, false, false, false, false, false]);
    // A card's payment category has no need, so it has no row.
    expect(r.rows.some((x) => x.categoryId === 'cardpay')).toBe(false);
  });

  it('names the pays in each period, by first date, and totals them in payCents, like the server', async () => {
    const r = await home().getRunway('2026-12', 'week');
    expect(r.periods.map((p) => p.pays.map((x) => x.name))).toEqual([[], ['Jordan'], [], ['Alex', 'Jordan'], [], ['Jordan'], [], ['Jordan']]);
    for (const p of r.periods) expect(p.payCents).toBe(p.pays.reduce((t, x) => t + x.amountCents, 0));
  });

  it('sends a row for a category with line items, just before them, adding up their cells like the server', async () => {
    for (const scale of ['week', 'fortnight', 'month', 'year'] as const) {
      const r = await home().getRunway('2026-12', scale);
      const at = r.rows.findIndex((x) => x.categoryId === 'utilities');
      const parent = must(r.rows[at]);
      expect(parent.isParent).toBe(true);
      const items = r.rows.slice(at + 1, at + 5);
      expect(items.map((x) => x.categoryId)).toEqual(['power', 'gas', 'water', 'internet']);
      expect(items.every((x) => !x.isParent)).toBe(true);
      parent.cells.forEach((cell, i) => {
        const these = items.map((x) => must(x.cells[i]));
        expect(cell.neededCents).toBe(these.reduce((t, c) => t + c.neededCents, 0));
        expect(cell.hasBill).toBe(these.some((c) => c.hasBill));
        // Funded means covered through the end of the period, for a parent as for a leaf.
        expect(cell.funded).toBe(these.every((c) => c.funded));
      });
    }
  });

  it('lists every date of a pay or a need by a date from today to 21 days ahead on the budget month, like the server', async () => {
    const m = await home().getBudget('2026-12', 'month', 'now');
    // A need is named after its category and says whether what was assigned covers it; a pay's covered is null.
    expect(m.comingUp.map((e) => [e.date, e.kind, e.name, e.amountCents, e.covered])).toEqual([
      ['2026-12-14', 'bill', 'Streaming', -2299, true],
      ['2026-12-17', 'pay', 'Jordan', 245000, null],
      ['2026-12-18', 'bill', 'Internet', -8900, true],
      ['2026-12-22', 'bill', 'Gas', -16000, true],
      ['2026-12-28', 'bill', 'Home and car insurance', -18600, true],
      ['2026-12-30', 'pay', 'Alex', 790000, null],
      ['2026-12-31', 'pay', 'Jordan', 245000, null],
    ]);
    expect(m.comingUp.some((e) => 'overdueCount' in e)).toBe(false);
  });

  it('never lists a date before today: nothing is overdue, like the server', async () => {
    const api = home();
    const gas = (await api.listScheduledItems()).find((s) => s.categoryId === 'gas');
    if (!gas) throw new Error('missing');
    // The fixtures count dates from the stored next due date, which no real request sets; the fixture server's update
    // merges whatever it is given, so it is moved back that way. Every second month from 22 August: only 22 December is listed.
    await api.updateScheduledItem(gas.id, { nextDue: '2026-08-22' } as Partial<ScheduledItemRequest>);
    const m = await api.getBudget('2026-12', 'month', 'now');
    expect(m.comingUp.filter((e) => e.categoryId === 'gas').map((e) => [e.date, e.amountCents])).toEqual([['2026-12-22', -16000]]);
  });

  it('gives a need by a date its mode and the viewed month’s cycle fields, with no paid-through or category due date', async () => {
    const m = await home().getBudget('2026-12', 'month', 'now');
    const rates = m.groups.flatMap((g) => g.categories).find((c) => c.id === 'rates');
    expect(rates?.need?.mode).toBe('topUp');
    expect(rates?.bill).toEqual({
      scheduledItemId: 'si-rates', amountCents: 114000, nextDue: '2027-02-15', dueDate: '2027-02-15', dueCount: 1, targetCents: 114000, assignedCents: 76000, monthsLeft: 3,
    });
    expect(rates && 'dueDate' in rates).toBe(false);
  });

  it('gives a new item the first date on or after today as its next due, like the server', async () => {
    const api = home();
    const monthly = { pattern: 'monthlyOnDay' as const, anchor: null, everyN: 1, dayOfMonth: 3, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' as const };
    // Started in November; today is 10 December, so the 3rd has passed and January's is next.
    const pay = await api.createScheduledItem({ kind: 'pay', name: 'Pay, Sam', amountCents: 100, categoryId: null, startDate: '2026-11-01', schedule: monthly, isActive: true, mode: null });
    expect(pay.nextDue).toBe('2027-01-03');
    const fortnightly = { ...monthly, pattern: 'everyNWeeks' as const, anchor: '2026-11-06', everyN: 2, dayOfMonth: null };
    const other = await api.createScheduledItem({ kind: 'pay', name: 'Pay, Lee', amountCents: 100, categoryId: null, startDate: '2026-11-06', schedule: fortnightly, isActive: true, mode: null });
    expect(other.nextDue).toBe('2026-12-18');
  });

  it('stores top up when a need by a date becomes a pay and back, like the server', async () => {
    const api = home();
    const rates = (await api.listScheduledItems()).find((s) => s.categoryId === 'rates');
    if (!rates) throw new Error('missing');
    await api.updateScheduledItem(rates.id, { mode: 'setAside' });
    expect((await api.updateScheduledItem(rates.id, { kind: 'pay', categoryId: null })).mode).toBeNull();
    expect((await api.updateScheduledItem(rates.id, { kind: 'bill', categoryId: 'rates' })).mode).toBe('topUp');
    expect((await api.updateScheduledItem(rates.id, { kind: 'pay', categoryId: null })).mode).toBeNull();
    expect((await api.updateScheduledItem(rates.id, { kind: 'bill', categoryId: 'rates', mode: 'setAside' })).mode).toBe('setAside');
  });

  it('refuses a mode on a pay and an empty mode on a need by a date with the server’s words', async () => {
    const api = home();
    const schedule = { pattern: 'monthlyOnDay' as const, anchor: null, everyN: 1, dayOfMonth: 3, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' as const };
    await expect(api.createScheduledItem({ kind: 'pay', name: 'Pay, Sam', amountCents: 100, categoryId: null, startDate: '2026-12-03', schedule, isActive: true, mode: 'setAside' }))
      .rejects.toMatchObject({ status: 400, message: 'A pay has no mode.' });
    const rates = (await api.listScheduledItems()).find((s) => s.categoryId === 'rates');
    if (!rates) throw new Error('missing');
    await expect(api.updateScheduledItem(rates.id, { mode: null })).rejects.toMatchObject({ status: 400, message: 'mode cannot be empty: topUp or setAside.' });
    expect((await api.updateScheduledItem(rates.id, { mode: 'setAside' })).mode).toBe('setAside');
  });

  it('bounds a scheduled item’s amount as the server does, with its status and words, on create and on update', async () => {
    const api = home();
    const schedule = { pattern: 'monthlyOnDay' as const, anchor: null, everyN: 1, dayOfMonth: 3, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' as const };
    const pay = (amountCents: number) => ({ kind: 'pay' as const, name: 'Pay, Sam', amountCents, categoryId: null, startDate: '2026-12-03', schedule, isActive: true, mode: null });
    const largest = 1_000_000_000_000;
    await expect(api.createScheduledItem(pay(largest + 1))).rejects.toMatchObject({ status: 400, message: 'The amount is larger than the app can hold.' });
    await expect(api.createScheduledItem(pay(-1)))
      .rejects.toMatchObject({ status: 400, message: 'amountCents cannot be negative. A need by a date is money out and a pay money in by its kind.' });
    expect((await api.listScheduledItems()).some((s) => s.name === 'Pay, Sam')).toBe(false);
    const made = await api.createScheduledItem(pay(largest));
    expect(made.amountCents).toBe(largest);
    await expect(api.updateScheduledItem(made.id, { amountCents: largest + 1 })).rejects.toMatchObject({ status: 400, message: 'The amount is larger than the app can hold.' });
    await expect(api.updateScheduledItem(made.id, { amountCents: -5 }))
      .rejects.toMatchObject({ status: 400, message: 'amountCents cannot be negative. A need by a date is money out and a pay money in by its kind.' });
    expect((await api.listScheduledItems()).find((s) => s.id === made.id)?.amountCents).toBe(largest);
  });

  it('labels month columns like the server', async () => {
    const r = await home().getRunway('2026-12', 'year');
    expect(r.periods).toHaveLength(12);
    expect(r.periods[0]).toMatchObject({ start: '2026-12-01', end: '2026-12-31', label: 'Dec 2026' });
  });
});

describe('fixture payees (SPEC 4.12)', () => {
  const named = async (api: ReturnType<typeof home>, name: string) => must((await api.listAllPayees()).find((p) => p.name === name));

  it('shows a rename on every row of that payee and keeps the old name as an other name the lookup still finds', async () => {
    const api = home();
    const p = await named(api, 'Evergas');
    const renamed = await api.updatePayee(p.id, { name: 'Evergas Bottled Gas' });
    expect(renamed.otherNames.map((n) => n.name)).toEqual(['Evergas']);
    const { transactions } = await api.getRegister('everyday', {});
    expect(transactions.filter((t) => t.payeeId === p.id).every((t) => t.payeeName === 'Evergas Bottled Gas')).toBe(true);
    expect((await api.searchPayees('evergas')).map((x) => x.id)).toContain(p.id);
  });

  it('merges rows and names into the other payee and removes the first', async () => {
    const api = home();
    const from = await named(api, 'Corner Fruit Shop');
    const into = await named(api, 'Harvest Lane Grocer');
    const result = await api.mergePayee(from.id, into.id);
    expect(result).toMatchObject({ id: into.id, name: 'Harvest Lane Grocer', transactionCount: from.transactionCount + into.transactionCount });
    expect(result.otherNames.map((n) => n.name)).toContain('Corner Fruit Shop');
    expect((await api.listAllPayees()).some((p) => p.id === from.id)).toBe(false);
    expect((await api.searchPayees('corner fruit')).map((p) => p.id)).toEqual([into.id]);
  });

  it('refuses as the server does: a name taken, a merge into itself, a delete in use, removing its own name, a category that is not a leaf', async () => {
    const api = home();
    const evergas = await named(api, 'Evergas');
    const harvest = await named(api, 'Harvest Lane Grocer');
    await expect(api.updatePayee(evergas.id, { name: 'harvest lane grocer 0417' })).rejects.toMatchObject({ status: 409, message: 'Another payee already answers to harvest lane grocer 0417. Merge this payee into it instead.' });
    await expect(api.updatePayee(evergas.id, { name: ' ' })).rejects.toMatchObject({ status: 400 });
    await expect(api.mergePayee(evergas.id, evergas.id)).rejects.toMatchObject({ status: 400 });
    await expect(api.mergePayee(evergas.id, 'p-gone')).rejects.toMatchObject({ status: 404 });
    await expect(api.deletePayee(harvest.id)).rejects.toMatchObject({ status: 409, message: 'Harvest Lane Grocer is used by transactions, so it cannot be deleted. Merge it into another payee instead.' });
    const ownId = (await named(api, 'Harvest Lane Grocer')).id;
    const renamed = await api.updatePayee(ownId, { name: 'HARVEST LANE GROCER 0417' });
    const old = must(renamed.otherNames.find((n) => n.name === 'Harvest Lane Grocer'));
    const back = await api.updatePayee(ownId, { name: 'Harvest Lane Grocer' });
    expect(back.otherNames.map((n) => n.name)).toContain('HARVEST LANE GROCER 0417');
    await expect(api.removePayeeName(ownId, old.id)).rejects.toMatchObject({ status: 409, message: "Harvest Lane Grocer is the payee's own name, so it cannot be removed. Rename the payee first." });
    await expect(api.updatePayee(ownId, { lastCategoryId: 'utilities' })).rejects.toMatchObject({ status: 400 });
    await expect(api.updatePayee(ownId, { lastCategoryId: 'no-such' })).rejects.toMatchObject({ status: 400, message: 'There is no category with id no-such.' });
  });

  it('refuses a name over 200 characters in the server’s words, and takes one of exactly 200', async () => {
    const api = home();
    const p = await named(api, 'Evergas');
    await expect(api.updatePayee(p.id, { name: 'x'.repeat(201) })).rejects.toMatchObject({ status: 400, message: 'name is too long: it can be at most 200 characters.' });
    expect((await api.updatePayee(p.id, { name: 'y'.repeat(200) })).name).toBe('y'.repeat(200));
  });

  it('deletes a payee nothing uses', async () => {
    const api = home();
    const unused = await named(api, 'Driftwood Picture Framers');
    await api.deletePayee(unused.id);
    expect((await api.listAllPayees()).some((p) => p.id === unused.id)).toBe(false);
  });

  it('marks the payees no row names, and Delete unused deletes exactly those and says how many', async () => {
    const api = home();
    const before = await api.listAllPayees();
    const unused = before.filter((p) => p.unused);
    expect(unused.map((p) => p.name)).toContain('Driftwood Picture Framers');
    expect(before.find((p) => p.name === 'Harvest Lane Grocer')?.unused).toBe(false);
    expect(await api.deleteUnusedPayees(unused.length)).toEqual({ deletedCount: unused.length });
    const after = await api.listAllPayees();
    expect(after.map((p) => p.id)).toEqual(before.filter((p) => !p.unused).map((p) => p.id));
    expect(await api.deleteUnusedPayees(0)).toEqual({ deletedCount: 0 });
  });

  it('refuses Delete unused whose count is not the number unused now, as the server does, and deletes nothing', async () => {
    const api = home();
    const before = await api.listAllPayees();
    const count = before.filter((p) => p.unused).length;
    const refused = await api.deleteUnusedPayees(count + 1).then(() => null, (e: unknown) => e as ApiError);
    expect(refused?.status).toBe(409);
    expect(refused?.code).toBe('unused_count_changed');
    expect(refused?.message).toBe(
      `The unused payees changed since the list was read: ${count} are unused now, not ${count + 1}. Nothing was deleted; check the list and try again.`);
    expect((await api.listAllPayees()).map((p) => p.id)).toEqual(before.map((p) => p.id));
  });
});

// A reconcile never locks a cleared row that still needs a category (SPEC 4.2): refused as the server refuses it.
describe('the fixtures reconcile', () => {
  it('refuses while a cleared row needs a category, with the server’s status, code and words, and locks nothing', async () => {
    const api = createFixtureApi({
      signedIn: true,
      importedTransfers: [{ budgetId: FIXTURE_BUDGET_ID, accountId: 'bills', transferAccountId: 'mortgage', date: '2026-12-02', amountCents: -40000, state: 'cleared' }],
    }).forBudget(FIXTURE_BUDGET_ID);
    const bills = (await api.listAccounts()).find((a) => a.id === 'bills');
    const before = (await api.getRegister('bills', {})).transactions.map((t) => t.state);
    await expect(api.reconcileAccount('bills', { bankBalanceCents: bills?.clearedBalanceCents ?? 0, addBalancingTransaction: true }))
      .rejects.toMatchObject({ status: 409, code: 'reconcile_needs_category', message: '1 cleared transaction needs a category. Give it one, or mark it not cleared, before reconciling.' });
    expect((await api.getRegister('bills', {})).transactions.map((t) => t.state)).toEqual(before);
  });
});

// A tracking account is valued, never reconciled (SPEC 4.2): refused with the server's status and words (Reconciler).
describe('the fixtures reconcile of a tracking account', () => {
  it('refuses with 409 and the server’s words naming the account', async () => {
    const api = home();
    const tracking = (await api.listAccounts()).find((a) => a.group === 'tracking');
    if (!tracking) throw new Error('missing');
    await expect(api.reconcileAccount(tracking.id, { bankBalanceCents: 0, addBalancingTransaction: false }))
      .rejects.toMatchObject({ status: 409, message: `${tracking.name} is a tracking account; it is valued, not reconciled.` });
  });
});
