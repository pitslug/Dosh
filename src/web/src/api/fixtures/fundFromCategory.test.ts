import { describe, expect, it } from 'vitest';
import { ApiError } from '../api';
import type { BudgetMonth } from '../types';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';
import { findCategory } from '../../budget/logic';
import { FIXTURE_MONTH } from './seed';

// Fund underfunded from a category in the invented server (owner, 3 December 2026; SPEC 2.2 "Spare", 4.6): the same
// figures, refusals and rows as the real one.
const fixtures = () => createFixtureApi({ signedIn: true });
const home = () => fixtures().forBudget(FIXTURE_BUDGET_ID);
const spare = (m: BudgetMonth, id: string) => findCategory(m.groups, id)?.funding?.spareCents;
const allocated = (m: BudgetMonth, id: string) => findCategory(m.groups, id)?.figures.allocatedCents;

describe('fund underfunded from a category in the fixtures', () => {
  it('reads spare money only on shown leaves of an ordinary kind, from what is held above the target', async () => {
    const m = await home().getBudget(FIXTURE_MONTH, 'month', 'now');
    // Holiday holds 1,840.00 against 300.00 a month, top up: 1,540.00 is held beyond the month's need.
    expect(spare(m, 'holiday')).toBe(154_000);
    expect(spare(m, 'gifts')).toBe(38_520);
    expect(spare(m, 'groceries')).toBe(0);
    expect(spare(m, 'cardpay')).toBe(0);
    expect(spare(m, 'homeloan')).toBe(0);
  });

  it('caps spare at the lowest Available ahead, each later month read from its own figures, on a category other than the buffer', async () => {
    // Holiday holds 1,840.00 in December; February takes 1,500.00 back out, so from February on it holds 340.00.
    const h = createFixtureApi({ signedIn: true, laterAllocations: [{ budgetId: FIXTURE_BUDGET_ID, categoryId: 'holiday', month: '2027-02', cents: -150_000 }] })
      .forBudget(FIXTURE_BUDGET_ID);
    const m = await h.getBudget(FIXTURE_MONTH, 'month', 'now');
    expect(spare(m, 'holiday')).toBe(34_000);
    expect(findCategory((await h.getBudget('2027-02', 'month', 'now')).groups, 'holiday')?.figures.availableCents).toBe(34_000);
    // January reads its own figures (nothing allocated there) and is capped by February the same way.
    expect(spare(await h.getBudget('2027-01', 'month', 'now'), 'holiday')).toBe(34_000);
    // Funding from it takes no more than that, so February never goes below zero.
    const r = await h.fundUnderfunded(FIXTURE_MONTH, undefined, 'month', 'now', false, 'holiday');
    expect(r.allocatedCents).toBe(34_000);
    expect(findCategory((await h.getBudget('2027-02', 'month', 'now')).groups, 'holiday')?.figures.availableCents).toBe(0);
  });

  it('funds in order from the source, takes the total off it, and leaves Unallocated where it was', async () => {
    const h = home();
    const before = await h.getBudget(FIXTURE_MONTH, 'month', 'now');
    const r = await h.fundUnderfunded(FIXTURE_MONTH, undefined, 'month', 'now', false, 'holiday');
    expect(r.allocatedCents).toBe(before.fund.underfundedCents);
    expect(r.leftShort).toEqual([]);
    expect(r.funded.map((f) => f.categoryId)).not.toContain('holiday');
    expect(r.month.unallocatedCents).toBe(before.unallocatedCents);
    expect(allocated(r.month, 'holiday')).toBe((allocated(before, 'holiday') ?? 0) - r.allocatedCents);
    expect(r.month.fund.underfundedCents).toBe(0);
    expect(r.undoStepId).not.toBeNull();

    const [source] = (await h.categoryMoves(FIXTURE_MONTH, 'holiday')).lines;
    expect([source?.kind, source?.otherCategoryId, source?.deltaCents]).toEqual(['fundedOthers', null, -r.allocatedCents]);
    const first = r.funded[0];
    expect(first).toBeDefined();
    if (first) {
      const [target] = (await h.categoryMoves(FIXTURE_MONTH, first.categoryId)).lines;
      expect([target?.kind, target?.otherCategoryId, target?.otherCategoryName]).toEqual(['fundedUnderfunded', 'holiday', 'Holiday']);
    }
  });

  it('funds only up to the spare, the last one partly', async () => {
    const h = home();
    // 300.00 moved out of Christmas and gifts first, so it holds 85.20, less than the 361.67 underfunded.
    const before = await h.moveMoney(FIXTURE_MONTH, { fromCategoryId: 'gifts', toCategoryId: null, amountCents: 30_000 });
    expect(spare(before, 'gifts')).toBe(8_520);
    const r = await h.fundUnderfunded(FIXTURE_MONTH, undefined, 'month', 'now', false, 'gifts');
    expect(r.allocatedCents).toBe(8_520);
    expect(r.leftShort.reduce((t, s) => t + s.amountCents, 0)).toBe(before.fund.underfundedCents - 8_520);
    expect(spare(r.month, 'gifts')).toBe(0);
  });

  it('nothing spare funds nothing and records no step', async () => {
    const r = await home().fundUnderfunded(FIXTURE_MONTH, undefined, 'month', 'now', false, 'cardpay');
    expect([r.allocatedCents, r.funded, r.undoStepId]).toEqual([0, [], null]);
  });

  it('answers with the server’s refusals', async () => {
    const h = home();
    await expect(h.fundUnderfunded(FIXTURE_MONTH, undefined, 'month', 'now', true, 'holiday'))
      .rejects.toEqual(new ApiError(400, 'Choose a category to fund from or below zero, not both.'));
    await expect(h.fundUnderfunded(FIXTURE_MONTH, undefined, 'month', 'now', false, 'no-such'))
      .rejects.toEqual(new ApiError(404, 'There is no category with id no-such.'));
    await expect(h.fundUnderfunded(FIXTURE_MONTH, undefined, 'month', 'now', false, 'utilities'))
      .rejects.toEqual(new ApiError(409, 'Utilities holds line items. Allocate to its line items instead.'));
  });

  it('in the second budget, a need by a date holding more than its date asks offers the surplus', async () => {
    const api = fixtures();
    const trial = (await api.listBudgets()).find((b) => b.id !== FIXTURE_BUDGET_ID);
    expect(trial).toBeDefined();
    if (!trial) return;
    const m = await api.forBudget(trial.id).getBudget(FIXTURE_MONTH, 'month', 'now');
    // 300.00 carried into December against 50.00 by the 18th.
    expect(spare(m, 'tr-locker')).toBe(25_000);
  });
});
