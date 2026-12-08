import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';

// Past months' allocations follow a category change (owner, 5 December 2026; SPEC 4.4), as the server does it: the preview runs
// the write and saves nothing; moveAllocations moves, per past month, the spending moved, in the write's one undo step.
function must<T>(v: T | null | undefined): T {
  if (v === null || v === undefined) throw new Error('missing');
  return v;
}
function setup() {
  const home = createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);
  return { home };
}
const novemberGrocer = async (home: ReturnType<typeof setup>['home']) => {
  const t = (await home.getRegister('everyday', {})).transactions.find((x) => x.date === '2026-11-27' && x.categoryId === 'groceries');
  if (!t) throw new Error('no November grocer row');
  return t;
};

describe('past months’ allocations in the fixtures', () => {
  it('previews a past row’s change as the server answers it and changes nothing', async () => {
    const { home } = setup();
    const t = await novemberGrocer(home);
    const preview = await home.previewTransactionMoves(t.id, { categoryId: 'eating' });
    expect(preview).toEqual({ months: [{ month: '2026-11', changes: [
      { categoryId: 'groceries', name: 'Groceries', changeCents: -18420 },
      { categoryId: 'eating', name: 'Eating out', changeCents: 18420 },
    ] }], leftOut: [] });
    expect((await novemberGrocer(home)).categoryId).toBe('groceries');
    expect((await home.categoryMoves('2026-11', 'groceries')).lines.filter((l) => l.kind === 'movedWithSpending')).toEqual([]);
  });

  it('previews nothing for a row in this month, and refuses what the write refuses, in its words', async () => {
    const { home } = setup();
    const december = (await home.getRegister('everyday', {})).transactions.find((x) => x.date.startsWith('2026-12') && x.categoryId === 'eating');
    expect(await home.previewTransactionMoves(must(december).id, { categoryId: 'groceries' })).toEqual({ months: [], leftOut: [] });
    const t = await novemberGrocer(home);
    // The row is reconciled: an amount change is refused by the write, so its preview refuses in the same words.
    await expect(home.previewTransactionMoves(t.id, { categoryId: 'eating', amountCents: -100 })).rejects.toMatchObject({ status: 409, code: 'reconciled_locked', message: 'Harvest Lane Grocer is reconciled. Saving changes its amount, so it will be unlocked and go back to cleared, and the account will need reconciling again.' });
    expect((await novemberGrocer(home)).amountCents).toBe(-18420);
    await expect(home.previewBulkMoves({ ids: [t.id], action: 'clear' })).rejects.toMatchObject({ status: 400, message: 'Only setCategory moves allocations with it.' });
  });

  it('moves with Yes in one undo step that restores the rows and the allocations together', async () => {
    const { home } = setup();
    const t = await novemberGrocer(home);
    const r = await home.bulkTransactions({ ids: [t.id], action: 'setCategory', categoryId: 'eating', moveAllocations: true });
    expect((await novemberGrocer(home).catch(() => null))).toBeNull();
    const moved = (await home.categoryMoves('2026-11', 'groceries')).lines.find((l) => l.kind === 'movedWithSpending');
    expect(moved).toMatchObject({ deltaCents: -18420, otherCategoryId: 'eating' });

    const undone = await home.undoStep(must(r.undoStepId));
    expect(undone.months).toEqual(['2026-11']);
    expect((await novemberGrocer(home)).categoryId).toBe('groceries');
    const lines = (await home.categoryMoves('2026-11', 'groceries')).lines;
    expect(lines[0]).toMatchObject({ kind: 'undone', deltaCents: 18420 });
  });

  it('leaves out a month where card spending moves, with the server’s words, and a Yes moves nothing for it', async () => {
    const { home } = setup();
    const swim = (await home.getRegister('card', {})).transactions.find((x) => x.date === '2026-11-14');
    const preview = await home.previewTransactionMoves(must(swim).id, { categoryId: 'eating' });
    expect(preview).toEqual({ months: [], leftOut: [{ month: '2026-11', words: 'November 2026\'s allocations were left where they were: moving them would change other figures there, such as what a card payment holds.' }] });
    const r = await home.bulkTransactions({ ids: [must(swim).id], action: 'setCategory', categoryId: 'eating', moveAllocations: true });
    expect(r.changed).toBe(1);
    expect((await home.categoryMoves('2026-11', 'eating')).lines.filter((l) => l.kind === 'movedWithSpending')).toEqual([]);
  });

  it('leaves out any past month where card spending moves, whatever the categories hold (the server proves it; the fixtures cannot)', async () => {
    const { home } = setup();
    const swim = (await home.getRegister('card', {})).transactions.find((x) => x.date === '2026-11-14');
    expect(await home.previewTransactionMoves(must(swim).id, { categoryId: 'fuel' })).toEqual({ months: [], leftOut: [
      { month: '2026-11', words: 'November 2026\'s allocations were left where they were: moving them would change other figures there, such as what a card payment holds.' },
    ] });
  });

  it('says a tick or a bulk clear that gives a past loan payment its payment category left its allocations where they were', async () => {
    const payment = { budgetId: FIXTURE_BUDGET_ID, accountId: 'everyday', transferAccountId: 'mortgage', amountCents: -50000, categoryId: 'groceries' };
    const home = createFixtureApi({ signedIn: true, importedTransfers: [
      { ...payment, date: '2026-11-12' }, { ...payment, date: '2026-11-13' },
    ] }).forBudget(FIXTURE_BUDGET_ID);
    const rows = (await home.getRegister('everyday', {})).transactions.filter((x) => x.transferAccountId === 'mortgage' && x.date.startsWith('2026-11-1'));
    const [one, two] = rows.sort((a, b) => a.date.localeCompare(b.date));
    expect((await home.updateTransaction(must(one).id, { state: 'cleared' })).allocationsStayed).toBe(true);
    expect((await home.bulkTransactions({ ids: [must(two).id], action: 'clear' })).allocationsStayed).toBe(true);
    const plain = (await home.getRegister('everyday', {})).transactions.find((x) => x.date === '2026-12-04');
    expect((await home.updateTransaction(must(plain).id, { state: 'uncleared' })).allocationsStayed).toBe(false);
  });

  it('answers what each write applied: the months moved for Yes, none for No, nothing when no choice was sent', async () => {
    const { home } = setup();
    const t = await novemberGrocer(home);
    const yes = await home.updateTransaction(t.id, { categoryId: 'eating', moveAllocations: true });
    expect(yes.allocationMoves?.months.map((m) => m.month)).toEqual(['2026-11']);
    const no = await home.updateTransaction(t.id, { categoryId: 'groceries', moveAllocations: false });
    expect(no.allocationMoves).toEqual({ months: [], leftOut: [] });
    const swim = (await home.getRegister('card', {})).transactions.find((x) => x.date === '2026-11-14');
    const card = await home.bulkTransactions({ ids: [must(swim).id], action: 'setCategory', categoryId: 'fuel', moveAllocations: true });
    expect(card.allocationMoves).toMatchObject({ months: [], leftOut: [{ month: '2026-11' }] });
    expect((await home.updateTransaction(t.id, { categoryId: 'fuel' })).allocationMoves).toBeUndefined();
  });

  it('leaves the allocations alone without moveAllocations', async () => {
    const { home } = setup();
    const t = await novemberGrocer(home);
    await home.updateTransaction(t.id, { categoryId: 'eating' });
    expect((await home.categoryMoves('2026-11', 'groceries')).lines.filter((l) => l.kind === 'movedWithSpending')).toEqual([]);
  });
});
