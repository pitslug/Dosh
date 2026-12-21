import { describe, expect, it, vi } from 'vitest';
import type { BudgetApi } from '../api';
import { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } from './index';

const viewer = (onBudgetViewOnly?: (budgetId: string, words: string) => void) => createFixtureApi({ signedIn: true, viewer: 'viewer', onBudgetViewOnly });

/**
 * The reads, and the one write open to a viewer (SPEC 4.39). Named here as well as in the fixtures, so adding one to that list
 * alone fails. The bank accounts list and a loan's figures at its bank are POSTs on the server (each renews a token at
 * openfeed), so a viewer is refused them as any write is.
 */
const OPEN = [
  'categoryMoves', 'categoryTransactions', 'getAssistant', 'getBudget', 'getLoanScenario', 'getNeed', 'getRegister', 'getReport', 'getRunway', 'getSettings', 'getValuations',
  'listAccounts', 'listAllPayees', 'listAllTransactions', 'listBankConnections', 'listCategories', 'listLoanRates', 'listLoanScenarios',
  'listScheduledItems', 'runLoanSimulation', 'searchPayees', 'startLoanSimulation',
];

// Node's types are not in the client's build, hence the casts.
async function source(file: string): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return fs.readFileSync(`${cwd}/../Api/${file}`, 'utf8');
}

describe('view only, per budget (SPEC 4.39)', () => {
  it('says with each budget whether its caller may change it: a person who only views, one who can edit, and an administrator', async () => {
    expect((await viewer().listBudgets()).map((b) => [b.id, b.canEdit])).toEqual([[FIXTURE_BUDGET_ID, false]]);
    expect((await createFixtureApi({ signedIn: true, viewer: 'member' }).listBudgets()).map((b) => b.canEdit)).toEqual([true]);
    const admin = createFixtureApi({ signedIn: true, viewer: 'admin' });
    expect((await admin.listBudgets()).map((b) => b.canEdit)).toEqual([true, true]);
    expect((await admin.renameBudget(FIXTURE_SECOND_BUDGET_ID, 'Another name')).canEdit).toBe(true);
    expect((await admin.createBudget('A third')).canEdit).toBe(true);
  });

  it('refuses every write on a budget its caller may only view with the server’s status, code and words, and reports it; the reads and the simulator’s run still answer', async () => {
    const reported = vi.fn();
    const b = viewer(reported).forBudget(FIXTURE_BUDGET_ID) as unknown as Record<string, (...args: unknown[]) => Promise<unknown>>;
    const writes = Object.keys(b).filter((k) => typeof b[k] === 'function' && !OPEN.includes(k));
    expect(writes.length).toBeGreaterThan(50);
    await Promise.all(writes.map((name) => expect(b[name]?.('x', {}, {}), name)
      .rejects.toMatchObject({ status: 403, code: 'budget_view_only', message: 'You can only view this budget.' })));
    expect(reported).toHaveBeenCalledTimes(writes.length);
    expect(reported).toHaveBeenCalledWith(FIXTURE_BUDGET_ID, 'You can only view this budget.');
    const real = b as unknown as BudgetApi;
    expect((await real.listAccounts()).length).toBeGreaterThan(0);
    const start = await real.startLoanSimulation('mortgage');
    expect(await real.runLoanSimulation(start.inputs)).toBeTruthy();
    expect(reported).toHaveBeenCalledTimes(writes.length);
  });

  it('follows a change of access at once, and answers a budget out of sight as one that does not exist', async () => {
    let give: (budgetId: string, access: 'view' | 'edit' | null) => void = () => undefined;
    const api = createFixtureApi({ signedIn: true, viewer: 'viewer', giveAccess: (g) => { give = g; } });
    const b = api.forBudget(FIXTURE_BUDGET_ID);
    give(FIXTURE_BUDGET_ID, 'edit');
    await expect(b.setAllocation('2026-12', 'fuel', 100, 'month', 'now')).resolves.toBeTruthy();
    give(FIXTURE_BUDGET_ID, null);
    await expect(b.setAllocation('2026-12', 'fuel', 200, 'month', 'now')).rejects.toMatchObject({ status: 404, code: 'budget_not_found' });
    await expect(viewer().forBudget(FIXTURE_SECOND_BUDGET_ID).createCategoryGroup({ name: 'x' })).rejects.toMatchObject({ status: 404, code: 'budget_not_found' });
  });

  it('gives a person, and an invite, each budget with its access, and refuses what the server refuses', async () => {
    const api = createFixtureApi({ signedIn: true, viewer: 'admin' });
    const set = (budgets: unknown, currentPassword?: string) => api.setUserBudgets('u4', { budgets, ...(currentPassword ? { currentPassword } : {}) } as never);
    const home = (access?: string) => ({ budgetId: FIXTURE_BUDGET_ID, ...(access ? { access } : {}) });
    // View to edit is a rise; edit to view, and none, are not.
    await expect(set([home('edit')])).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    await expect(set([home('edit')], 'right')).resolves.toMatchObject({ budgets: [home('edit')] });
    await expect(set([home('view')])).resolves.toMatchObject({ budgets: [home('view')] });
    await expect(set([])).resolves.toMatchObject({ budgets: [] });
    const refusals: [unknown, string][] = [
      [undefined, 'Say which budgets: budgets is required, and may be empty for none.'], [[home()], 'Each budget needs its id and its access, view or edit.'],
      [[home('view'), home('edit')], 'Name each budget once only.'], [[{ budgetId: 'nope', access: 'view' }], 'There is no budget with id nope.'],
    ];
    for (const [bad, words] of refusals) await expect(set(bad)).rejects.toMatchObject({ status: 400, message: words });
    const old = 'This page is from before an update. Reload it and try again.';
    await expect(api.setUserBudgets('u4', { budgets: [], budgetIds: [FIXTURE_BUDGET_ID] } as never)).rejects.toMatchObject({ status: 400, message: old });
    // The server's words, read from its source.
    const grants = await source('Budgets/BudgetGrants.cs');
    for (const words of [...refusals.slice(0, 3).map(([, w]) => w), old]) expect(grants).toContain(`"${words}"`);
    expect(await source('Budgets/BudgetAccessFilter.cs')).toContain('"You can only view this budget."');

    // An invite's name and budgets are judged before the fresh sign-in is asked for.
    const inviting = (displayName: string, budgets: unknown) => api.createInvite({ displayName, isAdmin: false, budgets } as never);
    await expect(inviting('Robin', [home()])).rejects.toMatchObject({ status: 400, message: 'Each budget needs its id and its access, view or edit.' });
    await expect(inviting(' ', [])).rejects.toMatchObject({ status: 400, message: 'Enter a name.' });
    await expect(inviting('Robin', [home('view')])).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });

    const { invite, token } = await api.createInvite({ displayName: 'Robin', isAdmin: false, budgets: [{ budgetId: FIXTURE_BUDGET_ID, access: 'view' }], currentPassword: 'right' });
    expect(invite.budgets).toEqual([home('view')]);
    await api.logout();
    await api.acceptInvite({ token, username: 'robin', password: 'ten letters' });
    expect((await api.listBudgets()).map((b) => [b.id, b.canEdit])).toEqual([[FIXTURE_BUDGET_ID, false]]);
  });
});
