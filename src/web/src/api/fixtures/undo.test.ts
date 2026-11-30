import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID, type FixtureUndoAnswer } from '.';
import { FIXTURE_MONTH } from './seed';

function must<T>(v: T | null | undefined): T {
  if (v === null || v === undefined) throw new Error('missing');
  return v;
}
function setup() {
  const undoAnswers: FixtureUndoAnswer[] = [];
  const api = createFixtureApi({ signedIn: true, undoAnswers });
  return { home: api.forBudget(FIXTURE_BUDGET_ID), undoAnswers };
}
const leafOf = async (home: ReturnType<typeof setup>['home'], id: string) => {
  const m = await home.getBudget(FIXTURE_MONTH, 'month', 'now');
  for (const g of m.groups) for (const c of g.categories) for (const x of [c, ...c.items]) if (x.id === id) return { month: m, figures: x.figures };
  throw new Error('no such category');
};
const ids = async (home: ReturnType<typeof setup>['home']) => (await home.getRegister('everyday', {})).transactions.map((t) => t.id);

describe('undo and redo in the fixtures', () => {
  it('undo an added row and redo it with the same id; a repeated undo answers the same and changes nothing', async () => {
    const { home } = setup();
    const t = await home.createTransaction({ accountId: 'everyday', date: '2026-12-10', amountCents: -4520, payeeName: 'Woolworths', categoryId: 'groceries' });
    const stepId = must(t.undoStepId);
    const undone = await home.undoStep(stepId);
    expect(undone).toEqual({ id: stepId, kind: 'register', isUndone: true, transactionIds: [], months: [] });
    expect(await ids(home)).not.toContain(t.id);
    expect(await home.undoStep(stepId)).toEqual(undone);
    const redone = await home.redoStep(stepId);
    expect(redone).toEqual({ id: stepId, kind: 'register', isUndone: false, transactionIds: [t.id], months: [] });
    expect(await ids(home)).toContain(t.id);
  });

  it('answer a delete with its step, and bring the row back on undo', async () => {
    const { home } = setup();
    const before = (await home.getRegister('everyday', {})).transactions.find((t) => t.state === 'uncleared');
    const { undoStepId } = await home.deleteTransaction(must(before).id);
    expect(await ids(home)).not.toContain(must(before).id);
    const r = await home.undoStep(must(undoStepId));
    expect(r.transactionIds).toEqual([must(before).id]);
    const back = (await home.getRegister('everyday', {})).transactions.find((t) => t.id === must(before).id);
    expect(back?.amountCents).toBe(must(before).amountCents);
    expect(back?.undoStepId).toBeNull();
  });

  it('undo a reconcile: its rows are cleared again and the last reconciled date goes back', async () => {
    const { home } = setup();
    const was = must((await home.listAccounts()).find((a) => a.id === 'everyday'));
    const cleared = (await home.getRegister('everyday', {})).transactions.filter((t) => t.state === 'cleared').map((t) => t.id);
    const r = await home.reconcileAccount('everyday', { bankBalanceCents: was.clearedBalanceCents, addBalancingTransaction: false });
    expect(r.reconciled).toBe(true);
    await home.undoStep(must(r.undoStepId));
    const after = (await home.getRegister('everyday', {})).transactions;
    expect(after.filter((t) => cleared.includes(t.id)).every((t) => t.state === 'cleared')).toBe(true);
    expect(must((await home.listAccounts()).find((a) => a.id === 'everyday')).lastReconciledAt).toBe(was.lastReconciledAt);
  });

  it('answer undo_stale, changing nothing, when a row in the step was changed afterwards', async () => {
    const { home } = setup();
    const t = await home.createTransaction({ accountId: 'everyday', date: '2026-12-10', amountCents: -4520, payeeName: 'Woolworths', categoryId: 'groceries' });
    await home.updateTransaction(t.id, { memo: 'later' });
    await expect(home.undoStep(must(t.undoStepId))).rejects.toMatchObject({
      status: 409, code: 'undo_stale', message: 'This was changed afterwards, so it cannot be undone.',
    });
    expect(await ids(home)).toContain(t.id);
  });

  it('answer undo_step_gone for an id it never gave', async () => {
    const { home } = setup();
    await expect(home.undoStep('nope')).rejects.toMatchObject({ status: 404, code: 'undo_step_gone', message: 'This can no longer be undone.' });
    await expect(home.redoStep('nope')).rejects.toMatchObject({ status: 404, code: 'undo_step_gone', message: 'This can no longer be undone.' });
  });

  it('give no step for a bulk change that changed nothing, or an allocation left as it was', async () => {
    const { home } = setup();
    expect((await home.bulkTransactions({ ids: ['nope'], action: 'clear' })).undoStepId).toBeNull();
    const { figures } = await leafOf(home, 'groceries');
    expect((await home.setAllocation(FIXTURE_MONTH, 'groceries', figures.allocatedCents)).undoStepId).toBeNull();
    expect((await home.getBudget(FIXTURE_MONTH, 'month', 'now')).undoStepId).toBeNull();
  });

  it('undo and redo a typed allocation, Unallocated following it', async () => {
    const { home } = setup();
    const before = await leafOf(home, 'groceries');
    const m = await home.setAllocation(FIXTURE_MONTH, 'groceries', before.figures.allocatedCents - 1000);
    const r = await home.undoStep(must(m.undoStepId));
    expect(r).toMatchObject({ kind: 'allocation', isUndone: true, transactionIds: [], months: [FIXTURE_MONTH] });
    const undone = await leafOf(home, 'groceries');
    expect(undone.figures.allocatedCents).toBe(before.figures.allocatedCents);
    expect(undone.month.unallocatedCents).toBe(before.month.unallocatedCents);
    await home.redoStep(must(m.undoStepId));
    expect((await leafOf(home, 'groceries')).figures.allocatedCents).toBe(before.figures.allocatedCents - 1000);
  });

  it('undo a fund-underfunded call as one step', async () => {
    const { home } = setup();
    const before = await home.getBudget(FIXTURE_MONTH, 'month', 'now');
    const r = await home.fundUnderfunded(FIXTURE_MONTH);
    expect(r.funded.length).toBeGreaterThan(0);
    await home.undoStep(must(r.undoStepId));
    const after = await home.getBudget(FIXTURE_MONTH, 'month', 'now');
    expect(after.unallocatedCents).toBe(before.unallocatedCents);
    expect(JSON.stringify(after.groups)).toBe(JSON.stringify(before.groups));
  });

  it('can be told to answer each refusal, once each', async () => {
    const { home, undoAnswers } = setup();
    const t = await home.createTransaction({ accountId: 'everyday', date: '2026-12-10', amountCents: -100, payeeName: 'Woolworths', categoryId: 'groceries' });
    const id = must(t.undoStepId);
    undoAnswers.push('undo_step_gone', 'undo_stale', 'undo_refused', 'conflict', 'no-answer');
    await expect(home.undoStep(id)).rejects.toMatchObject({ status: 404, code: 'undo_step_gone', message: 'This can no longer be undone.' });
    await expect(home.undoStep(id)).rejects.toMatchObject({ status: 409, code: 'undo_stale', message: 'This was changed afterwards, so it cannot be undone.' });
    await expect(home.redoStep(id)).rejects.toMatchObject({ status: 409, code: 'undo_refused', message: 'This cannot be redone: something it used has since been deleted.' });
    await expect(home.undoStep(id)).rejects.toMatchObject({ status: 409, code: null });
    await expect(home.undoStep(id)).rejects.toBeInstanceOf(TypeError);
    // The queue is spent: the real answer again.
    expect((await home.undoStep(id)).isUndone).toBe(true);
  });
});
