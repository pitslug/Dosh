import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';

// GET /transactions (SPEC 4.4, All accounts) as the fixtures answer it: the server's shape, filters, totals, order and
// refusals; and a reconciled row's category changing without an unlock, as ReconciledLock allows.
const home = () => createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);

describe('the fixtures All accounts list', () => {
  it('lists every open account’s rows newest first, each with its account’s name and no running total', async () => {
    const r = await home().listAllTransactions({});
    expect(Object.keys(r).sort()).toEqual(['inCents', 'nextOffset', 'outCents', 'toApproveCount', 'toCategoriseCount', 'totalCount', 'transactions']);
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
});
