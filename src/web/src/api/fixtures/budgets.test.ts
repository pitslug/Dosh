import { describe, expect, it, vi } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } from '.';

// The invented server keeps each budget's data apart, as the real one does (SPEC 4.10).
const admin = () => createFixtureApi({ signedIn: true, viewer: 'admin' });

describe('fixture budgets', () => {
  it('lists every budget for an administrator, by name, and only their own for a member', async () => {
    expect((await admin().listBudgets()).map((b) => b.name)).toEqual(['Household', 'Trying things out']);
    expect((await createFixtureApi({ signedIn: true, viewer: 'member' }).listBudgets()).map((b) => b.id)).toEqual([FIXTURE_BUDGET_ID]);
  });

  it('keeps each budget’s rows apart and marks every row with its budget', async () => {
    const api = admin();
    const home = await api.forBudget(FIXTURE_BUDGET_ID).listAccounts();
    const trial = await api.forBudget(FIXTURE_SECOND_BUDGET_ID).listAccounts();
    expect(home.map((a) => a.id)).toContain('everyday');
    expect(trial.map((a) => a.id)).toEqual(['tr-spending', 'tr-card']);
    expect(trial.every((a) => a.budgetId === FIXTURE_SECOND_BUDGET_ID)).toBe(true);
    const month = await api.forBudget(FIXTURE_SECOND_BUDGET_ID).getBudget('2026-12', 'month', 'now');
    expect(month.budgetId).toBe(FIXTURE_SECOND_BUDGET_ID);
    expect(month.unallocatedCents).toBe(61000);
    // A change in one budget moves nothing in the other.
    await api.forBudget(FIXTURE_SECOND_BUDGET_ID).setAllocation('2026-12', 'tr-hobbies', 6000);
    expect((await api.forBudget(FIXTURE_BUDGET_ID).getBudget('2026-12', 'month', 'now')).unallocatedCents).toBe(34200);
  });

  it('answers budget_not_found for a budget the caller cannot see, and reports it', async () => {
    const onBudgetNotFound = vi.fn();
    const member = createFixtureApi({ signedIn: true, viewer: 'member', onBudgetNotFound });
    await expect(member.forBudget(FIXTURE_SECOND_BUDGET_ID).listAccounts()).rejects.toMatchObject({ status: 404, code: 'budget_not_found' });
    await expect(member.forBudget('no-such-budget').listAccounts()).rejects.toMatchObject({ status: 404, code: 'budget_not_found' });
    expect(onBudgetNotFound.mock.calls).toEqual([[FIXTURE_SECOND_BUDGET_ID], ['no-such-budget']]);
  });

  it('deletes a budget only with the exact name and a fresh sign-in, and its routes then answer budget_not_found', async () => {
    const api = admin();
    await expect(api.deleteBudget(FIXTURE_SECOND_BUDGET_ID, { confirmName: 'trying things out', proof: { password: 'right' } })).rejects.toMatchObject({ status: 400 });
    await expect(api.deleteBudget(FIXTURE_SECOND_BUDGET_ID, { confirmName: 'Trying things out' })).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    await api.deleteBudget(FIXTURE_SECOND_BUDGET_ID, { confirmName: 'Trying things out', proof: { password: 'right' } });
    expect((await api.listBudgets()).map((b) => b.id)).toEqual([FIXTURE_BUDGET_ID]);
    await expect(api.forBudget(FIXTURE_SECOND_BUDGET_ID).listAccounts()).rejects.toMatchObject({ code: 'budget_not_found' });
  });

  it('needs a fresh sign-in to give someone a budget, not to take one away', async () => {
    const api = admin();
    await expect(api.setUserBudgets('u2', { budgets: [{ budgetId: FIXTURE_BUDGET_ID, access: 'edit' }, { budgetId: FIXTURE_SECOND_BUDGET_ID, access: 'edit' }] })).rejects.toMatchObject({ status: 403 });
    await expect(api.setUserBudgets('u2', { budgets: [] })).resolves.toMatchObject({ budgets: [] });
    await expect(api.setUserBudgets('u2', { budgets: [{ budgetId: 'nope', access: 'edit' }] })).rejects.toMatchObject({ status: 400 });
  });

  it('gives the budgets on an invite to the person who accepts it', async () => {
    const api = admin();
    const { token } = await api.createInvite({ displayName: 'Robin', isAdmin: false, budgets: [{ budgetId: FIXTURE_SECOND_BUDGET_ID, access: 'edit' }], proof: { password: 'right' } });
    await api.logout();
    await api.acceptInvite({ token, username: 'robin', password: 'long-enough-1' });
    expect((await api.listBudgets()).map((b) => b.id)).toEqual([FIXTURE_SECOND_BUDGET_ID]);
  });
});
