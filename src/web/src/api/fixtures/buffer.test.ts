import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';
import { FIXTURE_BUFFER_ID, FIXTURE_MONTH } from './seed';
import type { BudgetCategory, BudgetMonth, Scale } from '../types';

function must<T>(v: T | null | undefined): T {
  if (v === null || v === undefined) throw new Error('missing');
  return v;
}
const home = () => createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);
type Home = ReturnType<typeof home>;
const find = (m: BudgetMonth, id: string): BudgetCategory =>
  must(m.groups.flatMap((g) => g.categories).flatMap((c) => [c, ...c.items]).find((c) => c.id === id));
const read = async (h: Home, id: string, scale: Scale = 'month', month = FIXTURE_MONTH) => {
  const m = await h.getBudget(month, scale, 'now');
  return { m, c: find(m, id) };
};
const JANUARY = '2027-01';

// Weeks are counted by Friday: December 2026 has four (4 to 25), January 2027 five. Today is Thursday 10 December, so
// the week runs to Sunday 13 December and the fortnight to Sunday 20 December.
describe('funding a period in the fixtures (SPEC 2.3)', () => {
  it('shows what the period button adds as the Week and Fortnight figure, and the month’s Needed at Month', async () => {
    const h = home();
    // Household: 150.00 a month in four shares of 37.50, 100.00 allocated.
    expect((await read(h, 'household', 'week')).c.figures.neededCents).toBe(0);
    const fortnight = (await read(h, 'household', 'fortnight')).c;
    expect(fortnight.figures.neededCents).toBe(1250);
    expect(fortnight.funding).toMatchObject({ periodAddCents: 1250, periodParts: [{ month: FIXTURE_MONTH, addCents: 1250 }] });
    const month = (await read(h, 'household')).c;
    expect(month.figures.neededCents).toBe(15000);
    expect(month.funding?.periodAddCents).toBe(5000);
    // Water: 103.34 in shares of 25.84, 25.84, 25.83, 25.83 with 60.00 allocated; nothing falls due in December.
    expect((await read(h, 'water', 'week')).c.funding?.periodAddCents).toBe(0);
    expect((await read(h, 'water', 'fortnight')).c.funding?.periodAddCents).toBe(1751);
  });

  it('funds to Plan with the Plan figure’s shares, not capped by Needed, and a need by a date as to Needed', async () => {
    const h = home();
    // Groceries: 400.00 a week, Plan 1,733.33, 1,600.00 allocated.
    const groceries = (await read(h, 'groceries')).c;
    expect(groceries.funding).toMatchObject({ periodAddCents: 0, planAddCents: 13333, planParts: [{ month: FIXTURE_MONTH, addCents: 13333 }] });
    expect((await read(h, 'groceries', 'week')).c.funding).toMatchObject({ planAddCents: 0, planParts: [] });
    const water = (await read(h, 'water', 'fortnight')).c;
    expect(water.funding?.planAddCents).toBe(water.funding?.periodAddCents);
  });

  it('adds what the button shows as one undo step, after which the figure reads zero; undo puts it back', async () => {
    const h = home();
    const before = await read(h, 'household', 'fortnight');
    const r = await h.fundPeriod(FIXTURE_MONTH, { categoryId: 'household', scale: 'fortnight', to: 'needed' }, 'now');
    expect(r).toMatchObject({ allocatedCents: 1250, parts: [{ month: FIXTURE_MONTH, addCents: 1250 }] });
    expect(r.undoStepId).not.toBeNull();
    expect(r.month.scale).toBe('fortnight');
    expect(find(r.month, 'household').figures.neededCents).toBe(0);
    expect(r.month.unallocatedCents).toBe(before.m.unallocatedCents - 1250);
    await h.undoStep(must(r.undoStepId));
    expect((await read(h, 'household', 'fortnight')).c.figures).toMatchObject({ neededCents: 1250, allocatedCents: 10000 });
  });

  it('funds to Plan with to: plan', async () => {
    const h = home();
    const r = await h.fundPeriod(FIXTURE_MONTH, { categoryId: 'groceries', scale: 'month', to: 'plan' });
    expect(r.allocatedCents).toBe(13333);
    expect(find(r.month, 'groceries').figures.allocatedCents).toBe(173333);
  });

  it('answers nothing to add with no parts and no step', async () => {
    const r = await home().fundPeriod(FIXTURE_MONTH, { categoryId: 'groceries', scale: 'week', to: 'needed' });
    expect(r).toMatchObject({ allocatedCents: 0, parts: [], undoStepId: null });
  });

  it('refuses in the server’s words', async () => {
    const h = home();
    await expect(h.fundPeriod(FIXTURE_MONTH, { categoryId: '', scale: 'week', to: 'needed' })).rejects.toMatchObject({ status: 400, message: 'categoryId is required.' });
    await expect(h.fundPeriod(FIXTURE_MONTH, { categoryId: 'fuel', scale: '' as Scale, to: 'needed' }))
      .rejects.toMatchObject({ status: 400, message: 'scale is required: week, fortnight, month or year.' });
    await expect(h.fundPeriod(FIXTURE_MONTH, { categoryId: 'fuel', scale: 'day' as Scale, to: 'needed' }))
      .rejects.toMatchObject({ status: 400, message: 'scale must be week, fortnight, month or year.' });
    await expect(h.fundPeriod(FIXTURE_MONTH, { categoryId: 'nope', scale: 'week', to: 'needed' })).rejects.toMatchObject({ status: 404, message: 'There is no category with id nope.' });
    await expect(h.fundPeriod(FIXTURE_MONTH, { categoryId: 'utilities', scale: 'week', to: 'needed' }))
      .rejects.toMatchObject({ status: 409, message: 'Utilities holds line items. Allocate to its line items instead.' });
  });
});

// The household's buffer holds 1,700.00. Its weekly and fortnightly needs: Groceries 400.00, Fuel 70.00 and Eating out
// 80.00 a week, Cleaner 120.00 a fortnight. December (4 Fridays) puts in 133.33 + 23.33 + 26.67 + 20.00 = 203.33; January
// (5 Fridays) draws 266.67 + 46.67 + 53.33 + 40.00 = 406.67.
describe('the monthly buffer in the fixtures (SPEC 2.2, 4.9)', () => {
  it('reads a short month: Needed, Underfunded and Fund buffer’s figure, the parts in budget order, and no release', async () => {
    const { m, c } = await read(home(), FIXTURE_BUFFER_ID);
    expect(m.buffer).toMatchObject({ categoryId: FIXTURE_BUFFER_ID, inEffect: true, notInEffect: null, monthCents: 20333, releaseCents: 0, releaseSetToCents: 0, holdsCents: 170000 });
    expect(m.buffer?.parts).toEqual([
      { categoryId: 'groceries', planCents: 173333, baseCents: 160000, differenceCents: 13333 },
      { categoryId: 'fuel', planCents: 30333, baseCents: 28000, differenceCents: 2333 },
      { categoryId: 'eating', planCents: 34667, baseCents: 32000, differenceCents: 2667 },
      { categoryId: 'cleaner', planCents: 26000, baseCents: 24000, differenceCents: 2000 },
    ]);
    expect(c.need).toEqual({ kind: 'buffer', amountCents: 20333, mode: null, scheduledItemId: null });
    expect(c.figures).toMatchObject({ monthNeededCents: 20333, underfundedCents: 20333, planCents: 0, status: 'short', fundedWeeks: null });
    expect(c.funding).toMatchObject({ toNeededCents: 20333, planAddCents: 0 });
  });

  it('reads the months ahead from what it holds, the lowest first on a tie', async () => {
    const b = must((await read(home(), FIXTURE_BUFFER_ID)).m.buffer);
    expect(b.outlook).toHaveLength(12);
    expect(b.outlook.slice(0, 5)).toEqual([
      { month: '2026-12', changeCents: 20333, holdsAfterCents: 190333, isLong: false },
      { month: '2027-01', changeCents: -40667, holdsAfterCents: 149666, isLong: true },
      { month: '2027-02', changeCents: 20333, holdsAfterCents: 169999, isLong: false },
      { month: '2027-03', changeCents: 20333, holdsAfterCents: 190332, isLong: false },
      { month: '2027-04', changeCents: -40667, holdsAfterCents: 149665, isLong: true },
    ]);
    expect(b).toMatchObject({ lowestCents: 149663, lowestMonth: '2027-10' });
  });

  it('reads a long month: nothing Needed, the release and the allocation to send; the PUT releases it and undo puts it back', async () => {
    const h = home();
    const { m, c } = await read(h, FIXTURE_BUFFER_ID, 'month', JANUARY);
    expect(m.weeksInMonth).toBe(5);
    expect(m.buffer).toMatchObject({ monthCents: -40667, releaseCents: 40667, releaseSetToCents: -40667, holdsCents: 170000 });
    expect(c.figures).toMatchObject({ monthNeededCents: 0, underfundedCents: 0 });
    const after = await h.setAllocation(JANUARY, FIXTURE_BUFFER_ID, -40667, 'month', 'now');
    expect(after.buffer).toMatchObject({ releaseCents: 0, releaseSetToCents: -40667, holdsCents: 129333 });
    expect(after.unallocatedCents).toBe(m.unallocatedCents + 40667);
    await h.undoStep(must(after.undoStepId));
    expect((await read(h, FIXTURE_BUFFER_ID, 'month', JANUARY)).m.buffer?.releaseCents).toBe(40667);
  });

  it('releases no more than the buffer holds', async () => {
    const h = home();
    await h.moveMoney(FIXTURE_MONTH, { fromCategoryId: FIXTURE_BUFFER_ID, toCategoryId: null, amountCents: 150000 });
    expect((await read(h, FIXTURE_BUFFER_ID, 'month', JANUARY)).m.buffer).toMatchObject({ releaseCents: 20000, releaseSetToCents: -20000, holdsCents: 20000 });
  });

  it('caps the release at the lowest Available from the viewed month through the later months it keeps, as the server does', async () => {
    const h = home();
    // April takes 1,500.00 out: January holds 1,700.00, but from January to April the lowest is 200.00.
    await h.setAllocation('2027-04', FIXTURE_BUFFER_ID, -150000);
    expect((await read(h, FIXTURE_BUFFER_ID, 'month', JANUARY)).m.buffer).toMatchObject({ releaseCents: 20000, releaseSetToCents: -20000, holdsCents: 170000 });
  });

  it('is nominated and cleared with the category PATCH; nominating one clears the other', async () => {
    const h = home();
    const made = await h.createCategory({ groupId: 'later', name: 'Spare money' });
    expect(made.isMonthlyBuffer).toBe(false);
    expect((await h.updateCategory(made.id, { isMonthlyBuffer: true })).isMonthlyBuffer).toBe(true);
    const tree = (await h.listCategories()).flatMap((g) => g.categories);
    expect(tree.filter((c) => c.isMonthlyBuffer).map((c) => c.id)).toEqual([made.id]);
    expect((await read(h, made.id)).m.buffer?.categoryId).toBe(made.id);
    await h.updateCategory(made.id, { isMonthlyBuffer: false });
    expect((await read(h, made.id)).m.buffer).toBeNull();
  });

  it('refuses a nomination the rule refuses, with the server’s code and words', async () => {
    const h = home();
    const refused = (id: string) => h.updateCategory(id, { isMonthlyBuffer: true });
    await expect(refused('buffer')).rejects.toMatchObject({ status: 409, code: 'buffer_not_allowed', message: 'Rainy day has a Needed amount. Remove it before making it the monthly buffer: the buffer works out its own.' });
    await expect(refused('rates')).rejects.toMatchObject({ status: 409, code: 'buffer_not_allowed', message: 'Council rates has a need by a date. Move it to another category before making it the monthly buffer.' });
    await expect(refused('utilities')).rejects.toMatchObject({ status: 409, code: 'buffer_not_allowed', message: 'Utilities holds line items, so it cannot be the monthly buffer.' });
    await expect(refused('cardpay')).rejects.toMatchObject({ status: 409, code: 'buffer_not_allowed', message: 'Credit card payment is a payment category, so it cannot be the monthly buffer.' });
    const spare = await h.createCategory({ groupId: 'later', name: 'Spare money' });
    await h.updateCategory(spare.id, { isHidden: true });
    await expect(refused(spare.id)).rejects.toMatchObject({ status: 409, code: 'buffer_not_allowed', message: 'Spare money is hidden. Show it before making it the monthly buffer.' });
  });

  it('keeps the buffer shown, needless and without line items while it is nominated', async () => {
    const h = home();
    await expect(h.updateCategory(FIXTURE_BUFFER_ID, { isHidden: true })).rejects.toMatchObject({
      status: 409, code: 'buffer_stays_shown', message: 'Monthly buffer is nominated as the monthly buffer. Choose another category as the buffer, or none, before hiding it.',
    });
    await expect(h.setNeed(FIXTURE_BUFFER_ID, { kind: 'weekly', amountCents: 100, mode: 'topUp' })).rejects.toMatchObject({
      status: 409, code: 'buffer_takes_no_need', message: 'Monthly buffer is nominated as the monthly buffer, so it takes no Needed amount.',
    });
    await expect(h.createCategory({ groupId: 'later', parentId: FIXTURE_BUFFER_ID, name: 'Part of it' })).rejects.toMatchObject({
      status: 409, code: 'buffer_takes_no_items', message: 'Monthly buffer is nominated as the monthly buffer, so it cannot hold line items.',
    });
  });

  it('says why a nominated category is not in effect, with no figures', async () => {
    const h = home();
    // A line item nominated, then the category holding it hidden.
    const parent = await h.createCategory({ groupId: 'later', name: 'Savings pots' });
    const line = await h.createCategory({ groupId: 'later', parentId: parent.id, name: 'Rounding' });
    await h.updateCategory(line.id, { isMonthlyBuffer: true });
    await h.updateCategory(parent.id, { isHidden: true });
    const b = must((await read(h, FIXTURE_BUFFER_ID)).m.buffer);
    expect(b).toEqual({
      categoryId: line.id, inEffect: false, notInEffect: 'hidden', monthCents: null, parts: [], releaseCents: null, releaseSetToCents: null,
      holdsCents: null, outlook: [], lowestCents: null, lowestMonth: null,
    });
  });
});
