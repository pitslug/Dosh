import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } from '.';

// What a transaction's state means (SPEC 4.20) in the invented server, as TransactionWriter.SetState and AccountBalances do it.
const trial = () => createFixtureApi({ signedIn: true }).forBudget(FIXTURE_SECOND_BUDGET_ID);
type Budget = ReturnType<typeof trial>;
const find = async (api: Budget, account: string, payee: string) => {
  const t = (await api.getRegister(account, {})).transactions.find((r) => r.payeeName === payee);
  if (!t) throw new Error(`no ${payee}`);
  return t;
};
const kingfisher = (api: Budget) => find(api, 'tr-spending', 'Kingfisher Craft Supplies');

describe('marking a bank row not cleared', () => {
  it.each(['state', 'cleared', 'bulk', 'unlock'])('puts it back to waiting for approval, by %s; undo and redo restore it', async (path) => {
    const api = trial();
    const { id } = await kingfisher(api);
    await api.updateTransaction(id, { state: 'cleared' });
    let before = 'cleared';
    if (path === 'unlock') {
      const account = (await api.listAccounts()).find((a) => a.id === 'tr-spending');
      await api.reconcileAccount('tr-spending', { bankBalanceCents: account?.clearedBalanceCents ?? 0, addBalancingTransaction: false });
      before = 'reconciled';
    }
    const answer = path === 'bulk' ? await api.bulkTransactions({ ids: [id], action: 'unclear' })
      : await api.updateTransaction(id, (path === 'state' ? { state: 'uncleared' } : path === 'cleared' ? { cleared: false } : { unlock: true, state: 'uncleared' }) as never);
    const now = async () => { const t = await kingfisher(api); return [t.state, t.needsApproval, t.proposedMatch]; };
    expect(await now()).toEqual(['uncleared', true, true]);
    await api.undoStep(answer.undoStepId ?? '');
    expect(await now()).toEqual([before, false, false]);
    await api.redoStep(answer.undoStepId ?? '');
    expect(await now()).toEqual(['uncleared', true, true]);
  });

  it.each(['state', 'bulk'])('leaves a row typed by hand not cleared, by %s', async (path) => {
    const api = trial();
    const { id } = await find(api, 'tr-spending', 'Paperbark Bakery');
    if (path === 'bulk') await api.bulkTransactions({ ids: [id], action: 'unclear' });
    else await api.updateTransaction(id, { state: 'uncleared' });
    expect(await find(api, 'tr-spending', 'Paperbark Bakery')).toMatchObject({ state: 'uncleared', needsApproval: false });
  });
});

describe('an account’s balance line', () => {
  it('adds up, To approve being the rows waiting for approval', async () => {
    const api = createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);
    const accounts = await api.listAccounts();
    for (const a of accounts) expect(a.clearedBalanceCents + a.toApproveCents + a.notClearedCents, a.name).toBe(a.balanceCents);
    expect(accounts.find((a) => a.id === 'everyday')).toMatchObject({ toApproveCents: -16730 - 1250 - 17130, notClearedCents: -3460 - 6500 });
    for (const a of accounts.filter((x) => x.group === 'tracking')) expect([a.name, a.toApproveCents, a.notClearedCents]).toEqual([a.name, 0, 0]);
  });
});
