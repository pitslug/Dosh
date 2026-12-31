import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { dropKeptForms, keepForm, keptForm } from './keptForm';

const KEY = 'account-form:b1';
const NEW_LOAN = { mode: 'add', kind: 'loan' } as const;
const AT = 1_800_000_000_000;
const HOUR = 3_600_000;

beforeEach(() => sessionStorage.clear());
afterEach(() => vi.restoreAllMocks());

const good = { v: 1, target: 'new-loan', savedAt: AT, form: { name: 'Car loan', rate: '6.25' } };
/** What is read back from a stored value, for the dialog and at the moment the good one was made for. */
const read = (value: unknown) => {
  sessionStorage.setItem(KEY, typeof value === 'string' ? value : JSON.stringify(value));
  return keptForm('b1', NEW_LOAN, AT + 1000);
};

describe('the account form kept across a trip to openfeed', () => {
  it('comes back for its budget and its dialog', () => {
    keepForm('b1', NEW_LOAN, { form: { name: 'Car loan', inCredit: true, every: 'weekly', kind: 'loan', asAt: '' }, feedStart: '2026-12-05' }, AT);
    expect(keptForm('b1', NEW_LOAN, AT + HOUR)).toEqual({ form: { name: 'Car loan', inCredit: true, every: 'weekly', kind: 'loan', asAt: '' }, feedStart: '2026-12-05' });
    expect(keptForm('b2', NEW_LOAN, AT)).toBeNull();
    expect(keptForm('b1', { mode: 'add', kind: 'cash' }, AT)).toBeNull();
    expect(keptForm('b1', { mode: 'edit', id: 'a1' }, AT)).toBeNull();
    expect(keptForm('b1', null, AT)).toBeNull();
  });

  it('is given up after an hour, and when its time is ahead of now', () => {
    keepForm('b1', NEW_LOAN, { form: { name: 'Car loan' } }, AT);
    expect(keptForm('b1', NEW_LOAN, AT + HOUR + 1)).toBeNull();
    expect(keptForm('b1', NEW_LOAN, AT - 1)).toBeNull();
  });

  it('is ignored whole when anything in it is not what the form holds', () => {
    expect(read(good)).toEqual({ form: { name: 'Car loan', rate: '6.25' } });
    const bad: unknown[] = [
      '{not json', 'null', '7', [], {}, { ...good, v: 2 }, { ...good, v: '1' }, { ...good, target: 7 }, { ...good, savedAt: String(AT) }, { ...good, savedAt: null },
      { ...good, form: null }, { ...good, form: [] }, { ...good, form: 'name' },
      { ...good, form: { name: 7 } }, { ...good, form: { name: null } }, { ...good, form: { amount: 12 } }, { ...good, form: { rate: 6 } }, { ...good, form: { repay: [] } },
      { ...good, form: { offset: {} } }, { ...good, form: { inCredit: 'true' } }, { ...good, form: { kind: 'made-up' } }, { ...good, form: { every: 'yearly' } },
      { ...good, form: { every: 'constructor' } }, { ...good, form: { asAt: 'yesterday' } }, { ...good, form: { nextDue: 20261221 } },
      { ...good, form: { name: 'Car loan', bankAccountId: 'ba-1' } }, { ...good, form: { constructor: 'x' } },
      { ...good, feedStart: 5 }, { ...good, feedStart: 'soon' }, { ...good, ownStart: false },
    ];
    for (const value of bad) expect(read(value), JSON.stringify(value)).toBeNull();
  });

  it('is dropped whichever budget it was for, and nothing else in the browser’s storage is', () => {
    keepForm('b1', NEW_LOAN, { form: {} }, AT);
    keepForm('b2', NEW_LOAN, { form: {} }, AT);
    sessionStorage.setItem('other', 'x');
    dropKeptForms();
    expect(Object.keys(sessionStorage)).toEqual(['other']);
  });

  it('never throws where the browser has no storage to give', () => {
    vi.spyOn(window, 'sessionStorage', 'get').mockImplementation(() => { throw new DOMException('refused', 'SecurityError'); });
    keepForm('b1', NEW_LOAN, { form: { name: 'x' } }, AT);
    expect(keptForm('b1', NEW_LOAN, AT)).toBeNull();
    dropKeptForms();
  });

  it('leaves no older copy behind when the newer one is refused', () => {
    keepForm('b1', NEW_LOAN, { form: { name: 'Older' } }, AT);
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => { throw new DOMException('full', 'QuotaExceededError'); });
    keepForm('b1', NEW_LOAN, { form: { name: 'Newer' } }, AT);
    expect(keptForm('b1', NEW_LOAN, AT)).toBeNull();
  });
});
