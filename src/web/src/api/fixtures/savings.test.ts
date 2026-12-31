import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID } from './index';
import { SAVINGS_NEED } from './needs';
import { splitDollars } from './wholeBudget';

// Savings and the whole budget's figures as the invented server answers them (SPEC 4.46): the server's statuses, codes and words.
const home = () => createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);
const BY_DATE = 'Savings takes an amount each week, fortnight or month, not an amount by a date.';
const TOP_UP = 'Savings is always set aside, never topped up.';
const NO_AMOUNT = 'Critical savings needs an amount each week, fortnight or month.';
const ORDINARY = 'Only an ordinary category can be savings.';

describe('a savings category in the fixtures', () => {
  it('takes an amount set aside each period, or none, and a mode left out is set aside', async () => {
    const h = home();
    expect(await h.setNeed('groceries', { kind: 'monthly', amountCents: 5000, priority: 'savings' })).toMatchObject({ kind: 'monthly', mode: 'setAside', priority: 'savings' });
    // The stored priority judges a write that sends none.
    expect(await h.setNeed('groceries', { kind: 'weekly', amountCents: 5000 })).toMatchObject({ kind: 'weekly', mode: 'setAside', priority: 'savings' });
    expect(await h.setNeed('groceries', { kind: 'none' })).toMatchObject({ kind: 'none', priority: 'savings' });
  });

  it('refuses top up, a need by a date and any category that is not ordinary, on the write and its preview, saving nothing', async () => {
    const h = home();
    const byDate = { kind: 'byDate' as const, amountCents: 5000, byDate: { repeat: 'months' as const, nextDue: '2027-01-15', everyMonths: 1 }, priority: 'savings' as const };
    const topUp = { kind: 'weekly' as const, amountCents: 5000, mode: 'topUp' as const, priority: 'savings' as const };
    const before = await h.getNeed('groceries');
    for (const write of [h.setNeed.bind(h), h.previewNeed.bind(h)]) {
      await expect(write('groceries', byDate)).rejects.toMatchObject({ status: 400, code: 'need_invalid', message: BY_DATE });
      await expect(write('groceries', topUp)).rejects.toMatchObject({ status: 400, code: 'need_invalid', message: TOP_UP });
      await expect(write('homeloan', { ...topUp, mode: 'setAside' })).rejects.toMatchObject({ status: 400, code: 'need_invalid', message: ORDINARY });
      await expect(write('homeloan', { kind: 'none', priority: 'savings' })).rejects.toMatchObject({ status: 400, code: 'need_invalid', message: ORDINARY });
    }
    expect(await h.getNeed('groceries')).toEqual(before);
  });

  it('is refused by a priority change whose stored need it does not take, and by a need by a date from the scheduled items', async () => {
    const h = home();
    await expect(h.updateCategory('groceries', { priority: 'savings' })).rejects.toMatchObject({ status: 409, code: SAVINGS_NEED, message: TOP_UP });
    await expect(h.updateCategory('insurance', { priority: 'savings' })).rejects.toMatchObject({ status: 409, code: SAVINGS_NEED, message: BY_DATE });
    await expect(h.updateCategory('cardpay', { priority: 'savings' })).rejects.toMatchObject({ status: 409, code: SAVINGS_NEED, message: ORDINARY });
    const item = (await h.listScheduledItems()).find((s) => s.categoryId === 'insurance');
    if (!item) throw new Error('no insurance');
    await expect(h.updateScheduledItem(item.id, { categoryId: 'buffer' })).rejects.toMatchObject({ status: 409, code: SAVINGS_NEED, message: BY_DATE });
  });

  it('a change of several things is refused in the server’s order: the name, then the priority; an empty priority is no change', async () => {
    const h = home();
    await expect(h.updateCategory('insurance', { name: 'Groceries', priority: 'savings' })).rejects.not.toMatchObject({ code: SAVINGS_NEED });
    await expect(h.updateCategory('insurance', { name: 'Cover', priority: 'savings' })).rejects.toMatchObject({ code: SAVINGS_NEED });
    expect((await h.getNeed('insurance')).priority).toBe('critical');
    await expect(h.updateCategory('insurance', { priority: null as never })).rejects.toMatchObject({ status: 400, message: 'priority cannot be empty: critical, important, flexible, savings or criticalSavings.' });
  });

  it('a line item added to savings is savings too, and one added to spending is Important', async () => {
    const h = home();
    const groups = await h.listCategories();
    const groupOf = (id: string) => groups.find((g) => g.categories.some((c) => c.id === id))?.id ?? '';
    const saved = await h.createCategory({ groupId: groupOf('buffer'), parentId: 'buffer', name: 'Car fund', holdExistingAs: 'General' });
    expect(saved.priority).toBe('savings');
    const spent = await h.createCategory({ groupId: groupOf('groceries'), parentId: 'groceries', name: 'Markets', holdExistingAs: 'Supermarket' });
    expect(spent.priority).toBe('important');
  });

  it('critical savings needs an amount; a line item beside the one that keeps it, and the category over them, are flexible', async () => {
    const h = home();
    expect(await h.setNeed('buffer', { kind: 'monthly', amountCents: 5000, priority: 'criticalSavings' })).toMatchObject({ mode: 'setAside', priority: 'criticalSavings' });
    await expect(h.setNeed('buffer', { kind: 'none' })).rejects.toMatchObject({ status: 400, code: 'need_invalid', message: NO_AMOUNT });
    await expect(h.setNeed('buffer', { kind: 'monthly', amountCents: 5000, mode: 'topUp' })).rejects.toMatchObject({ status: 400, message: TOP_UP });
    const group = (await h.listCategories()).find((g) => g.categories.some((c) => c.id === 'buffer'));
    const added = await h.createCategory({ groupId: group?.id ?? '', parentId: 'buffer', name: 'Car fund', holdExistingAs: 'General' });
    expect(added.priority).toBe('savings');
    const parent = (await h.listCategories()).flatMap((g) => g.categories).find((c) => c.items.some((i) => i.id === 'buffer'));
    expect([parent?.priority, parent?.items.find((i) => i.id === 'buffer')?.priority]).toEqual(['savings', 'criticalSavings']);
    await h.setNeed(added.id, { kind: 'none' });
    await expect(h.updateCategory(added.id, { priority: 'criticalSavings' })).rejects.toMatchObject({ status: 409, code: SAVINGS_NEED, message: NO_AMOUNT });
  });

  it('flexible savings asks for nothing anywhere; critical savings is funded right after critical spending', async () => {
    const h = home();
    const read = async () => {
      const m = await h.getBudget('2026-12', 'month', 'now');
      const c = m.groups.flatMap((g) => g.categories).find((x) => x.id === 'buffer');
      if (!c?.funding) throw new Error('no buffer');
      return { m, c, f: c.funding };
    };
    await h.setAllocation('2026-12', 'buffer', 5000, 'month', 'now');
    await h.setNeed('buffer', { kind: 'monthly', amountCents: 20000, priority: 'savings' });
    let { m, c, f } = await read();
    expect(c.figures).toMatchObject({ neededCents: 20000, underfundedCents: 0, status: 'covered', fundedWeeks: null });
    // What it offers is all of Unallocated; its own goal is still there to fund.
    expect(m.unallocatedCents).toBeGreaterThan(0);
    expect(f).toMatchObject({ periodAddCents: 15000, restCents: m.unallocatedCents, restToCents: 5000 + m.unallocatedCents });
    const owed = m.fund.underfundedCents;
    expect((await h.getRunway('2026-12', 'week')).rows.map((r) => r.categoryId)).not.toContain('buffer');
    expect(m.wholeBudget.save?.items.map((i) => i.categoryId)).toEqual(['buffer']);

    await h.setNeed('buffer', { kind: 'monthly', amountCents: 20000, priority: 'criticalSavings' });
    ({ m, c, f } = await read());
    expect(c.figures).toMatchObject({ underfundedCents: 15000, status: 'short' });
    expect(f).toMatchObject({ restCents: null, restToCents: null });
    expect(m.fund.underfundedCents).toBe(owed + 15000);
    expect((await h.getRunway('2026-12', 'week')).rows.map((r) => r.categoryId)).toContain('buffer');
    expect(m.wholeBudget.save?.items.map((i) => i.categoryId)).toEqual(['buffer']);
    const order = (await h.fundUnderfunded('2026-12', undefined, 'month', 'now', true)).funded.map((x) => x.categoryId);
    const rank = new Map((await h.listCategories()).flatMap((g) => g.categories).flatMap((x) => [x, ...x.items]).map((x) => [x.id, x.priority]));
    const ORDER = ['critical', 'criticalSavings', 'important', 'flexible'];
    const ranks = order.map((id) => ORDER.indexOf(rank.get(id) ?? ''));
    expect(ranks).toEqual([...ranks].sort((a, b) => a - b));
    expect(order).toContain('buffer');
  });

  it('critical savings takes no amount of nothing, and the monthly buffer on flexible savings still asks for its money', async () => {
    const h = home();
    const NO_AMOUNT = 'Critical savings needs an amount each week, fortnight or month.';
    await expect(h.setNeed('buffer', { kind: 'monthly', amountCents: 0, priority: 'criticalSavings' })).rejects.toThrow(NO_AMOUNT);
    await h.setNeed('buffer', { kind: 'monthly', amountCents: 0, priority: 'savings' });
    await expect(h.updateCategory('buffer', { priority: 'criticalSavings' })).rejects.toThrow(NO_AMOUNT);

    // Any month where the buffer asks for something.
    const read = async (month: string) => (await h.getBudget(month, 'month', 'now')).groups.flatMap((g) => g.categories).find((c) => c.id === 'monthly-buffer');
    const month = '2026-12';
    await h.setAllocation(month, 'monthly-buffer', 0, 'month', 'now');
    const before = await read(month);
    expect(before?.figures).toMatchObject({ status: 'short' });
    await h.updateCategory('monthly-buffer', { priority: 'savings' });
    const after = await read(month);
    expect(after?.figures).toEqual(before?.figures);
    expect(after?.funding).toMatchObject({ restCents: null, restToCents: null });
    expect((await h.fundUnderfunded(month, ['monthly-buffer'], 'month', 'now', true)).funded.map((f) => f.categoryId)).toEqual(['monthly-buffer']);
  });

  it('a merge into savings with no need takes only a need set aside', async () => {
    const h = home();
    await h.setNeed('buffer', { kind: 'none' });
    expect((await h.previewMergeCategory('groceries', 'buffer')).need).toBe('targetIsSavings');
    expect((await h.previewMergeCategory('insurance', 'buffer')).need).toBe('targetIsSavings');
    await h.setNeed('groceries', { kind: 'monthly', amountCents: 5000, mode: 'setAside', priority: 'important' });
    expect((await h.previewMergeCategory('groceries', 'buffer')).need).toBe('moves');
  });
});

describe('the fixtures’ whole budget', () => {
  it('adds up at every level in whole dollars, spend and save together the plan’s costs', async () => {
    const m = await home().getBudget('2026-12', 'month', 'now');
    const w = m.wholeBudget;
    for (const k of ['monthCents', 'planCents', 'averageCents'] as const) {
      const sum = (rows: { monthCents: number | null; planCents: number | null; averageCents: number | null }[]) => rows.reduce((t, r) => t + (r[k] ?? 0), 0);
      expect(sum(w.levels)).toBe(w.spend[k]);
      for (const level of [...w.levels, ...(w.save ? [w.save] : [])]) {
        expect(sum(level.items)).toBe(level[k]);
        for (const i of level.items) expect(Math.abs((i[k] ?? 0) % 100)).toBe(0);
      }
      if (k !== 'monthCents') expect((w.make[k] ?? 0) - (w.spend[k] ?? 0) - (w.save?.[k] ?? 0)).toBe(w.leftOver[k]);
    }
    expect(w.save?.items.map((i) => i.categoryId)).toEqual(['buffer']);
    expect(Math.abs((w.spend.planCents ?? 0) + (w.save?.planCents ?? 0) - m.planCostsCents)).toBeLessThan(100);
    // Today's month has no figure for what is left.
    expect(w.leftOver.monthCents).toBeNull();
  });

  it('shares dollars as the server does: down, then the largest remainders, ties in order, negatives included', () => {
    expect(splitDollars(200, [50, 50, 99])).toEqual([100, 0, 100]);
    expect(splitDollars(0, [-50, 50])).toEqual([0, 0]);
    expect(splitDollars(300, [100, 200])).toEqual([100, 200]);
  });
});
