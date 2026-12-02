import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } from '.';
import { FIXTURE_MONTH } from './seed';
import type { BudgetCategory, BudgetMonth } from '../types';

const home = () => createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);
const find = (m: BudgetMonth, id: string): BudgetCategory => {
  const c = m.groups.flatMap((g) => g.categories).flatMap((x) => [x, ...x.items]).find((x) => x.id === id);
  if (!c) throw new Error('missing');
  return c;
};

// Like the server (SPEC 2.2, "Underfunded"): funding is judged on what a category holds for the month, carried in plus
// allocated. Holiday: 300.00 a month, top up, 300.00 allocated in December and 1,840.00 available, so 1,540.00 was
// carried in, 1,240.00 more than the month asks.
describe('a surplus carried in, in the fixtures', () => {
  it('reads covered with nothing to fund while the month figure is still held after money is moved out', async () => {
    const h = home();
    // 1,200.00 moved out: allocated -1,200.00, holding 340.00.
    const c = find(await h.setAllocation(FIXTURE_MONTH, 'holiday', -120000), 'holiday');
    expect(c.figures).toMatchObject({ availableCents: 34000, underfundedCents: 0, status: 'covered' });
    expect(c.funding).toMatchObject({ toNeededCents: -120000, periodAddCents: 0, periodParts: [] });
    const r = await h.fundUnderfunded(FIXTURE_MONTH, ['holiday']);
    expect(r.allocatedCents).toBe(0);
  });

  it('is short by exactly what is missing when more is moved out than the surplus, and funding adds only that', async () => {
    const h = home();
    // 1,300.00 moved out: holding 240.00, 60.00 short of 300.00.
    const c = find(await h.setAllocation(FIXTURE_MONTH, 'holiday', -130000), 'holiday');
    expect(c.figures).toMatchObject({ availableCents: 24000, underfundedCents: 6000, status: 'short' });
    expect(c.funding).toMatchObject({ toNeededCents: -124000, periodAddCents: 6000 });
    const r = await h.fundUnderfunded(FIXTURE_MONTH, ['holiday']);
    expect(r.allocatedCents).toBe(6000);
    expect(find(r.month, 'holiday').figures).toMatchObject({ underfundedCents: 0, status: 'covered' });

    const h2 = home();
    await h2.setAllocation(FIXTURE_MONTH, 'holiday', -130000);
    const p = await h2.fundPeriod(FIXTURE_MONTH, { categoryId: 'holiday', scale: 'week', to: 'needed' });
    expect(p.allocatedCents).toBe(6000);
  });

  // The rule's second clause alone: funded to Plan (not to Needed), a need by a date with a surplus is funded to its target
  // as a whole, because its Plan is its Needed. Gym locker, in the second budget: 50.00 by the 18th, 300.00 carried in.
  it('funds a need by a date to Plan only by what was moved out beyond its surplus', async () => {
    const t = createFixtureApi({ signedIn: true }).forBudget(FIXTURE_SECOND_BUDGET_ID);
    const held = find(await t.setAllocation(FIXTURE_MONTH, 'tr-locker', -20000), 'tr-locker');
    expect(held.funding).toMatchObject({ planAddCents: 0, planParts: [] });
    // 280.00 moved out: holding 20.00 against 50.00, so 30.00 short.
    const c = find(await t.setAllocation(FIXTURE_MONTH, 'tr-locker', -28000), 'tr-locker');
    expect(c.funding).toMatchObject({ planAddCents: 3000 });
    const p = await t.fundPeriod(FIXTURE_MONTH, { categoryId: 'tr-locker', scale: 'month', to: 'plan' });
    expect(p.allocatedCents).toBe(3000);
  });
});
