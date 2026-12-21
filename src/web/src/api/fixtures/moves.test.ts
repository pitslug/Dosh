import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';
import { FIXTURE_MONTH } from './seed';
import { findCategory } from '../../budget/logic';

function must<T>(v: T | null | undefined): T {
  if (v === null || v === undefined) throw new Error('missing');
  return v;
}
const home = () => createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);
type Home = ReturnType<typeof home>;
const figuresOf = async (h: Home, id: string) => {
  const m = await h.getBudget(FIXTURE_MONTH, 'month', 'now');
  for (const g of m.groups) for (const c of g.categories) for (const x of [c, ...c.items]) if (x.id === id) return { month: m, f: x.figures };
  throw new Error('no such category');
};
const laterOf = (m: Awaited<ReturnType<Home['getBudget']>>, id: string): number => {
  for (const g of m.groups) for (const c of g.categories) for (const x of [c, ...c.items]) if (x.id === id) return must(x.funding).laterAllocatedCents;
  throw new Error('no such category');
};

// The invented server answers a move as the real one does (SPEC 4.6, "Move"): two allocation changes, one undo step.
describe('moves in the fixtures', () => {
  it('lower one allocation and raise the other by the amount, leaving Unallocated as it was', async () => {
    const h = home();
    const groceries = await figuresOf(h, 'groceries'), fuel = await figuresOf(h, 'fuel');
    const m = await h.moveMoney(FIXTURE_MONTH, { fromCategoryId: 'groceries', toCategoryId: 'fuel', amountCents: 2000 });
    expect((await figuresOf(h, 'groceries')).f.allocatedCents).toBe(groceries.f.allocatedCents - 2000);
    expect((await figuresOf(h, 'fuel')).f.availableCents).toBe(fuel.f.availableCents + 2000);
    expect(m.unallocatedCents).toBe(groceries.month.unallocatedCents);
    expect(m.undoStepId).not.toBeNull();
  });

  it('answer a hide as the server does: the viewed month\'s Available and every later allocation go back in one undo step, the hide is none', async () => {
    const h = createFixtureApi({ signedIn: true, laterAllocations: [{ budgetId: FIXTURE_BUDGET_ID, categoryId: 'fuel', month: '2027-01', cents: 30000 }] }).forBudget(FIXTURE_BUDGET_ID);
    const before = await figuresOf(h, 'fuel');
    expect(laterOf(before.month, 'fuel')).toBe(30000);
    const answer = await h.hideCategory(FIXTURE_MONTH, 'fuel', 'month', 'now');
    expect([answer.returnedCents, answer.laterCents]).toEqual([before.f.availableCents, 30000]);
    expect(answer.month.unallocatedCents).toBe(before.month.unallocatedCents + before.f.availableCents);
    const after = await figuresOf(h, 'fuel');
    expect(after.f.availableCents).toBe(0);
    expect(laterOf(after.month, 'fuel')).toBe(0);
    expect(after.month.groups.flatMap((g) => g.categories).find((c) => c.id === 'fuel')?.isHidden).toBe(true);
    const moves = await h.categoryMoves('2027-01', 'fuel');
    expect(moves.lines[0]).toMatchObject({ kind: 'returnedOnHide', beforeCents: 30000, afterCents: 0 });
    // Undoing gives every allocation back and leaves the hide as it is.
    await h.undoStep(must(answer.undoStepId));
    const undone = await figuresOf(h, 'fuel');
    expect(undone.f.availableCents).toBe(before.f.availableCents);
    expect(laterOf(undone.month, 'fuel')).toBe(30000);
    expect(undone.month.groups.flatMap((g) => g.categories).find((c) => c.id === 'fuel')?.isHidden).toBe(true);
  });

  it('judge a category\'s line items per row as the server does: later allocations adding up to zero still hold money', async () => {
    let hide: (categoryId: string) => void = () => undefined;
    const h = createFixtureApi({ signedIn: true, hideHoldingMoney: (b, x) => { if (b === FIXTURE_BUDGET_ID) hide = x; }, laterAllocations: [
      { budgetId: FIXTURE_BUDGET_ID, categoryId: 'power', month: '2027-01', cents: 100 },
      { budgetId: FIXTURE_BUDGET_ID, categoryId: 'power', month: '2027-02', cents: -100 },
    ] }).forBudget(FIXTURE_BUDGET_ID);
    const m = await h.getBudget(FIXTURE_MONTH, 'month', 'now');
    const utilities = must(m.groups.flatMap((g) => g.categories).find((c) => c.id === 'utilities'));
    for (const i of utilities.items) await h.setAllocation(FIXTURE_MONTH, i.id, i.figures.allocatedCents - i.figures.availableCents);
    const power = must(findCategory((await h.getBudget(FIXTURE_MONTH, 'month', 'now')).groups, 'power'));
    expect([power.figures.availableCents, must(power.funding).laterAllocatedCents, must(power.funding).hasLaterAllocations]).toEqual([0, 0, true]);
    await expect(h.hideCategory(FIXTURE_MONTH, 'utilities', 'month', 'now'))
      .rejects.toMatchObject({ status: 409, code: 'line_items_hold_money', message: 'Utilities has line items holding money. Hide each line item first.' });
    // Hidden holding its later allocations, as data hidden before Hide was the one way can be (Hide would clear them).
    hide('power');
    await expect(h.hideCategory(FIXTURE_MONTH, 'utilities', 'month', 'now')).rejects.toMatchObject({
      status: 409, code: 'line_items_hold_money', message: 'Electricity, a hidden line item of Utilities, has allocations in later months. Show it and hide it again to clear them.',
    });
  });

  it('refuse a hide as the server does, in its words and codes, hiding nothing', async () => {
    const h = home();
    await expect(h.hideCategory(FIXTURE_MONTH, 'eating', 'month', 'now'))
      .rejects.toMatchObject({ status: 409, code: 'category_overspent', message: expect.stringMatching(/^Eating out is overspent by \$[\d,.]+\. Cover it first\.$/) });
    await expect(h.hideCategory(FIXTURE_MONTH, 'nope', 'month', 'now')).rejects.toMatchObject({ status: 404, message: 'There is no category with id nope.' });
    const holding = must((await h.getBudget(FIXTURE_MONTH, 'month', 'now')).groups.flatMap((g) => g.categories).find((c) => c.items.some((i) => i.figures.availableCents !== 0)));
    await expect(h.hideCategory(FIXTURE_MONTH, holding.id, 'month', 'now'))
      .rejects.toMatchObject({ status: 409, code: 'line_items_hold_money', message: `${holding.name} has line items holding money. Hide each line item first.` });
    const m = await h.getBudget(FIXTURE_MONTH, 'month', 'now');
    expect(m.groups.flatMap((g) => g.categories).some((c) => c.isHidden)).toBe(false);
  });

  it('add up only what is shown in a group\'s heading, as the server does', async () => {
    const h = home();
    const before = await figuresOf(h, 'fuel');
    const group = must(before.month.groups.find((g) => g.categories.some((c) => c.id === 'fuel')));
    await h.hideCategory(FIXTURE_MONTH, 'fuel', 'month', 'now');
    const after = must((await h.getBudget(FIXTURE_MONTH, 'month', 'now')).groups.find((g) => g.id === group.id));
    const fuelNow = (await figuresOf(h, 'fuel')).f;
    expect(after.totals.allocatedCents).toBe(group.totals.allocatedCents - before.f.allocatedCents);
    expect(after.totals.activityCents).toBe(group.totals.activityCents - fuelNow.activityCents);
  });

  it('refuse money into a hidden payment category as the server does, and allow taking money out of it', async () => {
    const h = home();
    const card = await h.createAccount({ name: 'Old store card', group: 'credit', openingCents: 0, asAt: '2026-11-01' });
    await h.closeAccount(card.id);
    const payment = must((await h.listCategories()).flatMap((g) => g.categories).find((c) => c.name === 'Old store card'));
    expect(payment.isHidden).toBe(true);
    const words = 'Old store card is hidden. Show it before putting money into it.';
    await expect(h.setAllocation(FIXTURE_MONTH, payment.id, 500)).rejects.toMatchObject({ status: 409, message: words });
    await expect(h.moveMoney(FIXTURE_MONTH, { fromCategoryId: null, toCategoryId: payment.id, amountCents: 500 })).rejects.toMatchObject({ status: 409, message: words });
    // Out of it, and setting it to the same figure or lower, are allowed.
    await expect(h.moveMoney(FIXTURE_MONTH, { fromCategoryId: payment.id, toCategoryId: null, amountCents: 500 })).resolves.toBeTruthy();
    await expect(h.setAllocation(FIXTURE_MONTH, payment.id, -500)).resolves.toBeTruthy();
    await expect(h.setAllocation(FIXTURE_MONTH, payment.id, -1000)).resolves.toBeTruthy();
    // An ordinary hidden category is not affected.
    await h.hideCategory('2026-12', 'gifts');
    await expect(h.moveMoney(FIXTURE_MONTH, { fromCategoryId: null, toCategoryId: 'gifts', amountCents: 500 })).resolves.toBeTruthy();
  });

  it('refuse funding a period of a hidden payment category as the server does', async () => {
    const h = home();
    const loan = await h.createAccount({
      name: 'Old car loan', group: 'loan', openingCents: 0, asAt: '2026-11-01',
      loan: { rateBasisPoints: 750, repaymentCents: 45000, frequency: 'monthly', nextDue: '2026-12-20', offsetAccountId: null },
    });
    await h.closeAccount(loan.id);
    const payment = must((await h.listCategories()).flatMap((g) => g.categories).find((c) => c.name === 'Old car loan'));
    expect(payment.isHidden).toBe(true);
    // A need of its own, so funding the month would add money.
    await h.setNeed(payment.id, { kind: 'monthly', amountCents: 20000, mode: 'topUp' });
    await expect(h.fundPeriod(FIXTURE_MONTH, { categoryId: payment.id, scale: 'month', to: 'needed' }))
      .rejects.toMatchObject({ status: 409, message: 'Old car loan is hidden. Show it before putting money into it.' });
    // Shown again, the same press funds it.
    await h.updateCategory(payment.id, { isHidden: false });
    expect((await h.fundPeriod(FIXTURE_MONTH, { categoryId: payment.id, scale: 'month', to: 'needed' })).allocatedCents).toBeGreaterThan(0);
  });

  it('cover an overspend from Unallocated, and undo it as one step', async () => {
    const h = home();
    const before = await figuresOf(h, 'eating');
    const m = await h.moveMoney(FIXTURE_MONTH, { fromCategoryId: null, toCategoryId: 'eating', amountCents: 4550 });
    expect((await figuresOf(h, 'eating')).f.availableCents).toBe(0);
    expect(m.unallocatedCents).toBe(before.month.unallocatedCents - 4550);
    await h.undoStep(must(m.undoStepId));
    const undone = await figuresOf(h, 'eating');
    expect(undone.f.availableCents).toBe(before.f.availableCents);
    expect(undone.month.unallocatedCents).toBe(before.month.unallocatedCents);
  });

  it('refuse in the server\'s words: line items, unknown, both Unallocated, the same twice, nothing to move', async () => {
    const h = home();
    await expect(h.moveMoney(FIXTURE_MONTH, { fromCategoryId: 'utilities', toCategoryId: 'fuel', amountCents: 100 }))
      .rejects.toMatchObject({ status: 409, message: 'Utilities holds line items. Allocate to its line items instead.' });
    await expect(h.moveMoney(FIXTURE_MONTH, { fromCategoryId: 'fuel', toCategoryId: 'nope', amountCents: 100 }))
      .rejects.toMatchObject({ status: 404, message: 'There is no category with id nope.' });
    await expect(h.moveMoney(FIXTURE_MONTH, { fromCategoryId: null, toCategoryId: null, amountCents: 100 }))
      .rejects.toMatchObject({ status: 400, message: 'Choose a category to move money from or to.' });
    await expect(h.moveMoney(FIXTURE_MONTH, { fromCategoryId: 'fuel', toCategoryId: 'fuel', amountCents: 100 }))
      .rejects.toMatchObject({ status: 400, message: 'Money cannot be moved from a category to itself.' });
    await expect(h.moveMoney(FIXTURE_MONTH, { fromCategoryId: 'fuel', toCategoryId: null, amountCents: 0 }))
      .rejects.toMatchObject({ status: 400, message: 'amountCents must be more than zero.' });
  });

  it('bound a move and a typed allocation as the server does, the bound itself accepted', async () => {
    const h = home();
    const beyond = 'That amount is beyond the largest amount the app can hold.';
    await expect(h.moveMoney(FIXTURE_MONTH, { fromCategoryId: null, toCategoryId: 'fuel', amountCents: 1_000_000_000_001 }))
      .rejects.toMatchObject({ status: 400, message: beyond });
    await expect(h.moveMoney(FIXTURE_MONTH, { fromCategoryId: null, toCategoryId: 'fuel', amountCents: 1_000_000_000_000 })).resolves.toBeTruthy();
    await expect(h.setAllocation(FIXTURE_MONTH, 'gifts', 1_000_000_000_001)).rejects.toMatchObject({ status: 400, message: beyond });
    await expect(h.setAllocation(FIXTURE_MONTH, 'gifts', -1_000_000_000_001)).rejects.toMatchObject({ status: 400, message: beyond });
    await expect(h.setAllocation(FIXTURE_MONTH, 'gifts', -1_000_000_000_000)).resolves.toBeTruthy();
  });
});
