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
  // TransactionShape.Check, HandNew: a transfer between cash and a loan or tracking account carries a budget effect on its
  // cash leg, so it needs a category from whichever side it is entered (TransactionRules.ChooseCategory).
  it.each([
    ['cash to a loan', 'bills', 'mortgage'],
    ['a loan to cash', 'mortgage', 'bills'],
    ['cash to a tracking account', 'everyday', 'super-a'],
    ['a tracking account to cash', 'super-a', 'everyday'],
  ])('refuses a hand-entered transfer from %s with no category, and saves nothing', async (_, accountId, transferAccountId) => {
    const api = home();
    const before = (await api.getRegister(accountId, {})).transactions.length;
    await expect(api.createTransaction({ accountId, date: '2026-12-10', amountCents: -40000, transferAccountId }))
      .rejects.toMatchObject({ status: 400, message: 'Choose a category for this transaction.' });
    expect((await api.getRegister(accountId, {})).transactions.length).toBe(before);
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
    const body = { categoryId: 'groceries', cleared: true, approveIfReady: true } as unknown as UpdateTransactionRequest;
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
