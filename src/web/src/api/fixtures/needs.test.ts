import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } from '.';
import type { CategoryNeed, NeedWrite } from '../types';

// A category's need in the invented server (SPEC 4.9, "A category's need"): the server's shapes, statuses, codes and words.
const fresh = () => createFixtureApi({ signedIn: true });
const echoOf = (n: CategoryNeed): NeedWrite => {
  const b = n.byDate;
  return { kind: n.kind, amountCents: n.amountCents, mode: n.mode, priority: n.priority,
    byDate: b && { scheduledItemId: b.scheduledItemId, nextDue: b.nextDue, repeat: b.repeat, everyMonths: b.everyMonths, dayOfMonth: b.dayOfMonth, isActive: b.isActive } };
};
const storedOf = async (api: ReturnType<typeof fresh>, budgetId: string, categoryId: string) =>
  (await api.forBudget(budgetId).listScheduledItems()).find((s) => s.kind === 'bill' && s.categoryId === categoryId);

describe('the fixture need read and write', () => {
  it('reads a monthly need by a date as months, and an unedited PUT changes nothing stored', async () => {
    const api = fresh(), h = api.forBudget(FIXTURE_BUDGET_ID);
    const read = await h.getNeed('rego');
    expect(read).toMatchObject({ kind: 'byDate', amountCents: 78000, byDate: { nextDue: '2027-05-03', repeat: 'months', everyMonths: 12, dayOfMonth: 3 }, mayHold: true });
    const before = await storedOf(api, FIXTURE_BUDGET_ID, 'rego');
    expect(await h.setNeed('rego', echoOf(read))).toEqual(read);
    expect(await storedOf(api, FIXTURE_BUDGET_ID, 'rego')).toEqual(before);
  });

  it('rebuilds from a later date on the same day, and a preview says what the PUT then stores', async () => {
    const api = fresh(), h = api.forBudget(FIXTURE_BUDGET_ID);
    const read = await h.getNeed('phones');
    const body = { ...echoOf(read), byDate: { ...echoOf(read).byDate, repeat: 'months' as const, nextDue: '2027-02-09' } };
    const preview = await h.previewNeed('phones', body);
    expect(preview).toEqual({
      nextDates: ['2027-02-09', '2027-03-09', '2027-04-09', '2027-05-09'], schedule: { everyMonths: 1, dayOfMonth: 9 }, rebuilds: true, dropsWeekendRule: false, dropsDaysAfter: false, coversLoan: null,
      amountCents: read.amountCents, repeats: { everyMonths: 1, dayOfMonth: 9, words: null, weekendRule: null, daysAfter: 0, saveFrom: null },
    });
    const stored = await h.setNeed('phones', body);
    expect(stored.byDate?.nextDue).toBe(preview.nextDates[0]);
    expect((await storedOf(api, FIXTURE_BUDGET_ID, 'phones'))?.startDate).toBe('2027-02-09');
  });

  it('keeps a stored weekend rule on keep, and says a rebuild drops it', async () => {
    const api = fresh(), h = api.forBudget(FIXTURE_BUDGET_ID);
    const read = await h.getNeed('internet');
    expect(read.byDate).toMatchObject({ repeat: 'keep', everyMonths: 1, dayOfMonth: 18, stored: { offered: true, weekendRule: 'nextWeekday', daysAfter: 0 } });
    const before = await storedOf(api, FIXTURE_BUDGET_ID, 'internet');
    await h.setNeed('internet', { ...echoOf(read), amountCents: 9900 });
    expect((await storedOf(api, FIXTURE_BUDGET_ID, 'internet'))?.schedule).toEqual(before?.schedule);
    const moved = { ...echoOf(read), byDate: { ...echoOf(read).byDate, repeat: 'months' as const, nextDue: '2026-12-19', dayOfMonth: null } };
    expect(await h.previewNeed('internet', moved)).toMatchObject({
      rebuilds: true, dropsWeekendRule: true, repeats: { everyMonths: 1, dayOfMonth: 19, words: null, weekendRule: null, daysAfter: 0 },
    });
  });

  it('says back, as the server does, the amount sent and the repeat an unedited read shows', async () => {
    const api = fresh();
    const cases: [string, string][] = [[FIXTURE_BUDGET_ID, 'phones'], [FIXTURE_BUDGET_ID, 'internet'], [FIXTURE_SECOND_BUDGET_ID, 'tr-storage']];
    for (const [budgetId, id] of cases) {
      const h = api.forBudget(budgetId);
      const read = await h.getNeed(id);
      const b = read.byDate;
      if (!b) throw new Error(`no need by a date on ${id}`);
      const preview = await h.previewNeed(id, { ...echoOf(read), amountCents: 4321 });
      expect(preview.amountCents).toBe(4321);
      expect(preview.repeats).toEqual({ everyMonths: b.everyMonths, dayOfMonth: b.dayOfMonth, words: b.stored.words, weekendRule: b.stored.weekendRule, daysAfter: b.stored.daysAfter, saveFrom: b.saveFrom });
    }
    expect(await api.forBudget(FIXTURE_BUDGET_ID).previewNeed('phones', { kind: 'weekly', amountCents: 2500 })).toMatchObject({ amountCents: 2500, repeats: null });
  });

  it('says back a stored offset as days after, and a rebuild drops it', async () => {
    const api = fresh(), h = api.forBudget(FIXTURE_BUDGET_ID);
    await h.setNeed('insurance', { kind: 'byDate', amountCents: 18600, mode: 'topUp', byDate: { repeat: 'months', nextDue: '2026-12-15', everyMonths: 1 } });
    const stored = (await h.listScheduledItems()).find((s) => s.categoryId === 'insurance');
    if (!stored) throw new Error('no need by a date on insurance');
    await h.updateScheduledItem(stored.id, { schedule: { ...stored.schedule, offsetDays: 3 } });
    const read = await h.getNeed('insurance');
    expect((await h.previewNeed('insurance', echoOf(read))).repeats).toEqual({ everyMonths: 1, dayOfMonth: 15, words: null, weekendRule: null, daysAfter: 3, saveFrom: null });
    const moved = { ...echoOf(read), byDate: { ...echoOf(read).byDate, repeat: 'months' as const, nextDue: '2027-01-15', dayOfMonth: null } };
    expect(await h.previewNeed('insurance', moved)).toMatchObject({ dropsDaysAfter: true, repeats: { everyMonths: 1, dayOfMonth: 15, words: null, weekendRule: null, daysAfter: 0 } });
  });

  it('reads a stored every-2-weeks need as keep with its words, and refuses a stale id with the server’s code', async () => {
    const api = fresh(), h = api.forBudget(FIXTURE_SECOND_BUDGET_ID);
    const read = await h.getNeed('tr-storage');
    expect(read.byDate).toMatchObject({ repeat: 'keep', everyMonths: null, dayOfMonth: null, stored: { offered: false, words: 'Every 2 weeks' } });
    await h.setNeed('tr-storage', { kind: 'monthly', amountCents: 100, mode: 'topUp' });
    await expect(h.setNeed('tr-storage', echoOf(read))).rejects.toMatchObject({
      status: 409, code: 'need_by_date_stale', message: `There is no need by a date with id ${read.byDate?.scheduledItemId} on Storage unit. Read the need again before saving.`,
    });
  });

  it('says a category may hold no need on the read, and refuses one with the server’s code', async () => {
    const h = fresh().forBudget(FIXTURE_BUDGET_ID);
    expect(await h.getNeed('cardpay')).toMatchObject({
      kind: 'none', mayHold: false, mayHoldCode: 'need_on_card_payment',
      mayHoldDetail: "Credit card payment is a card's payment category; it fills itself as you spend on the card, so it takes no Needed amount.",
    });
    expect(await h.getNeed('rego')).toMatchObject({ mayHold: true, mayHoldCode: null, mayHoldDetail: null });
    expect(await h.getNeed('utilities')).toMatchObject({ mayHold: false, mayHoldCode: 'need_on_parent' });
    await expect(h.setNeed('monthly-buffer', { kind: 'weekly', amountCents: 100, mode: 'topUp' })).rejects.toMatchObject({ status: 409, code: 'buffer_takes_no_need' });
    await expect(h.setNeed('utilities', { kind: 'none', priority: 'critical' })).resolves.toMatchObject({ kind: 'none', priority: 'critical' });
  });

  it('refuses a faulty body with need_invalid and the server’s words', async () => {
    const h = fresh().forBudget(FIXTURE_BUDGET_ID);
    await expect(h.previewNeed('rego', { kind: 'byDate', amountCents: 100, byDate: { repeat: 'months', nextDue: '2027-01-15', everyMonths: 0 } }))
      .rejects.toMatchObject({ status: 400, code: 'need_invalid', message: 'Every how many months must be from 1 to 120.' });
    await expect(h.setNeed('rego', { kind: 'byDate', amountCents: 100, byDate: { repeat: 'months', nextDue: '2027-01-15', everyMonths: 1, dayOfMonth: 14 } }))
      .rejects.toMatchObject({ status: 400, code: 'need_invalid', message: 'The day must be the day of the date chosen (15), or leave it out.' });
    await expect(h.setNeed('rego', { kind: 'byDate', mode: 'topUp', byDate: { repeat: 'months', nextDue: '2027-01-15', everyMonths: 1 } }))
      .rejects.toMatchObject({ status: 400, code: 'need_invalid', message: 'Enter an amount.' });
  });

  // As the server: a body that will not bind (a word the write does not take, a date that is not a date, a number that is
  // not a whole number) is the general refusal (RequestLog.UnreadableDetail), with no code, before any rule of the need.
  it.each([
    ['a kind the write does not take', { kind: 'bill', amountCents: 100 }],
    ['a repeat the write does not take', { kind: 'byDate', amountCents: 100, byDate: { repeat: 'weeks', nextDue: '2027-01-07' } }],
    ['a date that is not a date', { kind: 'byDate', amountCents: 100, byDate: { repeat: 'months', nextDue: '2027-02-30', everyMonths: 1 } }],
    ['a date in another shape', { kind: 'byDate', amountCents: 100, byDate: { repeat: 'months', nextDue: '7 January 2027', everyMonths: 1 } }],
    ['months that are not a whole number', { kind: 'byDate', amountCents: 100, byDate: { repeat: 'months', nextDue: '2027-01-07', everyMonths: 1.5 } }],
    ['a day that is not a whole number', { kind: 'byDate', amountCents: 100, byDate: { repeat: 'months', nextDue: '2027-01-07', everyMonths: 1, dayOfMonth: 7.5 } }],
    ['an amount that is not a whole number', { kind: 'monthly', amountCents: 100.5 }],
    ['a mode the write does not take', { kind: 'monthly', amountCents: 100, mode: 'often' }],
  ])('refuses %s with the general bind refusal, not need_invalid', async (_, body) => {
    const h = fresh().forBudget(FIXTURE_BUDGET_ID);
    const unreadable = 'The request could not be read: something is missing, has the wrong type, or is not one of the choices its field takes.';
    for (const send of [() => h.setNeed('rego', body as unknown as NeedWrite), () => h.previewNeed('rego', body as unknown as NeedWrite)]) {
      const refusal = await send().then(() => null, (e: unknown) => e);
      expect(refusal).toMatchObject({ status: 400, message: unreadable });
      expect((refusal as { code?: unknown }).code ?? null).toBeNull();
    }
    expect((await h.getNeed('rego')).kind).toBe('byDate');
  });

  it('takes a choice word in any letter case, as the server binds it (EnumWordsConverter ignores case)', async () => {
    const h = fresh().forBudget(FIXTURE_BUDGET_ID);
    await h.setNeed('rego', { kind: 'Monthly', amountCents: 100, mode: 'TOPUP' } as unknown as NeedWrite);
    expect((await h.getNeed('rego')).kind).toBe('monthly');
  });

  it('reads a moved date with its base date, and the loan’s terms and which of them still hold', async () => {
    const api = fresh(), h = api.forBudget(FIXTURE_BUDGET_ID);
    const internet = await h.getNeed('internet');
    expect(internet.byDate).toMatchObject({ nextDue: '2026-12-18', baseDue: '2026-12-18', ended: false });
    await h.setNeed('homeloan', { kind: 'byDate', amountCents: 300000, mode: 'topUp', byDate: { repeat: 'months', nextDue: '2026-12-21', everyMonths: 1 } });
    expect((await h.getNeed('homeloan')).loan).toEqual({
      isRepayment: true, followsLoan: false, repaymentCents: 320000, frequency: 'monthly', amountFollows: false, scheduleFollows: true,
    });
  });

  it('takes a left-out day as stored for an echo and from the date for a rebuild, and keeps a plain monthly need on keep', async () => {
    const api = fresh(), h = api.forBudget(FIXTURE_BUDGET_ID);
    await h.setNeed('insurance', { kind: 'byDate', amountCents: 100, byDate: { repeat: 'months', nextDue: '2027-02-28', everyMonths: 1, dayOfMonth: 31 } });
    const read = await h.getNeed('insurance');
    expect(read.byDate).toMatchObject({ nextDue: '2027-02-28', dayOfMonth: 31 });
    const before = await storedOf(api, FIXTURE_BUDGET_ID, 'insurance');
    await h.setNeed('insurance', { kind: 'byDate', amountCents: 100, byDate: { scheduledItemId: read.byDate?.scheduledItemId, repeat: 'months', nextDue: '2027-02-28', everyMonths: 1 } });
    expect(await storedOf(api, FIXTURE_BUDGET_ID, 'insurance')).toEqual(before);
    await h.setNeed('insurance', { kind: 'byDate', amountCents: 100, byDate: { scheduledItemId: read.byDate?.scheduledItemId, repeat: 'keep' } });
    expect(await storedOf(api, FIXTURE_BUDGET_ID, 'insurance')).toEqual(before);
    await h.setNeed('insurance', { kind: 'byDate', amountCents: 100, byDate: { scheduledItemId: read.byDate?.scheduledItemId, repeat: 'months', nextDue: '2027-03-15', everyMonths: 1 } });
    expect((await storedOf(api, FIXTURE_BUDGET_ID, 'insurance'))?.schedule).toMatchObject({ dayOfMonth: 15, everyN: 1 });
  });
});
