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

  const amount = (over: Partial<CategoryNeed>): CategoryNeed => ({ ...readOf({}), kind: 'monthly', amountCents: 20000, mode: 'setAside', byDate: null, ...over });

  it('an unedited savings category sends back what it read: its amount set aside, or no set amount (SPEC 4.46)', () => {
    const saves = amount({ priority: 'savings' });
    expect(initialValues(saves, today)).toMatchObject({ side: 'save', saveAmount: '200.00', saveKind: 'monthly' });
    expect(needBody(saves, initialValues(saves, today), today))
      .toEqual({ kind: 'monthly', amountCents: 20000, mode: 'setAside', priority: 'savings', byDate: null, revision: 'stamp-1' });
    const none = amount({ kind: 'none', amountCents: 0, mode: 'topUp', priority: 'savings' });
    expect(needBody(none, initialValues(none, today), today)).toEqual({ kind: 'none', amountCents: 0, mode: 'setAside', priority: 'savings', byDate: null, revision: 'stamp-1' });
  });

  it('critical savings opens and saves as critical; no set amount is always flexible, and the choice is kept beside it (owner, 1 January 2027)', () => {
    const read = amount({ priority: 'criticalSavings' });
    const start = initialValues(read, today);
    expect(start).toMatchObject({ side: 'save', saveAmount: '200.00', saveKind: 'monthly', savePriority: 'criticalSavings', priority: 'important' });
    const unedited = needBody(read, start, today);
    expect(unedited).toEqual({ kind: 'monthly', amountCents: 20000, mode: 'setAside', priority: 'criticalSavings', byDate: null, revision: 'stamp-1' });
    expect(needBody(read, { ...start, savePriority: 'savings' }, today)).toMatchObject({ kind: 'monthly', priority: 'savings' });
    expect(needBody(read, { ...start, saveKind: 'none' }, today)).toMatchObject({ kind: 'none', priority: 'savings' });
    // To spending it starts as Important, even with Nothing.
    expect(needBody(read, { ...start, side: 'spend', kind: 'none' }, today)).toMatchObject({ kind: 'none', priority: 'important' });
    // A spending category starts savings as flexible, critical or not.
    expect(initialValues(amount({ priority: 'critical' }), today).savePriority).toBe('savings');
  });

  it('each side keeps its own values: savings always sets aside, and going across and back puts the body back', () => {
    const read = amount({ kind: 'weekly', mode: 'topUp', priority: 'critical' });
    const start = initialValues(read, today), unedited = needBody(read, start, today);
    const across = { ...start, side: 'save' as const };
    expect(needBody(read, across, today)).toMatchObject({ kind: 'weekly', amountCents: 20000, mode: 'setAside', priority: 'savings', byDate: null });
    const typed = { ...across, saveAmount: '35', saveKind: 'fortnightly' as const };
    expect(needBody(read, typed, today)).toMatchObject({ kind: 'fortnightly', amountCents: 3500 });
    expect(needBody(read, { ...typed, side: 'spend' }, today)).toEqual(unedited);
    expect(needBody(read, { ...across, saveAmount: 'x' }, today)).toHaveProperty('error');
    // A need by a date starts savings on a month with no amount, which is asked for.
    expect(needBody(readOf({}), { ...initialValues(readOf({}), today), side: 'save' }, today)).toHaveProperty('error');
  });

  it('a sum typed in the empty Savings box works from nothing, never from the amount by a date the window does not show', () => {
    const read = readOf({});
    const saving = { ...initialValues(read, today), side: 'save' as const, saveAmount: '+50' };
    expect(needBody(read, saving, today)).toMatchObject({ kind: 'monthly', amountCents: 5000, priority: 'savings' });
  });

  it('savings moved to spending starts as Important, and says so even with Nothing', () => {
    const read = amount({ priority: 'savings' });
    const spend = { ...initialValues(read, today), side: 'spend' as const };
    expect(needBody(read, spend, today)).toMatchObject({ kind: 'monthly', amountCents: 20000, mode: 'setAside', priority: 'important' });
    expect(needBody(read, { ...spend, kind: 'none' }, today)).toEqual({ kind: 'none', amountCents: 0, mode: 'topUp', priority: 'important', byDate: null, revision: 'stamp-1' });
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
