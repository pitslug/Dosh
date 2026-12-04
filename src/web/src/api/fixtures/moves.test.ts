import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';
import { FIXTURE_MONTH } from './seed';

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
const returnableOf = (m: Awaited<ReturnType<Home['getBudget']>>, id: string): number => {
  for (const g of m.groups) for (const c of g.categories) for (const x of [c, ...c.items]) if (x.id === id) return must(x.funding).returnableCents;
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

  it('answer Return and hide as the server does: the move to Unallocated is one undo step, the hide is none, and the hidden category keeps its figures', async () => {
    const h = home();
    const before = await figuresOf(h, 'fuel');
    // No later month the invented server keeps needs Fuel's money, so all of it can be returned.
    const returnable = returnableOf(before.month, 'fuel');
    expect(returnable).toBe(before.f.availableCents);
    const m = await h.moveMoney(FIXTURE_MONTH, { fromCategoryId: 'fuel', toCategoryId: null, amountCents: returnable, expectReturnableCents: returnable });
    expect(m.unallocatedCents).toBe(before.month.unallocatedCents + before.f.availableCents);
    await h.updateCategory('fuel', { isHidden: true });
    const after = await figuresOf(h, 'fuel');
    expect(after.f.availableCents).toBe(0);
    // Not zero, so the budget page's safety net still shows it (Activity from its spending, Allocated what is left).
    expect(after.f.activityCents).toBe(before.f.activityCents);
    expect(after.f.allocatedCents).toBe(before.f.allocatedCents - before.f.availableCents);
    expect(after.month.groups.flatMap((g) => g.categories).find((c) => c.id === 'fuel')?.isHidden).toBe(true);
    // Undoing the move gives the money back and leaves the hide as it is.
    await h.undoStep(must(m.undoStepId));
    const undone = await figuresOf(h, 'fuel');
    expect(undone.f.availableCents).toBe(before.f.availableCents);
    expect(undone.month.groups.flatMap((g) => g.categories).find((c) => c.id === 'fuel')?.isHidden).toBe(true);
  });

  it('refuse a return whose returnable figure changed since it was read, as the server does, moving nothing', async () => {
    const h = home();
    const before = await figuresOf(h, 'fuel');
    const read = returnableOf(before.month, 'fuel');
    await expect(h.moveMoney(FIXTURE_MONTH, { fromCategoryId: 'fuel', toCategoryId: null, amountCents: read + 1, expectReturnableCents: read + 1 }))
      .rejects.toMatchObject({ status: 409, code: 'return_changed', message: 'The money in Fuel has changed. Look again before returning it.' });
    expect((await figuresOf(h, 'fuel')).f.allocatedCents).toBe(before.f.allocatedCents);
    await expect(h.moveMoney(FIXTURE_MONTH, { fromCategoryId: null, toCategoryId: 'fuel', amountCents: 100, expectReturnableCents: 100 }))
      .rejects.toMatchObject({ status: 400, message: 'expectReturnableCents needs a category to return money from.' });
    await expect(h.moveMoney(FIXTURE_MONTH, { fromCategoryId: 'fuel', toCategoryId: null, amountCents: read - 1, expectReturnableCents: read }))
      .rejects.toMatchObject({ status: 400, message: 'The amount to return must be the amount that can be returned.' });
    // An overspent category has nothing to return.
    expect(returnableOf(before.month, 'eating')).toBe(0);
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
    await h.updateCategory('gifts', { isHidden: true });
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
