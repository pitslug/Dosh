import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';
import type { NeedWrite } from '../types';

// A need by a date that does not repeat in the invented server (SPEC 4.9): the server's shapes, rules and words.
const fresh = () => createFixtureApi({ signedIn: true });
const oneOff = (byDate: Partial<NonNullable<NeedWrite['byDate']>> = {}): NeedWrite =>
  ({ kind: 'byDate', amountCents: 120000, mode: 'topUp', byDate: { repeat: 'once', nextDue: '2027-06-15', saveFrom: '2027-01', ...byDate } });

describe('the fixture one-off need', () => {
  it('stores a one-off on its date, saving from its month, and reads it back as once; an unedited keep changes nothing', async () => {
    const api = fresh(), h = api.forBudget(FIXTURE_BUDGET_ID);
    const read = await h.setNeed('rego', oneOff());
    expect(read.byDate).toMatchObject({ repeat: 'once', nextDue: '2027-06-15', baseDue: '2027-06-15', saveFrom: '2027-01', everyMonths: null, dayOfMonth: null, ended: false });
    const stored = (await h.listScheduledItems()).find((s) => s.categoryId === 'rego');
    expect(stored).toMatchObject({ startDate: '2027-06-15', schedule: { pattern: 'once', anchor: '2027-06-15', offsetDays: 0, weekendRule: 'none' } });
    const kept = await h.setNeed('rego', { kind: 'byDate', amountCents: 120000, byDate: { scheduledItemId: read.byDate?.scheduledItemId, repeat: 'keep' }, revision: read.revision });
    expect(kept).toEqual(read);
  });

  it('says a one-off back in the preview: its one date and its save-from month', async () => {
    const h = fresh().forBudget(FIXTURE_BUDGET_ID);
    expect(await h.previewNeed('rego', oneOff())).toMatchObject({
      nextDates: ['2027-06-15'], schedule: null, rebuilds: true, amountCents: 120000,
      repeats: { everyMonths: null, dayOfMonth: null, words: null, weekendRule: null, daysAfter: 0, saveFrom: '2027-01' },
    });
  });

  it('echoes the same date with a new save-from month, changing the stamp and nothing else of the schedule', async () => {
    const api = fresh(), h = api.forBudget(FIXTURE_BUDGET_ID);
    const read = await h.setNeed('rego', oneOff());
    const moved = await h.setNeed('rego', oneOff({ scheduledItemId: read.byDate?.scheduledItemId, saveFrom: '2027-03' }));
    expect(moved.byDate).toMatchObject({ nextDue: '2027-06-15', saveFrom: '2027-03' });
    expect(moved.revision).not.toBe(read.revision);
    await expect(h.setNeed('rego', { ...oneOff({ scheduledItemId: read.byDate?.scheduledItemId }), revision: read.revision }))
      .rejects.toMatchObject({ status: 409, code: 'need_changed' });
  });

  it('refuses what the server refuses, in its words', async () => {
    const h = fresh().forBudget(FIXTURE_BUDGET_ID);
    const refusal = (message: string) => ({ status: 400, code: 'need_invalid', message });
    await expect(h.setNeed('rego', oneOff({ saveFrom: '2027-07' }))).rejects.toMatchObject(refusal('The month to save from must be no later than the month of the date.'));
    await expect(h.setNeed('rego', oneOff({ saveFrom: null }))).rejects.toMatchObject(refusal('Choose the month to save from.'));
    await expect(h.setNeed('rego', oneOff({ saveFrom: 'June 2027' }))).rejects.toMatchObject(refusal('Choose the month to save from.'));
    await expect(h.setNeed('rego', oneOff({ nextDue: '2026-12-09', saveFrom: '2026-11' })))
      .rejects.toMatchObject(refusal('The date must be today or later: a need that does not repeat cannot be set up for a day that has passed.'));
    await expect(h.previewNeed('homeloan', oneOff()))
      .rejects.toMatchObject(refusal("A loan's repayment repeats, so it cannot be set up as a need that does not repeat."));
  });

  it('clears the save-from month when the need repeats again', async () => {
    const api = fresh(), h = api.forBudget(FIXTURE_BUDGET_ID);
    const read = await h.setNeed('rego', oneOff());
    const months = await h.setNeed('rego', { kind: 'byDate', amountCents: 120000, byDate: { scheduledItemId: read.byDate?.scheduledItemId, repeat: 'months', nextDue: '2027-06-15', everyMonths: 12 } });
    expect(months.byDate).toMatchObject({ repeat: 'months', everyMonths: 12, saveFrom: null });
  });

  it('refuses a one-off at the scheduled-items door, and lets a stored one change its amount there', async () => {
    const h = fresh().forBudget(FIXTURE_BUDGET_ID);
    const words = "A need by a date that does not repeat is set up in its category's need window.";
    const schedule = { pattern: 'once' as const, anchor: '2027-06-15', everyN: null, dayOfMonth: null, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' as const };
    await expect(h.createScheduledItem({ kind: 'bill', name: 'Holiday', amountCents: 100, categoryId: 'holiday', startDate: '2027-06-15', schedule, isActive: true, mode: 'topUp' }))
      .rejects.toMatchObject({ status: 400, message: words });
    const read = await h.setNeed('rego', oneOff());
    const id = read.byDate?.scheduledItemId ?? '';
    await expect(h.updateScheduledItem(id, { schedule })).rejects.toMatchObject({ status: 400, message: words });
    await h.updateScheduledItem(id, { amountCents: 90000 });
    expect((await h.getNeed('rego')).byDate).toMatchObject({ repeat: 'once', saveFrom: '2027-01' });
    await expect(h.updateScheduledItem(id, { startDate: '2027-06-01' }))
      .rejects.toMatchObject({ status: 400, message: 'A need by a date that does not repeat counts from its date: its start date is the date.' });
  });

  it('never moves a one-off onto a loan repayment in a merge', async () => {
    const h = fresh().forBudget(FIXTURE_BUDGET_ID);
    await h.setNeed('homeloan', { kind: 'none' });
    await h.setNeed('streaming', { ...oneOff(), amountCents: 2299 });
    expect((await h.previewMergeCategory('streaming', 'homeloan')).need).toBe('targetTakesNoOneOff');
  });

  it('plans ceiling(amount / cycle months) a month inside the cycle and nothing outside it, as the server', async () => {
    const h = fresh().forBudget(FIXTURE_BUDGET_ID);
    await h.setNeed('rego', oneOff({ saveFrom: '2026-12' }));
    const leaf = async (month: string) => (await h.getBudget(month, 'month', 'now')).groups.flatMap((g) => g.categories.flatMap((c) => [c, ...c.items])).find((c) => c.id === 'rego');
    // 1,200.00 over December to June, seven months: 171.43 a month.
    const december = await leaf('2026-12');
    expect(december?.figures.planCents).toBe(17143);
    expect(december?.funding?.planFundCents).toBe(17143);
    await h.setNeed('rego', oneOff({ nextDue: '2027-06-15', saveFrom: '2027-03' }));
    expect((await leaf('2026-12'))?.figures.planCents).toBe(0);
  });

  it('refuses a new or changed save-from month before this month, and the read gives this month as the default', async () => {
    const h = fresh().forBudget(FIXTURE_BUDGET_ID);
    expect((await h.getNeed('rego')).saveFromDefault).toBe('2026-12');
    await expect(h.setNeed('rego', oneOff({ saveFrom: '2026-11' })))
      .rejects.toMatchObject({ status: 400, code: 'need_invalid', message: 'The month to save from must be this month or later.' });
    const read = await h.setNeed('rego', oneOff({ saveFrom: '2026-12' }));
    expect(read.byDate?.saveFrom).toBe('2026-12');
    // The same date with an earlier month is a changed save-from month, and meets the rule too.
    await expect(h.setNeed('rego', oneOff({ scheduledItemId: read.byDate?.scheduledItemId, saveFrom: '2026-10' })))
      .rejects.toMatchObject({ status: 400, code: 'need_invalid', message: 'The month to save from must be this month or later.' });
  });

  it('refuses moving a one-off onto a loan repayment through the scheduled-items door', async () => {
    const h = fresh().forBudget(FIXTURE_BUDGET_ID);
    const read = await h.setNeed('rego', oneOff());
    await expect(h.updateScheduledItem(read.byDate?.scheduledItemId ?? '', { categoryId: 'homeloan' }))
      .rejects.toMatchObject({ status: 400, message: "A loan's repayment repeats, so it cannot be set up as a need that does not repeat." });
  });
});
