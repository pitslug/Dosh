import { describe, expect, it } from 'vitest';
import { ApiError } from '../api';
import type { MoveLine } from '../types';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';
import { FIXTURE_MONTH } from './seed';

const home = () => createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);
type Home = ReturnType<typeof home>;
const text = (l: MoveLine) => `${l.line} ${l.kind ?? '-'} ${l.beforeCents}>${l.afterCents} ${l.deltaCents}`;
const lines = async (h: Home, id: string) => (await h.categoryMoves(FIXTURE_MONTH, id)).lines;
const allocated = async (h: Home, id: string) => (await h.categoryMoves(FIXTURE_MONTH, id)).allocatedCents;

// The invented server keeps the moves list as the real one does (owner, 3 December 2026; SPEC 4.6, "Changes this month").
describe('the moves list in the fixtures', () => {
  it('opens on what the seed holds, then records a set allocation, and a repeat of the same figure records nothing', async () => {
    const h = home();
    const held = await allocated(h, 'groceries');
    expect((await lines(h, 'groceries')).map(text)).toEqual(held ? [`opening - 0>${held} ${held}`] : []);
    await h.setAllocation(FIXTURE_MONTH, 'groceries', held + 5000);
    await h.setAllocation(FIXTURE_MONTH, 'groceries', held + 5000);
    expect((await lines(h, 'groceries')).map(text)[0]).toBe(`change set ${held}>${held + 5000} 5000`);
    expect((await lines(h, 'groceries')).filter((l) => l.line === 'change')).toHaveLength(1);
  });

  it('records a move on both sides, each naming the other, and Unallocated as no category', async () => {
    const h = home();
    await h.moveMoney(FIXTURE_MONTH, { fromCategoryId: 'groceries', toCategoryId: 'fuel', amountCents: 2000 });
    await h.moveMoney(FIXTURE_MONTH, { fromCategoryId: null, toCategoryId: 'fuel', amountCents: 1000 });
    const [out] = await lines(h, 'groceries');
    expect([out?.kind, out?.otherCategoryId, out?.otherCategoryName, out?.deltaCents]).toEqual(['movedOut', 'fuel', 'Fuel', -2000]);
    const [fromNothing, fromGroceries] = await lines(h, 'fuel');
    expect([fromNothing?.kind, fromNothing?.otherCategoryId, fromNothing?.otherCategoryName]).toEqual(['movedIn', null, null]);
    expect([fromGroceries?.kind, fromGroceries?.otherCategoryName]).toEqual(['movedIn', 'Groceries']);
  });

  it('records undo and redo from the step, and a repeated undo records nothing', async () => {
    const h = home();
    const held = await allocated(h, 'groceries');
    const step = (await h.setAllocation(FIXTURE_MONTH, 'groceries', held + 5000)).undoStepId ?? '';
    await h.undoStep(step);
    await h.undoStep(step);
    await h.redoStep(step);
    const changes = (await lines(h, 'groceries')).filter((l) => l.line === 'change').map(text);
    expect(changes).toEqual([`change redone ${held}>${held + 5000} 5000`, `change undone ${held + 5000}>${held} -5000`, `change set ${held}>${held + 5000} 5000`]);
  });

  it('records fund underfunded and fund a period as funded', async () => {
    const h = home();
    const r = await h.fundUnderfunded(FIXTURE_MONTH);
    const funded = r.funded[0];
    expect(funded).toBeDefined();
    if (funded) expect((await lines(h, funded.categoryId))[0]?.kind).toBe('fundedUnderfunded');
    const p = await h.fundPeriod(FIXTURE_MONTH, { categoryId: 'groceries', scale: 'month', to: 'plan' });
    expect(p.allocatedCents).toBeGreaterThan(0);
    expect((await lines(h, 'groceries'))[0]?.kind).toBe('fundedPeriod');
  });

  it('with more than 200 changes shows the newest 200 and an older line instead of an opening line, as the server does', async () => {
    // The 201 rows are seeded (FixtureOptions.seededMoves), ending at what the seed holds, with one write on top.
    const held = await allocated(home(), 'groceries');
    const from = held - 20100;
    const seededMoves = Array.from({ length: 201 }, (_, i) =>
      ({ budgetId: FIXTURE_BUDGET_ID, month: FIXTURE_MONTH, categoryId: 'groceries', before: from + i * 100, after: from + (i + 1) * 100 }));
    const h = createFixtureApi({ signedIn: true, seededMoves }).forBudget(FIXTURE_BUDGET_ID);
    await h.setAllocation(FIXTURE_MONTH, 'groceries', held + 100);
    const shown = await lines(h, 'groceries');
    expect(shown).toHaveLength(201);
    expect(shown.filter((l) => l.line === 'change')).toHaveLength(200);
    expect(shown[0] && text(shown[0])).toBe(`change set ${held}>${held + 100} 100`);
    expect(shown.slice(199).map(text)).toEqual([`change set ${from + 200}>${from + 300} 100`, `older - 0>${from + 200} ${from + 200}`]);
  });

  it('answers an unknown category with the server’s 404 words', async () => {
    await expect(home().categoryMoves(FIXTURE_MONTH, 'no-such')).rejects.toEqual(new ApiError(404, 'There is no category with id no-such.'));
  });
});
