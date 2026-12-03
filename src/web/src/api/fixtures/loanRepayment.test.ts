import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';
import { FIXTURE_MONTH } from './seed';
import type { BudgetCategory, BudgetMonth, LoanTermsRequest } from '../types';

// LoanRepaymentBill.SyncAsync and SetActiveAsync in the invented server: a loan's repayment need follows its terms
// unless the owner changed it, goes off when the loan closes and comes back on when it reopens.
const home = () => createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);
type Home = ReturnType<typeof home>;
const find = (m: BudgetMonth, id: string): BudgetCategory => {
  const c = m.groups.flatMap((g) => g.categories).flatMap((x) => [x, ...x.items]).find((x) => x.id === id);
  if (!c) throw new Error('missing');
  return c;
};
const terms = (t: Partial<LoanTermsRequest> = {}): LoanTermsRequest =>
  ({ rateBasisPoints: 750, repaymentCents: 45000, frequency: 'monthly', nextDue: '2026-12-20', offsetAccountId: null, ...t });
const newLoan = async (api: Home, name: string, t: Partial<LoanTermsRequest> = {}) => {
  const loan = await api.createAccount({ name, group: 'loan', openingCents: 0, asAt: '2026-12-01', loan: terms(t) });
  return { id: loan.id, categoryId: loan.paymentCategoryId ?? '' };
};
const billOf = async (api: Home, categoryId: string) => {
  const bill = (await api.listScheduledItems()).find((s) => s.kind === 'bill' && s.categoryId === categoryId);
  if (!bill) throw new Error('no bill');
  return bill;
};
const monthNeeded = async (api: Home, categoryId: string) =>
  find(await api.getBudget(FIXTURE_MONTH, 'month', 'now'), categoryId).figures.monthNeededCents;

describe('a loan’s repayment need in the fixtures', () => {
  it('follows a new repayment amount while the need still has the old one', async () => {
    const api = home();
    const loan = await newLoan(api, 'Repay amount loan');
    await api.updateAccount(loan.id, { loan: terms({ repaymentCents: 50000 }) });
    expect(await billOf(api, loan.categoryId)).toMatchObject({ amountCents: 50000, startDate: '2026-12-20', nextDue: '2026-12-20' });
    expect(await monthNeeded(api, loan.categoryId)).toBe(50000);
  });

  it('follows a new frequency and next-due date while the need still has the plain schedule', async () => {
    const api = home();
    const loan = await newLoan(api, 'Repay schedule loan');
    await api.updateAccount(loan.id, { loan: terms({ repaymentCents: 20000, frequency: 'fortnightly', nextDue: '2026-12-14' }) });
    expect(await billOf(api, loan.categoryId)).toMatchObject({
      amountCents: 20000, startDate: '2026-12-14', nextDue: '2026-12-14', schedule: { pattern: 'everyNWeeks', anchor: '2026-12-14', everyN: 2 },
    });
    expect(await monthNeeded(api, loan.categoryId)).toBe(40000);
  });

  it('keeps an amount the owner changed when the repayment changes', async () => {
    const api = home();
    const loan = await newLoan(api, 'Owner amount loan');
    await api.updateScheduledItem((await billOf(api, loan.categoryId)).id, { amountCents: 47000 });
    await api.updateAccount(loan.id, { loan: terms({ repaymentCents: 50000, nextDue: '2026-12-22' }) });
    expect(await billOf(api, loan.categoryId)).toMatchObject({ amountCents: 47000, startDate: '2026-12-22', nextDue: '2026-12-22' });
  });

  it('keeps a schedule the owner changed when the terms change', async () => {
    const api = home();
    const loan = await newLoan(api, 'Owner schedule loan');
    const bill = await billOf(api, loan.categoryId);
    await api.updateScheduledItem(bill.id, { schedule: { ...bill.schedule, weekendRule: 'nextWeekday' } });
    await api.updateAccount(loan.id, { loan: terms({ repaymentCents: 50000, frequency: 'weekly', nextDue: '2026-12-15' }) });
    // The frequency changed under a schedule that stayed put, so the amount stays too.
    expect(await billOf(api, loan.categoryId)).toMatchObject({ amountCents: 45000, startDate: '2026-12-20', schedule: { pattern: 'monthlyOnDay', dayOfMonth: 20, weekendRule: 'nextWeekday' } });
  });

  it('treats a next-due date that is one of the need’s own dates as the same schedule', async () => {
    const api = home();
    const loan = await newLoan(api, 'Same schedule loan');
    await api.updateAccount(loan.id, { loan: terms({ nextDue: '2027-01-20' }) });
    expect(await billOf(api, loan.categoryId)).toMatchObject({ startDate: '2026-12-20', nextDue: '2026-12-20' });
  });

  it('creates nothing for a loan whose category has a monthly need instead', async () => {
    const api = home();
    await api.updateAccount('mortgage', { loan: { rateBasisPoints: 550, repaymentCents: 330000, frequency: 'monthly', nextDue: '2026-12-21', offsetAccountId: 'offset' } });
    expect((await api.listScheduledItems()).some((s) => s.categoryId === 'homeloan')).toBe(false);
  });

  it('switches the need off when the loan closes and on when it reopens, moving a passed start to the next date', async () => {
    const api = home();
    const loan = await newLoan(api, 'Close reopen loan', { nextDue: '2026-11-20' });
    expect(await billOf(api, loan.categoryId)).toMatchObject({ isActive: true, startDate: '2026-11-20', nextDue: '2026-12-20' });
    await api.closeAccount(loan.id);
    expect(await billOf(api, loan.categoryId)).toMatchObject({ isActive: false, nextDue: null });
    expect(await monthNeeded(api, loan.categoryId)).toBe(0);
    await api.reopenAccount(loan.id);
    expect(await billOf(api, loan.categoryId)).toMatchObject({ isActive: true, startDate: '2026-12-20', nextDue: '2026-12-20' });
    expect(await monthNeeded(api, loan.categoryId)).toBe(45000);
  });

  it('reopening an open loan moves nothing', async () => {
    const api = home();
    const loan = await newLoan(api, 'Open reopen loan', { nextDue: '2026-11-20' });
    await api.reopenAccount(loan.id);
    expect(await billOf(api, loan.categoryId)).toMatchObject({ isActive: true, startDate: '2026-11-20' });
  });

  it('starts a closed loan’s new schedule from today when its stored next-due date is unchanged, and moves that date on', async () => {
    const api = home();
    const loan = await newLoan(api, 'Stale date loan', { nextDue: '2026-11-20' });
    await api.closeAccount(loan.id);
    await api.updateAccount(loan.id, { loan: terms({ frequency: 'fortnightly', nextDue: '2026-11-20' }) });
    // Every two weeks from 20 November: 4 December, then 18 December, the first on or after today (10 December).
    expect(await billOf(api, loan.categoryId)).toMatchObject({ startDate: '2026-12-18', isActive: false, schedule: { pattern: 'everyNWeeks', everyN: 2 } });
    expect((await api.listAccounts()).find((a) => a.id === loan.id)?.loan?.nextDue).toBe('2026-12-18');
  });

  it('reports the active need’s next due date as the loan’s', async () => {
    const api = home();
    const loan = await newLoan(api, 'Reported date loan', { nextDue: '2026-11-20' });
    expect((await api.listAccounts()).find((a) => a.id === loan.id)?.loan?.nextDue).toBe('2026-12-20');
  });
});
