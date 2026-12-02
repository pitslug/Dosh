import { describe, expect, it } from 'vitest';
import type { CategoryNeed, NeedByDate } from '../../api/types';
import { dropsStored, initialValues, needBody } from './needForm';

// The need window's PUT as a pure function of the read and the form's values (SPEC 4.9, "A category's need").
const today = new Date(2026, 11, 10);
const loan = { isRepayment: false, followsLoan: false, repaymentCents: null, frequency: null, amountFollows: false, scheduleFollows: false };
function readOf(byDate: Partial<NeedByDate>): CategoryNeed {
  return {
    kind: 'byDate', amountCents: 6500, mode: 'topUp', priority: 'important', loan, mayHold: true, mayHoldCode: null, mayHoldDetail: null,
    byDate: {
      scheduledItemId: 'si-1', nextDue: '2027-01-09', repeat: 'months', everyMonths: 1, dayOfMonth: 9, isActive: true,
      stored: { offered: true, words: null, weekendRule: null, daysAfter: 0 }, ...byDate,
    },
  };
}
const ruled = (over: Partial<NeedByDate> = {}) =>
  readOf({ repeat: 'keep', nextDue: '2026-12-21', baseDue: '2026-12-19', dayOfMonth: 19, stored: { offered: true, words: null, weekendRule: 'nextWeekday', daysAfter: 0 }, ...over });

describe('the need window’s body', () => {
  it('keeps the stored schedule when the date and repeat are as the form started, for a months read', () => {
    const read = readOf({});
    expect(needBody(read, initialValues(read, today), today)).toEqual({
      kind: 'byDate', amountCents: 6500, mode: 'topUp', priority: 'important', byDate: { scheduledItemId: 'si-1', repeat: 'keep', isActive: true },
    });
  });

  it('starts a changed repeat on a kept read from its base date, with its day', () => {
    const read = ruled();
    const v = { ...initialValues(read, today), repeat: 'm3' as const };
    expect(needBody(read, v, today)).toMatchObject({ byDate: { nextDue: '2026-12-19', repeat: 'months', everyMonths: 3, dayOfMonth: 19 } });
    expect(dropsStored(read, needBody(read, v, today))).toEqual({ weekendRule: true, daysAfter: 0 });
    expect(dropsStored(read, needBody(read, initialValues(read, today), today))).toEqual({ weekendRule: false, daysAfter: 0 });
  });

  it('starts from the read’s next date when the server sends no base date', () => {
    const read = ruled({ baseDue: undefined });
    const v = { ...initialValues(read, today), repeat: 'm1' as const };
    expect(needBody(read, v, today)).toMatchObject({ byDate: { nextDue: '2026-12-21', repeat: 'months', everyMonths: 1 } });
    expect(needBody(read, v, today)).not.toHaveProperty('byDate.dayOfMonth');
  });

  it('leaves out the day once the date is typed', () => {
    const read = readOf({});
    const v = { ...initialValues(read, today), due: '12/01/2027' };
    expect(needBody(read, v, today)).toMatchObject({ byDate: { nextDue: '2027-01-12', repeat: 'months', everyMonths: 1 } });
    expect(needBody(read, v, today)).not.toHaveProperty('byDate.dayOfMonth');
  });

  it('sends the read’s priority with Nothing, as the PUT sets it for none', () => {
    const read = readOf({});
    expect(needBody(read, { ...initialValues(read, today), kind: 'none', priority: 'critical' }, today))
      .toEqual({ kind: 'none', amountCents: 0, mode: 'topUp', priority: 'important', byDate: null });
  });
});
