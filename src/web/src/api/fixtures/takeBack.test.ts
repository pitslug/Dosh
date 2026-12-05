import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';
import { FIXTURE_BUFFER_ID, FIXTURE_MONTH } from './seed';
import type { BudgetCategory } from '../types';

type Funded = BudgetCategory & { funding: NonNullable<BudgetCategory['funding']> };
const funded = (c: BudgetCategory): c is Funded => c.funding !== null;
const leaves = async (): Promise<Funded[]> => {
  const m = await createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID).getBudget(FIXTURE_MONTH, 'month', 'now');
  return m.groups.flatMap((g) => g.categories).flatMap((c) => [c, ...c.items]).filter(funded);
};

// As BudgetMonthShaper.Funding (SPEC 4.6, "Funding options"): the take-back options come with the allocation each sets, so
// the client works nothing out. Trim has a target only with a need; Take back takes the smaller of Available and the
// allocation, never below zero.
describe('the fixtures send the take-back targets as the server does', () => {
  it('sends Trim back to this month’s Needed only for a category with a need, as allocated less the part over Needed', async () => {
    const all = await leaves();
    expect(all.some((c) => c.need === null)).toBe(true);
    for (const c of all) {
      const f = c.funding;
      if (c.need === null) expect([c.id, f.trimToCents, f.overfundedCents]).toEqual([c.id, null, 0]);
      else expect([c.id, f.trimToCents]).toEqual([c.id, c.figures.allocatedCents - f.overfundedCents]);
    }
  });

  it('sends overfundedCents as allocated less Needed for every category with a need, even where Needed is zero', async () => {
    // As BudgetMonthShaper.Funding: whether a category has a need decides, never whether its Needed is above zero. The buffer
    // in January (a long month) has a need, a Needed of 0.00 and, once 50.00 is allocated, a positive allocation.
    const h = createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);
    await h.setAllocation('2027-01', FIXTURE_BUFFER_ID, 5000, 'month', 'now');
    const m = await h.getBudget('2027-01', 'month', 'now');
    const all = m.groups.flatMap((g) => g.categories).flatMap((c) => [c, ...c.items]).filter(funded);
    expect(all.some((c) => c.need !== null && c.figures.monthNeededCents === 0 && c.figures.allocatedCents > 0)).toBe(true);
    for (const c of all.filter((x) => x.need !== null))
      expect([c.id, c.funding.overfundedCents]).toEqual([c.id, Math.max(0, c.figures.allocatedCents - c.figures.monthNeededCents)]);
  });

  it('sends Take back what is left as the smaller of Available and the allocation, never below zero, and the allocation it sets', async () => {
    for (const c of await leaves()) {
      const { allocatedCents, availableCents } = c.figures;
      const f = c.funding;
      expect([c.id, f.takeBackCents, f.takeBackToCents])
        .toEqual([c.id, Math.min(Math.max(0, availableCents), Math.max(0, allocatedCents)), allocatedCents - f.takeBackCents]);
    }
  });
});
