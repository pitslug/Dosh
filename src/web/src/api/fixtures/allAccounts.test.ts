import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';

// GET /transactions (SPEC 4.4, All accounts) as the fixtures answer it: the server's shape, filters, totals, order and
// refusals; and a reconciled row's category changing without an unlock, as ReconciledLock allows.
const home = () => createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);

describe('the fixtures All accounts list', () => {
  it('lists every open account’s rows newest first, each with its account’s name and no running total', async () => {
    const r = await home().listAllTransactions({});
    expect(Object.keys(r).sort()).toEqual(['fingerprint', 'inCents', 'nextOffset', 'outCents', 'reconciledCount', 'reconciledIncomeCount', 'toApproveCount', 'toCategoriseCount', 'totalCount', 'transactions']);
    const dates = r.transactions.map((t) => t.date);
    expect(dates).toEqual([...dates].sort().reverse());
    expect(new Set(r.transactions.map((t) => t.accountName))).toEqual(new Set(['Everyday', 'Bills account', 'Offset', 'Credit card', 'Home loan']));
    expect(r.transactions.every((t) => !('runningBalanceCents' in t))).toBe(true);
    expect(r.totalCount).toBe(r.transactions.length);
    expect(r.nextOffset).toBeNull();
  });

  it('pages with offset and limit, the totals over everything matched', async () => {
    const all = await home().listAllTransactions({});
    const first = await home().listAllTransactions({ limit: 5 });
    expect(first.transactions.map((t) => t.id)).toEqual(all.transactions.slice(0, 5).map((t) => t.id));
    expect(first.nextOffset).toBe(5);
    expect(first.totalCount).toBe(all.totalCount);
    const second = await home().listAllTransactions({ offset: 5, limit: 5 });
    expect(second.transactions.map((t) => t.id)).toEqual(all.transactions.slice(5, 10).map((t) => t.id));
  });

  it('filters on an account and adds up money out and in as positive cents', async () => {
    const r = await home().listAllTransactions({ accountId: 'card' });
    expect(r.transactions.every((t) => t.accountId === 'card')).toBe(true);
    const out = r.transactions.filter((t) => t.amountCents < 0).reduce((s, t) => s - t.amountCents, 0);
    const inn = r.transactions.filter((t) => t.amountCents > 0).reduce((s, t) => s + t.amountCents, 0);
    expect([r.outCents, r.inCents]).toEqual([out, inn]);
  });

  it('filters on a category: a split counts only its lines in it, and income is the word income', async () => {
    const household = await home().listAllTransactions({ category: 'household' });
    expect(household.transactions.some((t) => t.splits.length > 0)).toBe(true);
    expect(household.transactions.some((t) => t.accountId === 'card')).toBe(true);
    const split = household.transactions.find((t) => t.splits.length > 0);
    const splitLine = split?.splits.find((s) => s.categoryId === 'household')?.amountCents ?? 0;
    const plain = household.transactions.filter((t) => !t.splits.length).reduce((s, t) => s - t.amountCents, 0);
    expect(household.outCents).toBe(plain - splitLine);
    const income = await home().listAllTransactions({ category: 'income' });
    expect(income.transactions.map((t) => t.payeeName)).toEqual(['Pay, Jordan', 'Pay, Alex']);
  });

  it('counts a loan repayment found through its loan leg, once its cash account is closed, as money out, as the server does', async () => {
    const api = home();
    const cash = await api.createAccount({ name: 'Closing Cash', group: 'cash', openingCents: 0, asAt: '2026-11-01' });
    await api.createTransaction({ accountId: cash.id, date: '2026-11-03', amountCents: 30000, payeeName: 'Top Up', isIncome: true });
    await api.createTransaction({ accountId: cash.id, date: '2026-11-04', amountCents: -30000, transferAccountId: 'mortgage', categoryId: 'homeloan' });
    const open = await api.listAllTransactions({ category: 'homeloan' });

    await api.closeAccount(cash.id);
    const closed = await api.listAllTransactions({ category: 'homeloan' });

    // The cash leg is gone from the list; the loan leg stands for the repayment, and its effect still reads 300.00 out.
    expect(closed.transactions.some((t) => t.accountId === 'mortgage' && t.transferAccountId === cash.id)).toBe(true);
    expect(closed.transactions.some((t) => t.accountId === cash.id)).toBe(false);
    expect([closed.outCents, closed.inCents]).toEqual([open.outCents, open.inCents]);
  });

  it('filters on none, attention, a payee, dates and the search; the banner counts ignore the filters', async () => {
    const none = await home().listAllTransactions({ category: 'none' });
    expect(none.transactions.every((t) => t.needsCategory)).toBe(true);
    expect(none.totalCount).toBe(none.toCategoriseCount);
    const attention = await home().listAllTransactions({ attention: true });
    expect(attention.transactions.every((t) => t.needsAttention)).toBe(true);
    const dated = await home().listAllTransactions({ from: '2026-12-09', to: '2026-12-09' });
    expect(dated.transactions.every((t) => t.date === '2026-12-09')).toBe(true);
    expect([dated.toApproveCount, dated.toCategoriseCount]).toEqual([attention.toApproveCount, none.toCategoriseCount]);
    const payee = dated.transactions.find((t) => t.payeeName === 'Harvest Lane Grocer');
    const byPayee = await home().listAllTransactions({ payeeId: payee?.payeeId ?? '' });
    expect(byPayee.transactions.every((t) => t.payeeName === 'Harvest Lane Grocer')).toBe(true);
    const search = await home().listAllTransactions({ search: 'aquatic' });
    expect(search.transactions.length).toBeGreaterThan(0);
    expect(search.transactions.every((t) => t.payeeName === 'Bayside Aquatic Centre')).toBe(true);
  });

  it('leaves every transfer leg out of the list and the totals with transfers=hide; the banner counts are unaffected', async () => {
    const all = await home().listAllTransactions({});
    const hidden = await home().listAllTransactions({ transfers: 'hide' });
    expect(all.transactions.some((t) => t.transferAccountId)).toBe(true);
    expect(hidden.transactions.some((t) => t.transferAccountId)).toBe(false);
    expect(hidden.totalCount).toBe(all.transactions.filter((t) => !t.transferAccountId).length);
    const legs = all.transactions.filter((t) => t.transferAccountId);
    expect(hidden.outCents).toBe(all.outCents - legs.filter((t) => t.amountCents < 0).reduce((s, t) => s - t.amountCents, 0));
    expect([hidden.toApproveCount, hidden.toCategoriseCount]).toEqual([all.toApproveCount, all.toCategoriseCount]);
    await expect(home().listAllTransactions({ transfers: 'show' })).resolves.toMatchObject({ totalCount: all.totalCount });
  });

  it('refuses what it cannot read with bad_query, and an id it does not know with filter_not_found', async () => {
    await expect(home().listAllTransactions({ category: 'groceries!' })).rejects.toMatchObject({ status: 400, code: 'bad_query' });
    await expect(home().listAllTransactions({ from: '2026-12-31', to: '2026-12-01' }))
      .rejects.toMatchObject({ status: 400, code: 'bad_query', message: 'from must be on or before to.' });
    await expect(home().listAllTransactions({ search: 'x'.repeat(201) })).rejects.toMatchObject({ status: 400, code: 'bad_query' });
    await expect(home().listAllTransactions({ accountId: 'nowhere' })).rejects.toMatchObject({ status: 404, code: 'filter_not_found' });
    await expect(home().listAllTransactions({ category: 'nowhere' })).rejects.toMatchObject({ status: 404, code: 'filter_not_found' });
    await expect(home().listAllTransactions({ limit: 5001 })).rejects.toMatchObject({ status: 400, code: 'bad_query', message: 'limit must be a whole number from 1 to 5000.' });
    await expect(home().listAllTransactions({ limit: 5000 })).resolves.toMatchObject({ nextOffset: null });
    await expect(home().listAllTransactions({ transfers: 'all' as 'show' }))
      .rejects.toMatchObject({ status: 400, code: 'bad_query', message: 'transfers must be show or hide.' });
  });

  it('refuses an account register date it cannot read, or one outside 1900 to 2999, in the same words and code', async () => {
    await expect(home().getRegister('everyday', { from: '2026-13-01' }))
      .rejects.toMatchObject({ status: 400, code: 'bad_query', message: 'from must be a date written yyyy-MM-dd.' });
    await expect(home().getRegister('everyday', { to: '1899-12-31' }))
      .rejects.toMatchObject({ status: 400, code: 'bad_query', message: 'to must be between 1900-01-01 and 2999-12-31.' });
  });
});

describe('the fixtures count of matched reconciled rows', () => {
  // As TransactionQueries.ReconciledAndReachedByChangeOfCategory (owner, 4 December 2026): reconciled rows among those
  // matched that a change of category reaches (not a transfer, a split or a starting balance), whatever the page.
  const reached = (t: { state: string; transferAccountId: string | null; isStartingBalance: boolean; splits: unknown[] }) =>
    t.state === 'reconciled' && !t.transferAccountId && !t.isStartingBalance && !t.splits.length;
  it('counts by the rule applied to every matched row, for every filter and page', async () => {
    const api = home();
    let some = 0;
    for (const q of [{}, { accountId: 'everyday' }, { accountId: 'card' }, { category: 'groceries' }, { search: 'harvest' }, { transfers: 'hide' as const }, { limit: 1 }]) {
      const page = await api.listAllTransactions(q);
      const whole = await api.listAllTransactions({ ...q, limit: 5000 });
      expect(whole.transactions).toHaveLength(page.totalCount);
      const expected = whole.transactions.filter(reached).length;
      expect(page.reconciledCount).toBe(expected);
      if (expected) some++;
    }
    expect(some).toBeGreaterThan(2);
    // The seed holds reconciled rows this rule leaves out: a transfer and a starting balance.
    const all = (await api.listAllTransactions({ limit: 5000 })).transactions;
    expect(all.some((t) => t.state === 'reconciled' && t.transferAccountId)).toBe(true);
    expect(all.some((t) => t.state === 'reconciled' && t.isStartingBalance)).toBe(true);
  });
  it('leaves a reconciled split out of the count', async () => {
    const api = home();
    const cleared = (await api.listAccounts()).find((a) => a.id === 'everyday')?.clearedBalanceCents ?? 0;
    await api.reconcileAccount('everyday', { bankBalanceCents: cleared, addBalancingTransaction: false });
    const whole = await api.listAllTransactions({ accountId: 'everyday', limit: 5000 });
    expect(whole.transactions.some((t) => t.state === 'reconciled' && t.splits.length)).toBe(true);
    expect((await api.listAllTransactions({ accountId: 'everyday', limit: 1 })).reconciledCount).toBe(whole.transactions.filter(reached).length);
  });
});

describe('a reconciled row’s category in the fixtures', () => {
  it('changes without an unlock, and stays reconciled', async () => {
    const api = home();
    const { transactions } = await api.getRegister('everyday', {});
    const grocer = transactions.find((t) => t.state === 'reconciled' && t.payeeName === 'Harvest Lane Grocer');
    const changed = await api.updateTransaction(grocer?.id ?? '', { categoryId: 'household' });
    expect([changed.categoryId, changed.state]).toEqual(['household', 'reconciled']);
    const income = await api.updateTransaction(grocer?.id ?? '', { isIncome: true, categoryId: null });
    expect([income.isIncome, income.state]).toEqual([true, 'reconciled']);
  });

  it('still refuses any other change in the server’s words', async () => {
    const api = home();
    const { transactions } = await api.getRegister('everyday', {});
    const grocer = transactions.find((t) => t.state === 'reconciled' && t.payeeName === 'Harvest Lane Grocer');
    await expect(api.updateTransaction(grocer?.id ?? '', { memo: 'changed' }))
      .rejects.toMatchObject({ status: 409, message: 'This transaction is reconciled. Unlock it before changing it.' });
    // A locked field sent with the value it already has is no change.
    await expect(api.updateTransaction(grocer?.id ?? '', { categoryId: 'fuel', date: grocer?.date })).resolves.toMatchObject({ categoryId: 'fuel' });
  });

  it('bulk setCategory reaches reconciled rows across accounts; clear still leaves them alone', async () => {
    const api = home();
    const all = await api.listAllTransactions({ search: 'aquatic' });
    const rec = all.transactions.filter((t) => t.state === 'reconciled');
    expect(rec.length).toBeGreaterThan(0);
    const everydayRow = (await api.getRegister('everyday', {})).transactions.find((t) => t.payeeName === 'Saltbush Kitchen');
    const ids = [...all.transactions.map((t) => t.id), everydayRow?.id ?? ''];
    const r = await api.bulkTransactions({ ids, action: 'setCategory', categoryId: 'eating' });
    expect(r.changed).toBe(all.transactions.length);
    const after = await api.listAllTransactions({ search: 'aquatic' });
    expect(after.transactions.every((t) => t.categoryId === 'eating')).toBe(true);
    const cleared = await api.bulkTransactions({ ids: rec.map((t) => t.id), action: 'unclear' });
    expect(cleared.skippedReconciled).toBe(rec.length);
  });

  it('bulk setCategory to Unallocated makes cash rows income and leaves rows off a cash account alone, counted, as the server', async () => {
    const api = home();
    const all = (await api.listAllTransactions({ limit: 5000 })).transactions;
    const plain = all.filter((t) => !t.transferAccountId && !t.isStartingBalance && !t.splits.length);
    const cash = plain.filter((t) => t.accountId === 'everyday' && !t.isIncome).slice(0, 2);
    const card = plain.filter((t) => t.accountId === 'card').slice(0, 1);
    const income = plain.filter((t) => t.isIncome).slice(0, 1);
    expect([cash.length, card.length, income.length]).toEqual([2, 1, 1]);
    const r = await api.bulkTransactions({ ids: [...cash, ...card, ...income].map((t) => t.id), action: 'setCategory', isIncome: true });
    expect([r.changed, r.skippedNoIncome, r.unchanged]).toEqual([2, 1, 1]);
    const after = new Map((await api.listAllTransactions({ limit: 5000 })).transactions.map((t) => [t.id, t]));
    for (const t of cash) expect([after.get(t.id)?.isIncome, after.get(t.id)?.categoryId]).toEqual([true, null]);
    expect(after.get(card[0]?.id ?? '')?.categoryId).toBe(card[0]?.categoryId);
  });

  it('refuses a category and income together, and neither, with the server’s words', async () => {
    const api = home();
    const row = (await api.listAllTransactions({ accountId: 'everyday', limit: 1 })).transactions[0]?.id ?? '';
    await expect(api.bulkTransactions({ ids: [row], action: 'setCategory', categoryId: 'fuel', isIncome: true } as never))
      .rejects.toMatchObject({ status: 400, message: 'Income goes to Unallocated, so it takes no category.' });
    await expect(api.bulkTransactions({ ids: [row], action: 'setCategory' }))
      .rejects.toMatchObject({ status: 400, message: 'setCategory needs a categoryId, or isIncome: true for Unallocated.' });
  });
});

// POST /transactions/bulk naming its rows by a filter (SPEC 4.4): as the server, the same matching as the list, the same
// refusals, and the count the person was shown.
describe('the fixtures bulk filter form', () => {
  const problem = async (p: Promise<unknown>) => {
    try { await p; } catch (e) { const err = e as { status: number; code: string | null; message: string }; return { status: err.status, code: err.code, detail: err.message }; }
    throw new Error('not refused');
  };

  it('changes exactly the rows the list matches, counting what it leaves alone', async () => {
    const api = home();
    const shown = await api.listAllTransactions({ accountId: 'everyday', limit: 5000 });
    const r = await api.bulkTransactions({ action: 'setCategory', categoryId: 'groceries', filter: { accountId: 'everyday' }, expectedCount: shown.totalCount, fingerprint: shown.fingerprint });
    expect(r.changed + r.unchanged + r.skippedTransfers + r.skippedSplits + r.skippedStartingBalances).toBe(shown.totalCount);
    expect(r.undoStepId).not.toBeNull();
    const after = await api.listAllTransactions({ limit: 5000 });
    for (const t of after.transactions) {
      const was = shown.transactions.find((s) => s.id === t.id);
      const takes = !!was && !was.transferAccountId && !was.splits.length && !was.isStartingBalance;
      if (takes) expect(t.categoryId).toBe('groceries');
    }
    expect(after.transactions.filter((t) => t.accountId !== 'everyday').every((t) => t.categoryId !== 'groceries' || shown.transactions.every((s) => s.id !== t.id))).toBe(true);
  });

  it('counts each kind of row it leaves alone on its own, a row already in the category among them', async () => {
    const api = home();
    const shown = await api.listAllTransactions({ accountId: 'everyday', limit: 5000 });
    const kinds = { transfers: 0, splits: 0, starts: 0, unchanged: 0, changed: 0 };
    for (const t of shown.transactions) {
      if (t.transferAccountId) kinds.transfers++;
      else if (t.isStartingBalance) kinds.starts++;
      else if (t.splits.length) kinds.splits++;
      else if (t.categoryId === 'groceries') kinds.unchanged++;
      else kinds.changed++;
    }
    expect(kinds.unchanged).toBeGreaterThan(0);
    const r = await api.bulkTransactions({ action: 'setCategory', categoryId: 'groceries', filter: { accountId: 'everyday' }, expectedCount: shown.totalCount, fingerprint: shown.fingerprint });
    expect(r.changed).toBe(kinds.changed);
    expect(r.unchanged).toBe(kinds.unchanged);
    expect(r.skippedTransfers).toBe(kinds.transfers);
    expect(r.skippedSplits).toBe(kinds.splits);
    expect(r.skippedStartingBalances).toBe(kinds.starts);
    expect(r.skippedReconciled).toBe(0);
  });

  it('refuses a count that changed, another action, both or neither, and a filter it cannot read, as the server does', async () => {
    const api = home();
    const read = await api.listAllTransactions({ accountId: 'everyday' });
    const shown = read.totalCount, fingerprint = read.fingerprint;
    expect(await problem(api.bulkTransactions({ action: 'setCategory', categoryId: 'groceries', filter: { accountId: 'everyday' }, expectedCount: shown + 1, fingerprint })))
      .toEqual({ status: 409, code: 'bulk_count_changed', detail: `The list has changed since it was shown: ${shown} transactions match now, not ${shown + 1}. Check it again before changing them.` });
    expect(await problem(api.bulkTransactions({ action: 'clear', filter: { accountId: 'everyday' }, expectedCount: shown, fingerprint } as never)))
      .toEqual({ status: 400, code: 'bulk_filter_action', detail: 'Only setCategory can act on everything a filter matches. Tick the rows instead.' });
    expect((await problem(api.bulkTransactions({ action: 'setCategory', categoryId: 'groceries', ids: [], filter: {}, expectedCount: 0, fingerprint } as never))).status).toBe(400);
    expect((await problem(api.bulkTransactions({ action: 'setCategory', categoryId: 'groceries' } as never))).status).toBe(400);
    expect(await problem(api.bulkTransactions({ action: 'setCategory', categoryId: 'groceries', filter: { category: 'Income' }, expectedCount: 0, fingerprint })))
      .toEqual(await problem(api.listAllTransactions({ category: 'Income' })));
    expect(await problem(api.bulkTransactions({ action: 'setCategory', categoryId: 'groceries', filter: { accountId: 'nowhere' }, expectedCount: 0, fingerprint })))
      .toEqual(await problem(api.listAllTransactions({ accountId: 'nowhere' })));
    expect((await api.listAllTransactions({ accountId: 'everyday', category: 'groceries' })).totalCount).toBeLessThan(shown);
  });

  it('refuses without the fingerprint of the list shown, in the server’s words', async () => {
    const api = home();
    const shown = (await api.listAllTransactions({ accountId: 'everyday' })).totalCount;
    expect(await problem(api.bulkTransactions({ action: 'setCategory', categoryId: 'groceries', filter: { accountId: 'everyday' }, expectedCount: shown } as never)))
      .toEqual({ status: 400, code: null, detail: 'fingerprint is required with filter: the fingerprint of the list shown.' });
  });

  it('gives one fingerprint for every row matched whatever the page, and another once a matched row changes', async () => {
    const api = home();
    const whole = (await api.listAllTransactions({ accountId: 'everyday', limit: 5000 })).fingerprint;
    expect((await api.listAllTransactions({ accountId: 'everyday', limit: 1 })).fingerprint).toBe(whole);
    expect((await api.listAllTransactions({ accountId: 'everyday', offset: 2, limit: 1 })).fingerprint).toBe(whole);
    expect((await api.listAllTransactions({})).fingerprint).not.toBe(whole);
    const row = (await api.listAllTransactions({ accountId: 'everyday', limit: 1 })).transactions[0]?.id ?? '';
    await api.updateTransaction(row, { memo: 'seen elsewhere' });
    expect((await api.listAllTransactions({ accountId: 'everyday' })).fingerprint).not.toBe(whole);
  });

  it('refuses when a row left and another joined though the count holds, as the server does', async () => {
    const api = home();
    const shown = await api.listAllTransactions({ category: 'groceries', limit: 5000 });
    const leaving = shown.transactions.find((t) => !t.transferAccountId && !t.splits.length && t.categoryId === 'groceries')?.id ?? '';
    const joining = (await api.listAllTransactions({ category: 'fuel', limit: 5000 })).transactions
      .find((t) => !t.transferAccountId && !t.splits.length && t.categoryId === 'fuel')?.id ?? '';
    expect(leaving && joining).toBeTruthy();
    await api.updateTransaction(leaving, { categoryId: 'fuel' });
    await api.updateTransaction(joining, { categoryId: 'groceries' });
    expect((await api.listAllTransactions({ category: 'groceries' })).totalCount).toBe(shown.totalCount);

    expect(await problem(api.bulkTransactions({ action: 'setCategory', categoryId: 'eating', filter: { category: 'groceries' }, expectedCount: shown.totalCount, fingerprint: shown.fingerprint })))
      .toEqual({ status: 409, code: 'bulk_count_changed', detail: 'The list has changed since it was shown. Check it again before changing them.' });
    expect((await api.listAllTransactions({ category: 'eating', limit: 5000 })).transactions.some((t) => t.id === joining)).toBe(false);
  });
});