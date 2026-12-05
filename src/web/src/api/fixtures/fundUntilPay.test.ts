import { describe, expect, it } from 'vitest';
import { ApiError } from '../api';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';
import { findCategory } from '../../budget/logic';
import { FIXTURE_MONTH } from './seed';
import type { Schedule } from '../types';

// Fund until next pay in the invented server (owner, 6 December 2026; SPEC 2.3, 4.6): the same period, plan, refusals and
// moves-list rows as the real one. Today is Thursday 10 December; Jordan's fortnightly pay on Thursday 17 December is the
// soonest pay after today (Alex's larger pay is on the 30th).
const home = () => createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);

async function refusal(p: Promise<unknown>) {
  try {
    await p;
  } catch (e) {
    if (e instanceof ApiError) return { status: e.status, code: e.code, message: e.message };
  }
  throw new Error('not refused');
}

describe('fund until next pay in the fixtures', () => {
  it('reads the soonest pay after today, the day before it, and the plan’s totals; another month reads null', async () => {
    const h = home();
    const until = (await h.getBudget(FIXTURE_MONTH, 'month', 'now')).fund.untilPay;
    expect(until).toMatchObject({ payName: 'Jordan', payDate: '2026-12-17', throughDate: '2026-12-16' });
    expect(until?.totalCents).toBeGreaterThan(0);
    expect(until?.fromUnallocatedCents).toBeLessThanOrEqual(until?.totalCents ?? 0);
    expect((await h.getBudget('2027-01', 'month', 'now')).fund.untilPay).toBeNull();
    expect((await h.getBudget('2026-11', 'month', 'now')).fund.untilPay).toBeNull();
  });

  it('passes over a pay dated today, the pay being shared out, and names pays on one day by name', async () => {
    const h = home();
    // Weekly from today, Thursday 10 December: its next date after today is the 17th, beside Jordan's, and Jordan sorts first.
    await h.createScheduledItem({
      kind: 'pay', name: 'Sam', amountCents: 50_000, categoryId: null, startDate: '2026-12-10',
      schedule: { pattern: 'everyNWeeks', anchor: '2026-12-10', everyN: 1, dayOfMonth: null, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' }, isActive: true, mode: null,
    });
    expect((await h.getBudget(FIXTURE_MONTH, 'month', 'now')).fund.untilPay).toMatchObject({ payName: 'Jordan', payDate: '2026-12-17' });
  });

  it('adds what the read said, records one step and the moves list rows, and a second press adds nothing', async () => {
    const h = home();
    const until = (await h.getBudget(FIXTURE_MONTH, 'month', 'now')).fund.untilPay;
    const r = await h.fundUntilPay(FIXTURE_MONTH, 'now', true);
    expect(r.allocatedCents).toBe(until?.totalCents);
    expect(r.through).toBe('2026-12-16');
    expect(r.leftShort).toEqual([]);
    expect(r.parts.map((p) => [p.categoryId, p.addCents])).toEqual(r.funded.map((f) => [f.categoryId, f.amountCents]));
    expect(r.undoStepId).not.toBeNull();
    const first = r.funded[0]?.categoryId ?? '';
    const lines = (await h.categoryMoves(FIXTURE_MONTH, first)).lines;
    expect([lines[0]?.kind, lines[0]?.otherCategoryId]).toEqual(['fundedUntilPay', null]);
    expect(r.month.fund.untilPay?.totalCents).toBe(0);
    const again = await h.fundUntilPay(FIXTURE_MONTH, 'now', true);
    expect([again.allocatedCents, again.undoStepId]).toEqual([0, null]);
  });

  it('from a category takes its spare, names it on each row and lowers it, and Unallocated does not move', async () => {
    const h = home();
    const before = await h.getBudget(FIXTURE_MONTH, 'month', 'now');
    const r = await h.fundUntilPay(FIXTURE_MONTH, 'now', false, 'holiday');
    expect(r.allocatedCents).toBeGreaterThan(0);
    expect(r.month.unallocatedCents).toBe(before.unallocatedCents);
    expect(findCategory(r.month.groups, 'holiday')?.figures.allocatedCents)
      .toBe((findCategory(before.groups, 'holiday')?.figures.allocatedCents ?? 0) - r.allocatedCents);
    const target = (await h.categoryMoves(FIXTURE_MONTH, r.funded[0]?.categoryId ?? '')).lines[0];
    expect([target?.kind, target?.otherCategoryId]).toEqual(['fundedUntilPay', 'holiday']);
    expect((await h.categoryMoves(FIXTURE_MONTH, 'holiday')).lines[0]?.kind).toBe('fundedOthers');
  });

  /** Only the pays the test sets up: the seeded ones switched off. */
  async function onlyPay(h: ReturnType<typeof home>, startDate: string, schedule: Partial<Schedule>) {
    for (const s of await h.listScheduledItems()) if (s.kind === 'pay') await h.updateScheduledItem(s.id, { isActive: false });
    await h.createScheduledItem({
      kind: 'pay', name: 'Sam', amountCents: 50_000, categoryId: null, startDate, isActive: true, mode: null,
      schedule: { pattern: 'monthlyOnDay', anchor: null, everyN: 1, dayOfMonth: null, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none', ...schedule },
    });
  }

  it('funds every month the period reaches: a pay early next month writes January’s part, kept beside what January held, and undo puts both months back', async () => {
    const h = createFixtureApi({ signedIn: true, laterAllocations: [{ budgetId: FIXTURE_BUDGET_ID, categoryId: 'fuel', month: '2027-01', cents: 1_000 }] })
      .forBudget(FIXTURE_BUDGET_ID);
    // Paid on the 5th: through Monday 4 January, which holds January's first Friday.
    await onlyPay(h, '2026-11-05', { dayOfMonth: 5 });
    const janBefore = await h.getBudget('2027-01', 'month', 'now');
    const until = (await h.getBudget(FIXTURE_MONTH, 'month', 'now')).fund.untilPay;
    expect(until).toMatchObject({ payName: 'Sam', payDate: '2027-01-05', throughDate: '2027-01-04' });

    const r = await h.fundUntilPay(FIXTURE_MONTH, 'now', true);
    expect(r.allocatedCents).toBe(until?.totalCents);
    const january = r.parts.filter((p) => p.month === '2027-01');
    expect(january.length).toBeGreaterThan(0);
    expect(r.parts.reduce((t, p) => t + p.addCents, 0)).toBe(r.allocatedCents);
    const janAfter = await h.getBudget('2027-01', 'month', 'now');
    for (const p of january) {
      expect(findCategory(janAfter.groups, p.categoryId)?.figures.allocatedCents)
        .toBe((findCategory(janBefore.groups, p.categoryId)?.figures.allocatedCents ?? 0) + p.addCents);
    }
    expect(january.some((p) => p.categoryId === 'fuel')).toBe(true);
    expect((await h.getBudget(FIXTURE_MONTH, 'month', 'now')).fund.untilPay?.totalCents).toBe(0);

    const undone = await h.undoStep(r.undoStepId ?? '');
    expect(undone.months).toEqual(['2026-12', '2027-01']);
    expect(findCategory((await h.getBudget('2027-01', 'month', 'now')).groups, 'fuel')?.figures.allocatedCents).toBe(1_000);
  });

  it('takes its default purse as the lowest Unallocated from this month through the month the period ends in', async () => {
    // 300.00 already allocated to Holiday in January leaves January's Unallocated 300.00 below December's.
    const h = createFixtureApi({ signedIn: true, laterAllocations: [{ budgetId: FIXTURE_BUDGET_ID, categoryId: 'holiday', month: '2027-01', cents: 30_000 }] })
      .forBudget(FIXTURE_BUDGET_ID);
    await onlyPay(h, '2026-11-05', { dayOfMonth: 5 });
    const read = await h.getBudget(FIXTURE_MONTH, 'month', 'now');
    const until = read.fund.untilPay;
    const january = read.unallocatedCents - 30_000;
    expect(until?.totalCents).toBeGreaterThan(january);
    expect(until?.fromUnallocatedCents).toBe(Math.max(0, january));
    // Paid in December instead (Thursday 17th): the period stays in December, so December's Unallocated is the purse.
    await h.createScheduledItem({
      kind: 'pay', name: 'Alex', amountCents: 50_000, categoryId: null, startDate: '2026-12-17', isActive: true, mode: null,
      schedule: { pattern: 'monthlyOnDay', anchor: null, everyN: 1, dayOfMonth: 17, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' },
    });
    const december = (await h.getBudget(FIXTURE_MONTH, 'month', 'now')).fund.untilPay;
    expect(december?.fromUnallocatedCents).toBe(Math.min(december?.totalCents ?? 0, read.unallocatedCents));
  });

  it('offers a period ending 12 months out, and treats one ending 13 months out as no next pay, refused with its code', async () => {
    const h = home();
    await onlyPay(h, '2028-01-10', { dayOfMonth: 10 });
    expect((await h.getBudget(FIXTURE_MONTH, 'month', 'now')).fund.untilPay).toBeNull();
    expect(await refusal(h.fundUntilPay(FIXTURE_MONTH)))
      .toEqual({ status: 409, code: 'fund_until_pay_no_pay', message: 'There is no pay in the next 12 months to fund until. Set one up in Income first.' });
    await h.createScheduledItem({
      kind: 'pay', name: 'Alex', amountCents: 50_000, categoryId: null, startDate: '2027-12-10', isActive: true, mode: null,
      schedule: { pattern: 'monthlyOnDay', anchor: null, everyN: 1, dayOfMonth: 10, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' },
    });
    expect((await h.getBudget(FIXTURE_MONTH, 'month', 'now')).fund.untilPay).toMatchObject({ payName: 'Alex', throughDate: '2027-12-09' });
  });

  it('refuses in the server’s order, status, code and words', async () => {
    const h = home();
    expect(await refusal(h.fundUntilPay(FIXTURE_MONTH, 'now', true, 'holiday')))
      .toEqual({ status: 400, code: null, message: 'Choose a category to fund from or below zero, not both.' });
    expect(await refusal(h.fundUntilPay('2027-01', 'now', false, 'nope')))
      .toEqual({ status: 404, code: null, message: 'There is no category with id nope.' });
    expect(await refusal(h.fundUntilPay('2027-01')))
      .toEqual({ status: 409, code: 'fund_until_pay_not_this_month', message: 'Fund until next pay works only in this month. Go to this month to use it.' });
  });
});
