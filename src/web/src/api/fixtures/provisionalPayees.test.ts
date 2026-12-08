import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';

// Provisional payees (SPEC 4.12) as the fixtures answer them, following ProvisionalPayeeTests: a payee a bank feed row makes is
// left out of both payee lists and Delete unused until a row naming it is approved or a person or ingest names it.
const RAW = 'INVENTED MART 5434 NOWHERE';
const FED = { budgetId: FIXTURE_BUDGET_ID, accountId: 'everyday', date: '2026-12-08', amountCents: -1234, payeeName: RAW };
const serve = (rows = [FED]) => createFixtureApi({ signedIn: true, fedRows: rows }).forBudget(FIXTURE_BUDGET_ID);
type Api = ReturnType<typeof serve>;
const fedRow = async (api: Api, payeeName = RAW) => {
  const row = (await api.getRegister('everyday', {})).transactions.find((t) => t.date === FED.date && t.payeeName === payeeName);
  if (!row) throw new Error('no fed row');
  return row;
};
const must = <T,>(v: T | null | undefined): T => { if (v === null || v === undefined) throw new Error('missing'); return v; };
const searched = async (api: Api, query: string) => (await api.searchPayees(query)).map((p) => p.name);
const listed = async (api: Api) => (await api.listAllPayees()).map((p) => p.name);
const unusedCount = async (api: Api) => (await api.listAllPayees()).filter((p) => p.unused).length;

describe('the fixtures on a provisional payee', () => {
  it('name it on the fed row but offer it in neither list', async () => {
    const api = serve();
    expect(await fedRow(api)).toMatchObject({ needsApproval: true, state: 'uncleared', payeeName: RAW });
    expect(await searched(api, 'INVENTED MART')).not.toContain(RAW);
    expect(await searched(api, '')).not.toContain(RAW);
    expect(await listed(api)).not.toContain(RAW);
  });

  it('keep the raw payee hidden and out of Delete unused after the waiting row is renamed', async () => {
    const api = serve();
    const row = await fedRow(api);
    await api.updateTransaction(row.id, { payeeName: 'Invented Mart' });
    expect(await listed(api)).toContain('Invented Mart');
    expect(await listed(api)).not.toContain(RAW);
    const unused = await unusedCount(api);
    expect((await api.deleteUnusedPayees(unused)).deletedCount).toBe(unused);
    // No row names it now, yet Delete unused left it: naming it again on the row finds it, and confirms it.
    expect((await api.getRegister('everyday', {})).transactions.some((t) => t.payeeName === RAW)).toBe(false);
    await api.updateTransaction(row.id, { payeeName: RAW });
    expect(await listed(api)).toContain(RAW);
  });

  it('leave a payee that already exists as it is', async () => {
    const api = serve([{ ...FED, payeeName: 'Harvest Lane Grocer' }]);
    expect(await listed(api)).toContain('Harvest Lane Grocer');
  });

  it('confirm it when Save with approveIfReady approves the row, and not when the row stays waiting', async () => {
    const api = serve();
    const row = await fedRow(api);
    await api.updateTransaction(row.id, { memo: 'Still waiting', approveIfReady: true });
    expect(await listed(api)).not.toContain(RAW);
    const answer = await api.updateTransaction(row.id, { categoryId: 'groceries', approveIfReady: true });
    expect(answer.approvedNow).toBe(true);
    expect(await listed(api)).toContain(RAW);
    expect(await searched(api, 'INVENTED MART')).toContain(RAW);
  });

  it('confirm it when a tick approves the row', async () => {
    const api = serve();
    const row = await fedRow(api);
    await api.updateTransaction(row.id, { categoryId: 'groceries' });
    expect(await listed(api)).not.toContain(RAW);
    await api.updateTransaction(row.id, { state: 'cleared' });
    expect(await listed(api)).toContain(RAW);
  });

  it("confirm it when a bulk clear approves the row, and leave a skipped row's payee provisional", async () => {
    const other = 'INVENTED CAFE 0002';
    const api = serve([FED, { ...FED, payeeName: other, amountCents: -500 }]);
    const row = await fedRow(api);
    const skipped = await fedRow(api, other);
    await api.updateTransaction(row.id, { categoryId: 'groceries' });
    const result = await api.bulkTransactions({ ids: [row.id, skipped.id], action: 'clear' });
    expect(result.skippedNoCategory).toBe(1);
    expect(await listed(api)).toContain(RAW);
    expect(await listed(api)).not.toContain(other);
  });

  it('merge it into a listed payee renamed to its name, its waiting rows moving across, and still refuse a listed name', async () => {
    const api = serve([FED, { ...FED, amountCents: -500 }]);
    const grocer = (await api.listAllPayees()).find((p) => p.name === 'Harvest Lane Grocer');
    if (!grocer) throw new Error('no grocer');
    const renamed = await api.updatePayee(grocer.id, { name: 'Invented Mart 5434 Nowhere' });
    expect(renamed.name).toBe('Invented Mart 5434 Nowhere');
    expect(renamed.otherNames.map((n) => n.name)).toContain('Harvest Lane Grocer');
    const rows = (await api.getRegister('everyday', {})).transactions.filter((t) => t.date === FED.date && t.needsApproval);
    expect(rows.map((t) => [t.payeeId, t.payeeName])).toEqual([[grocer.id, 'Invented Mart 5434 Nowhere'], [grocer.id, 'Invented Mart 5434 Nowhere']]);
    expect((await api.listAllPayees()).filter((p) => p.name.toUpperCase() === RAW)).toHaveLength(1);
    await expect(api.updatePayee(grocer.id, { name: 'Evergas' }))
      .rejects.toMatchObject({ status: 409, message: 'Another payee already answers to Evergas. Merge this payee into it instead.' });
  });

  it('confirm it when the Payees window acts on it by id: a merge into it, or a change to it', async () => {
    let api = serve();
    const raw = must((await fedRow(api)).payeeId);
    const grocer = must((await api.listAllPayees()).find((p) => p.name === 'Harvest Lane Grocer'));
    await api.mergePayee(grocer.id, raw);
    expect(await listed(api)).toContain(RAW);

    api = serve();
    await api.updatePayee(must((await fedRow(api)).payeeId), { lastCategoryId: 'groceries' });
    expect(await listed(api)).toContain(RAW);
  });

  it('confirm it when a person types it on a new row or ingest names it', async () => {
    let api = serve();
    await api.createTransaction({ accountId: 'everyday', date: '2026-12-09', amountCents: -700, payeeName: 'invented mart 5434 nowhere', categoryId: 'groceries' });
    expect(await listed(api)).toContain(RAW);

    api = serve();
    await api.ingest('everyday', { source: 'test', transactions: [{ importId: 'test:p1', date: '2026-12-09', amountCents: -900, payeeName: RAW }] });
    expect(await listed(api)).toContain(RAW);
  });
});
