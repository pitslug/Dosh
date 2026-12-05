import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';
import type { ApiError } from '../api';
import type { TransactionState } from '../types';

// A transfer arriving as one leg only (owner, 5 December 2026; SPEC 2.4, 4.4) as the fixtures answer it, in the server's
// shape and words (LoneTransferLegTests): flagged and counted as the ordinary row it is, and a category written on it makes it
// one. The fixtures judge a leg lone when no row mirrors it (a simplification of the server's pair id).
const LONE = { budgetId: FIXTURE_BUDGET_ID, accountId: 'everyday', transferAccountId: 'bills', date: '2026-12-08', amountCents: -12000 };
const serve = (over: Partial<typeof LONE> & { state?: TransactionState } = {}) =>
  createFixtureApi({ signedIn: true, loneLegs: [{ ...LONE, ...over }] }).forBudget(FIXTURE_BUDGET_ID);
const loneIn = async (api: ReturnType<typeof serve>, account = LONE.accountId) =>
  (await api.getRegister(account, {})).transactions.find((t) => t.date === LONE.date && Math.abs(t.amountCents) === 12000);
const must = <T,>(v: T | undefined): T => { if (v === undefined) throw new Error('no such row'); return v; };
const refusal = async (p: Promise<unknown>) => { try { await p; } catch (e) { return e as ApiError; } throw new Error('not refused'); };

describe('the fixtures on a lone transfer leg', () => {
  it('flag it, count it and carry no transfer category', async () => {
    const api = serve();
    const row = await loneIn(api);
    expect(row).toMatchObject({ loneLeg: true, needsCategory: true, needsAttention: true, countsToCategorise: true, transferCategory: null, transferAccountId: 'bills' });
    expect((await api.listAccounts()).find((a) => a.id === 'everyday')?.attentionCount).toBeGreaterThanOrEqual(1);
    const all = await api.listAllTransactions({ category: 'none' });
    expect(all.transactions.some((t) => t.id === row?.id)).toBe(true);
    const hidden = await api.listAllTransactions({ transfers: 'hide' });
    expect(hidden.transactions.some((t) => t.id === row?.id)).toBe(true);
  });

  it('take a category or income written on it as simply its own, the transfer kept and the flag gone', async () => {
    let api = serve();
    let row = await loneIn(api);
    await api.updateTransaction(must(row).id, { categoryId: 'groceries' });
    expect(await loneIn(api)).toMatchObject({ transferAccountId: 'bills', categoryId: 'groceries', loneLeg: true, needsCategory: false });
    expect((await api.getRegister('bills', {})).transactions.some((t) => t.date === LONE.date && t.amountCents === 12000)).toBe(false);

    api = serve();
    row = await loneIn(api);
    await api.updateTransaction(must(row).id, { isIncome: true });
    expect(await loneIn(api)).toMatchObject({ transferAccountId: 'bills', isIncome: true, loneLeg: true, needsCategory: false });

    api = serve();
    row = await loneIn(api);
    await api.updateTransaction(must(row).id, { transferAccountId: null, payeeName: 'Lone Leg Newsagent', categoryId: 'groceries' });
    expect(await loneIn(api)).toMatchObject({ transferAccountId: null, payeeName: 'Lone Leg Newsagent', loneLeg: false });
  });

  it('keep it lone through any other edit, creating no other leg, and refuse clearing it without a category', async () => {
    const api = serve();
    const row = await loneIn(api);
    await api.updateTransaction(must(row).id, { memo: 'Still on its own' });
    expect(await loneIn(api)).toMatchObject({ transferAccountId: 'bills', loneLeg: true, memo: 'Still on its own' });
    expect((await api.getRegister('bills', {})).transactions.some((t) => t.date === LONE.date && t.amountCents === 12000)).toBe(false);
    const e = await refusal(api.updateTransaction(must(row).id, { cleared: true }));
    expect([e.status, e.message]).toEqual([409, 'Choose a category before clearing this transaction.']);    // The tick ({ state }) judges the stored row by the same rule.
    const ticked = await refusal(api.updateTransaction(must(row).id, { state: 'cleared' }));
    expect([ticked.status, ticked.message]).toEqual([409, 'Choose a category before clearing this transaction.']);
  });

  it('ask nothing of a lone loan leg: a plain row on a loan takes no category', async () => {
    const api = serve({ accountId: 'mortgage', transferAccountId: 'everyday', amountCents: 12000 });
    expect(await loneIn(api, 'mortgage')).toMatchObject({ loneLeg: true, needsCategory: false, countsToCategorise: false });
  });

  it('make it a whole transfer again when the account is named', async () => {
    const api = serve();
    const row = await loneIn(api);
    await api.updateTransaction(must(row).id, { transferAccountId: 'bills' });
    expect(await loneIn(api)).toMatchObject({ transferAccountId: 'bills', loneLeg: false, needsCategory: false });
    expect((await api.getRegister('bills', {})).transactions.some((t) => t.transferAccountId === 'everyday' && t.date === LONE.date && t.amountCents === 12000)).toBe(true);
  });

  it('flag a lone card leg and make it card spending on the category chosen', async () => {
    const api = serve({ accountId: 'card', transferAccountId: 'everyday', amountCents: 12000 });
    const row = await loneIn(api, 'card');
    expect(row).toMatchObject({ loneLeg: true, needsCategory: true, transferCategory: null });
    await api.updateTransaction(must(row).id, { categoryId: 'groceries' });
    expect(await loneIn(api, 'card')).toMatchObject({ transferAccountId: 'everyday', categoryId: 'groceries', loneLeg: true, needsCategory: false });
  });

  it('give a reconciled one a category and keep it reconciled, its transfer locked', async () => {
    const api = serve({ state: 'reconciled' });
    const row = await loneIn(api);
    await api.updateTransaction(must(row).id, { categoryId: 'groceries' });
    expect(await loneIn(api)).toMatchObject({ transferAccountId: 'bills', categoryId: 'groceries', state: 'reconciled' });
    const e = await refusal(api.updateTransaction(must(row).id, { transferAccountId: null }));
    expect([e.status, e.message]).toEqual([409, 'This transaction is reconciled. Unlock it before changing it.']);
  });

  it('reach it with bulk setCategory and count a reconciled one, as the plain row it is', async () => {
    const api = serve({ state: 'reconciled' });
    const row = must(await loneIn(api));
    const list = await api.listAllTransactions({ category: 'none' });
    expect(list.transactions.some((t) => t.id === row.id)).toBe(true);
    expect(list.reconciledCount).toBeGreaterThanOrEqual(1);
    expect(list.reconciledIncomeCount).toBeGreaterThanOrEqual(1);
    const result = await api.bulkTransactions({ ids: [row.id], action: 'setCategory', categoryId: 'groceries' });
    expect(result).toMatchObject({ changed: 1, skippedTransfers: 0 });
    expect(await loneIn(api)).toMatchObject({ transferAccountId: 'bills', categoryId: 'groceries', state: 'reconciled' });
    // To Unallocated too: a lone cash leg takes income as a plain cash row does.
    expect(await api.bulkTransactions({ ids: [row.id], action: 'setCategory', isIncome: true })).toMatchObject({ changed: 1, skippedNoIncome: 0 });
  });

  it('delete only the lone leg, and both legs of a whole transfer', async () => {
    const api = serve();
    const row = await loneIn(api);
    const billsBefore = (await api.getRegister('bills', {})).transactions.length;
    await api.deleteTransaction(must(row).id);
    expect(await loneIn(api)).toBeUndefined();
    expect((await api.getRegister('bills', {})).transactions.length).toBe(billsBefore);

    // A whole transfer: deleting one leg deletes the other too, as the server does.
    const made = await api.createTransaction({ accountId: 'everyday', date: '2026-12-09', amountCents: -3000, transferAccountId: 'bills' });
    await api.deleteTransaction(made.id);
    expect((await api.getRegister('bills', {})).transactions.some((t) => t.transferAccountId === 'everyday' && t.date === '2026-12-09')).toBe(false);
    // And through the bulk delete.
    const bulk = await api.createTransaction({ accountId: 'everyday', date: '2026-12-11', amountCents: -4000, transferAccountId: 'bills' });
    await api.bulkTransactions({ ids: [bulk.id], action: 'delete' });
    expect((await api.getRegister('bills', {})).transactions.some((t) => t.transferAccountId === 'everyday' && t.date === '2026-12-11')).toBe(false);
  });
});
