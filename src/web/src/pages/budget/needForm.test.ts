import { describe, expect, it } from 'vitest';
import type { CategoryNeed, NeedByDate } from '../../api/types';
import { dropsStored, initialValues, needBody, saveFromMonths } from './needForm';

// The need window's PUT as a pure function of the read and the form's values (SPEC 4.9, "A category's need").
const today = new Date(2026, 11, 10);
const loan = { isRepayment: false, followsLoan: false, repaymentCents: null, frequency: null, amountFollows: false, scheduleFollows: false };
function readOf(byDate: Partial<NeedByDate>): CategoryNeed {
  return {
    kind: 'byDate', amountCents: 6500, mode: 'topUp', priority: 'important', loan, mayHold: true, mayHoldCode: null, mayHoldDetail: null, revision: 'stamp-1', unreadable: false, saveFromDefault: '2026-12',
    byDate: {
      scheduledItemId: 'si-1', nextDue: '2027-01-09', baseDue: '2027-01-09', ended: false, repeat: 'months', everyMonths: 1, dayOfMonth: 9, isActive: true,
      stored: { offered: true, words: null, weekendRule: null, daysAfter: 0 }, saveFrom: null, ...byDate,
    },
  };
}
const ruled = (over: Partial<NeedByDate> = {}) =>
  readOf({ repeat: 'keep', nextDue: '2026-12-21', baseDue: '2026-12-19', dayOfMonth: 19, stored: { offered: true, words: null, weekendRule: 'nextWeekday', daysAfter: 0 }, ...over });

describe('the need window’s body', () => {
  it('keeps the stored schedule when the date and repeat are as the form started, for a months read', () => {
    const read = readOf({});
    expect(needBody(read, initialValues(read, today), today)).toEqual({
      kind: 'byDate', amountCents: 6500, mode: 'topUp', priority: 'important', byDate: { scheduledItemId: 'si-1', repeat: 'keep', isActive: true }, revision: 'stamp-1',
    });
  });

  it('carries the read’s stamp in every body, so a write decided on a need since changed is refused', () => {
    const read = readOf({});
    const start = initialValues(read, today);
    expect(needBody(read, { ...start, repeat: 'm3' }, today)).toMatchObject({ revision: 'stamp-1' });
    expect(needBody(read, { ...start, kind: 'weekly' }, today)).toMatchObject({ revision: 'stamp-1' });
    expect(needBody(read, { ...start, kind: 'none' }, today)).toMatchObject({ revision: 'stamp-1' });
  });

  it('starts a changed repeat on a kept read from its base date, with its day', () => {
    const read = ruled();
    const v = { ...initialValues(read, today), repeat: 'm3' as const };
    expect(needBody(read, v, today)).toMatchObject({ byDate: { nextDue: '2026-12-19', repeat: 'months', everyMonths: 3, dayOfMonth: 19 } });
    expect(dropsStored(read, needBody(read, v, today))).toEqual({ weekendRule: true, daysAfter: 0 });
    expect(dropsStored(read, needBody(read, initialValues(read, today), today))).toEqual({ weekendRule: false, daysAfter: 0 });
  });

  it('leaves out the day once the date is typed', () => {
    const read = readOf({});
    const v = { ...initialValues(read, today), due: '12/01/2027' };
    expect(needBody(read, v, today)).toMatchObject({ byDate: { nextDue: '2027-01-12', repeat: 'months', everyMonths: 1 } });
    expect(needBody(read, v, today)).not.toHaveProperty('byDate.dayOfMonth');
  });

  it('sends no priority with Nothing, so a priority changed elsewhere stands', () => {
    const read = readOf({});
    expect(needBody(read, { ...initialValues(read, today), kind: 'none', priority: 'critical' }, today))
      .toEqual({ kind: 'none', amountCents: 0, mode: 'topUp', byDate: null, revision: 'stamp-1' });
  });

  it('opens a one-off on Does not repeat with its save-from month, and an unedited one keeps the stored schedule', () => {
    const read = readOf({ repeat: 'once', nextDue: '2027-06-15', baseDue: '2027-06-15', everyMonths: null, dayOfMonth: null, saveFrom: '2027-01' });
    const start = initialValues(read, today);
    expect(start).toMatchObject({ repeat: 'once', due: '15/06/2027', saveFrom: '2027-01' });
    expect(needBody(read, start, today)).toMatchObject({ byDate: { scheduledItemId: 'si-1', repeat: 'keep', isActive: true } });
  });

  it('sends a changed save-from month as a one-off with its date, and never as keep', () => {
    const read = readOf({ repeat: 'once', nextDue: '2027-06-15', baseDue: '2027-06-15', everyMonths: null, dayOfMonth: null, saveFrom: '2027-01' });
    expect(needBody(read, { ...initialValues(read, today), saveFrom: '2027-03' }, today)).toEqual({
      kind: 'byDate', amountCents: 6500, mode: 'topUp', priority: 'important',
      byDate: { scheduledItemId: 'si-1', nextDue: '2027-06-15', repeat: 'once', saveFrom: '2027-03', isActive: true }, revision: 'stamp-1',
    });
    expect(needBody(read, { ...initialValues(read, today), due: '20/06/2027' }, today)).toMatchObject({ byDate: { nextDue: '2027-06-20', repeat: 'once', saveFrom: '2027-01' } });
  });

  it('starts a new one-off saving from the read’s month, never the client’s, and a changed repeat drops a stored weekend rule', () => {
    expect(needBody({ ...readOf({}), saveFromDefault: '2027-02' }, { ...initialValues({ ...readOf({}), saveFromDefault: '2027-02' }, today), repeat: 'once' }, today))
      .toMatchObject({ byDate: { saveFrom: '2027-02' } });
    const read = readOf({});
    expect(needBody(read, { ...initialValues(read, today), repeat: 'once' }, today))
      .toMatchObject({ byDate: { scheduledItemId: 'si-1', nextDue: '2027-01-09', repeat: 'once', saveFrom: '2026-12' } });
    expect(needBody(read, { ...initialValues(read, today), repeat: 'once' }, today)).not.toHaveProperty('byDate.everyMonths');
    const kept = ruled();
    expect(dropsStored(kept, needBody(kept, { ...initialValues(kept, today), repeat: 'once' }, today))).toEqual({ weekendRule: true, daysAfter: 0 });
  });

  it('offers save-from months from the read’s month to the date’s month, with the stored and chosen months always among them', () => {
    const read = readOf({});
    expect(saveFromMonths(read, '2027-03-15', '2026-12')).toEqual(['2026-12', '2027-01', '2027-02', '2027-03']);
    expect(saveFromMonths(read, '2027-03-15', '2027-05').slice(-2)).toEqual(['2027-03', '2027-05']);
    const stored = readOf({ repeat: 'once', nextDue: '2027-03-15', baseDue: '2027-03-15', everyMonths: null, dayOfMonth: null, saveFrom: '2026-09' });
    expect(saveFromMonths(stored, '2027-03-15', '2027-01')).toEqual(['2026-09', '2026-12', '2027-01', '2027-02', '2027-03']);
  });
});
