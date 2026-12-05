import { describe, expect, it } from 'vitest';
import { ApiError } from '../api';
import type { BudgetCategory, BudgetMonth, LoanTermsRequest, MoveLine } from '../types';
import { createFixtureApi, FIXTURE_BUDGET_ID, type FixtureOptions } from '.';
import { FIXTURE_MONTH } from './seed';

// The closing package of 3 December 2026: owner decisions and review notes, answered by the invented server as the real
// one answers them. Every refusal's words are the server's.
const home = (options: FixtureOptions = {}) => createFixtureApi({ signedIn: true, ...options }).forBudget(FIXTURE_BUDGET_ID);
type Home = ReturnType<typeof home>;
const find = (m: BudgetMonth, id: string): BudgetCategory => {
  const c = m.groups.flatMap((g) => g.categories).flatMap((x) => [x, ...x.items]).find((x) => x.id === id);
  if (!c) throw new Error('missing');
  return c;
};
const terms = (t: Partial<LoanTermsRequest> = {}): LoanTermsRequest =>
  ({ rateBasisPoints: 750, repaymentCents: 45000, frequency: 'monthly', nextDue: '2026-12-20', offsetAccountId: null, ...t });
const billOf = async (api: Home, categoryId: string) =>
  (await api.listScheduledItems()).find((s) => s.kind === 'bill' && s.categoryId === categoryId);
const ingestOne = async (api: Home, accountId: string, importId: string, payeeName: string) =>
  (await api.ingest(accountId, { source: 'test', transactions: [{ importId, date: '2026-12-05', amountCents: -1234, payeeName }] })).results[0]?.transactionId ?? '';
const refusal = async (p: Promise<unknown>) => {
  const e = await p.then(() => null, (x: unknown) => x);
  if (!(e instanceof ApiError)) throw new Error('not refused');
  return { status: e.status, message: e.message };
};
const text = (l: MoveLine) => `${l.line} ${l.kind ?? '-'} ${l.beforeCents}>${l.afterCents} ${l.deltaCents}`;

describe('the closing package in the fixtures', () => {
  it('counts an uncategorised transfer between cash and a loan once, on its cash leg', async () => {
    const transfer = { budgetId: FIXTURE_BUDGET_ID, accountId: 'everyday', transferAccountId: 'mortgage', date: '2026-12-04', amountCents: -30000 };
    const plain = home(), seeded = home({ importedTransfers: [transfer] });
    const count = async (api: Home, id: string) => (await api.listAccounts()).find((a) => a.id === id)?.attentionCount ?? -1;
    expect(await count(seeded, 'everyday')).toBe(await count(plain, 'everyday') + 1);
    expect(await count(seeded, 'mortgage')).toBe(await count(plain, 'mortgage'));
    const banner = async (api: Home) => (await api.listAllTransactions({})).toCategoriseCount;
    expect(await banner(seeded)).toBe(await banner(plain) + 1);
    const none = (await seeded.listAllTransactions({ category: 'none' })).transactions;
    expect(none.filter((t) => t.transferAccountId === 'mortgage' || t.transferAccountId === 'everyday').map((t) => t.accountId)).toEqual(['everyday']);
    // Each leg still asks for the category; only the counting is once.
    const loanLeg = (await seeded.getRegister('mortgage', {})).transactions.find((t) => t.transferAccountId === 'everyday');
    expect([loanLeg?.needsCategory, loanLeg?.countsToCategorise]).toEqual([true, false]);
    // With the cash account closed the loan leg is counted instead (the server's CountedOnItsCashLeg).
    const closed = home({ importedTransfers: [{ ...transfer, accountId: 'oldsave' }] });
    expect(await banner(closed)).toBe(await banner(plain) + 1);
    expect((await closed.getRegister('mortgage', {})).transactions.find((t) => t.transferAccountId === 'oldsave')?.countsToCategorise).toBe(true);
  });

  it('leaves a deleted repayment need deleted when the loan is saved', async () => {
    const api = home();
    const loan = await api.createAccount({ name: 'Sticky loan', group: 'loan', openingCents: 0, asAt: '2026-12-01', loan: terms() });
    const categoryId = loan.paymentCategoryId ?? '';
    await api.deleteScheduledItem((await billOf(api, categoryId))?.id ?? '');
    // The deleted need handed its next date to the loan's terms; the window sends the terms without it.
    expect((await api.listAccounts()).find((a) => a.id === loan.id)?.loan?.nextDue).toBe('2026-12-20');
    const unedited = { ...terms({ repaymentCents: 50000 }), nextDue: undefined };
    await api.updateAccount(loan.id, { loan: unedited });
    expect(await billOf(api, categoryId)).toBeUndefined();
  });

  it('refuses a card or a loan named like a category, on create and rename, in the server’s words', async () => {
    const api = home();
    const where = (await api.listCategories()).find((g) => g.categories.some((c) => c.id === 'groceries'))?.name;
    const taken = { status: 409, message: `There is already a category called Groceries (in ${where}). Names are used once.` };
    expect(await refusal(api.createAccount({ name: 'groceries', group: 'credit', openingCents: 0, asAt: '2026-12-01' }))).toEqual(taken);
    expect(await refusal(api.updateAccount('card', { name: 'Groceries' }))).toEqual(taken);
    // Its own name in another case, and a cash account, are fine.
    await api.updateAccount('card', { name: 'CREDIT CARD' });
    await api.createAccount({ name: 'Groceries', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
  });

  it('reads the budget at the month or the week only, and fund a period answers at the month', async () => {
    const api = home();
    for (const scale of ['fortnight', 'year'] as const) {
      expect(await refusal(api.getBudget(FIXTURE_MONTH, scale, 'now'))).toEqual({ status: 400, message: 'scale must be month or week.' });
      expect(await refusal(api.setAllocation(FIXTURE_MONTH, 'groceries', 100, scale, 'now'))).toEqual({ status: 400, message: 'scale must be month or week.' });
    }
    expect((await api.getBudget(FIXTURE_MONTH, 'week', 'plan')).scale).toBe('week');
    expect(await refusal(api.fundPeriod(FIXTURE_MONTH, { categoryId: 'groceries', scale: 'year', to: 'needed' })))
      .toEqual({ status: 400, message: 'scale must be week, fortnight or month.' });
    expect((await api.fundPeriod(FIXTURE_MONTH, { categoryId: 'groceries', scale: 'fortnight', to: 'needed' })).month.scale).toBe('month');
  });

  it('gives a payment category no spent last month and no average spent', async () => {
    const f = find(await home().getBudget(FIXTURE_MONTH, 'month', 'now'), 'cardpay').funding;
    expect([f?.lastMonthSpentCents, f?.averageSpentCents]).toEqual([null, null]);
  });

  it('seeds the moves list for tests, and gives a gap line when the row past the cap does not join the oldest shown', async () => {
    const held = (await home().categoryMoves(FIXTURE_MONTH, 'groceries')).allocatedCents;
    const from = held - 20100;
    const rows = Array.from({ length: 201 }, (_, i) => ({ before: from + i * 100, after: from + (i + 1) * 100 }));
    const joined = home({ seededMoves: rows.map((r) => ({ budgetId: FIXTURE_BUDGET_ID, month: FIXTURE_MONTH, categoryId: 'groceries', ...r })) });
    const shown = (await joined.categoryMoves(FIXTURE_MONTH, 'groceries')).lines;
    expect(shown).toHaveLength(201);
    expect(shown.slice(199).map(text)).toEqual([`change set ${from + 100}>${from + 200} 100`, `older - 0>${from + 100} ${from + 100}`]);

    const broken = rows.map((r, i) => (i === 0 ? { ...r, after: r.after - 50 } : r));
    const gapped = home({ seededMoves: broken.map((r) => ({ budgetId: FIXTURE_BUDGET_ID, month: FIXTURE_MONTH, categoryId: 'groceries', ...r })) });
    expect((await gapped.categoryMoves(FIXTURE_MONTH, 'groceries')).lines.slice(200).map(text))
      .toEqual([`gap - ${from + 50}>${from + 100} 50`, `older - 0>${from + 50} ${from + 50}`]);
  });

  it('sends approvedNow on a PATCH that sent approveIfReady, and null otherwise', async () => {
    const api = home();
    const ready = await ingestOne(api, 'everyday', 'closing-1', 'Closing Shop One');
    const bare = await ingestOne(api, 'everyday', 'closing-2', 'Closing Shop Two');
    expect((await api.updateTransaction(ready, { categoryId: 'groceries', approveIfReady: true })).approvedNow).toBe(true);
    expect((await api.updateTransaction(bare, { memo: 'still waiting', approveIfReady: true })).approvedNow).toBe(false);
    expect((await api.updateTransaction(bare, { memo: 'plain' })).approvedNow ?? null).toBeNull();
  });

  it('sends sourceUnderfundedCents with a source, and null without', async () => {
    const api = home();
    const shortBefore = find(await api.getBudget(FIXTURE_MONTH, 'month', 'now'), 'groceries').figures.underfundedCents;
    const withSource = await api.fundUnderfunded(FIXTURE_MONTH, undefined, 'month', 'now', false, 'groceries');
    expect(withSource.sourceUnderfundedCents).toBe(shortBefore);
    expect((await api.fundUnderfunded(FIXTURE_MONTH)).sourceUnderfundedCents ?? null).toBeNull();
  });

  it('asks the shape rule, not the flag, when { state } clears a row: a plain tracking row needs a category to clear', async () => {
    const api = home();
    const row = await ingestOne(api, 'super-a', 'closing-3', 'Closing Fund Fee');
    expect(await refusal(api.updateTransaction(row, { state: 'cleared' })))
      .toEqual({ status: 409, message: 'Choose a category before clearing this transaction.' });
  });

  it('takes a repayment’s next due date through its weekend rule, and keeps a set-aside need’s figure when the loan is saved', async () => {
    const api = home();
    // 20 March 2027 is a Saturday.
    const loan = await api.createAccount({ name: 'Weekend loan', group: 'loan', openingCents: 0, asAt: '2026-12-01', loan: terms({ nextDue: '2027-03-20' }) });
    const categoryId = loan.paymentCategoryId ?? '';
    const bill = await billOf(api, categoryId);
    if (!bill) throw new Error('no bill');
    const moved = await api.updateScheduledItem(bill.id, { schedule: { ...bill.schedule, weekendRule: 'nextWeekday' } });
    expect(moved.nextDue).toBe('2027-03-22');
    expect((await api.listAccounts()).find((a) => a.id === loan.id)?.loan?.nextDue).toBe('2027-03-22');

    const monthly = await api.createAccount({ name: 'Set aside loan', group: 'loan', openingCents: 0, asAt: '2026-12-01', loan: terms() });
    const setAsideId = monthly.paymentCategoryId ?? '';
    await api.updateScheduledItem((await billOf(api, setAsideId))?.id ?? '', { mode: 'setAside' });
    const before = find(await api.getBudget(FIXTURE_MONTH, 'month', 'now'), setAsideId).figures.monthNeededCents;
    await api.updateAccount(monthly.id, { loan: terms({ repaymentCents: 50000 }) });
    expect(find(await api.getBudget(FIXTURE_MONTH, 'month', 'now'), setAsideId).figures.monthNeededCents).toBe(before);
  });

  it('recomputes a scheduled item’s next due date and its month’s need when it is changed', async () => {
    const api = home();
    const loan = await api.createAccount({ name: 'Moved loan', group: 'loan', openingCents: 0, asAt: '2026-12-01', loan: terms() });
    const categoryId = loan.paymentCategoryId ?? '';
    const bill = await billOf(api, categoryId);
    if (!bill) throw new Error('no bill');
    const moved = await api.updateScheduledItem(bill.id, { startDate: '2026-12-24', schedule: { ...bill.schedule, dayOfMonth: 24 }, amountCents: 60000 });
    expect(moved.nextDue).toBe('2026-12-24');
    expect((await api.listAccounts()).find((a) => a.id === loan.id)?.loan?.nextDue).toBe('2026-12-24');
    expect(find(await api.getBudget(FIXTURE_MONTH, 'month', 'now'), categoryId).figures.monthNeededCents).toBe(60000);
  });

  it('makes an account a loan with its payment category and repayment need, and refuses loan terms on anything else', async () => {
    const api = home();
    const jar = await api.createAccount({ name: 'Becomes loan', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    expect(await refusal(api.updateAccount(jar.id, { loan: terms() }))).toEqual({ status: 400, message: 'Only a loan account takes loan terms.' });
    expect(await refusal(api.updateAccount(jar.id, { group: 'loan' })))
      .toEqual({ status: 400, message: 'A loan needs its terms: rateBasisPoints, repaymentCents, frequency and nextDue.' });
    const loan = await api.updateAccount(jar.id, { group: 'loan', loan: terms() });
    expect(loan.paymentCategoryId).not.toBeNull();
    expect((await billOf(api, loan.paymentCategoryId ?? ''))?.amountCents).toBe(45000);
    expect(find(await api.getBudget(FIXTURE_MONTH, 'month', 'now'), loan.paymentCategoryId ?? '').kind).toBe('loanPayment');
  });

  it('refuses to close an account holding money in the server’s words', async () => {
    expect(await refusal(home().closeAccount('everyday'))).toMatchObject({ status: 409 });
    const message = (await refusal(home().closeAccount('everyday'))).message;
    expect(message).toMatch(/^Everyday has a balance of -?\$[\d,]+\.\d\d\. An account can only be closed at zero\.$/);
  });
});
