import { describe, expect, it } from 'vitest';
import type { Account } from '../api/types';
import { changedFields, loanChanged, loanFields, loanTermsBody, openingCents, withChanged, type Form, type LoanFields } from './accountForm';

describe('openingCents', () => {
  it('records what a card owes as negative, unless the card is in credit', () => {
    expect(openingCents('credit', 128455, false)).toBe(-128455);
    expect(openingCents('credit', 2500, true)).toBe(2500);
  });
  it('always records a loan as owed', () => {
    expect(openingCents('loan', 41230000, false)).toBe(-41230000);
    expect(openingCents('loan', 41230000, true)).toBe(-41230000);
  });
  it('keeps a cash or tracking figure as typed', () => {
    expect(openingCents('cash', 124935, false)).toBe(124935);
    expect(openingCents('cash', -500, false)).toBe(-500);
    expect(openingCents('tracking', 78000000, false)).toBe(78000000);
  });
});

describe('loanChanged', () => {
  const terms: LoanFields = { rate: '', rateFrom: '', repay: '3200.00', every: 'monthly', nextDue: '2026-12-21', offset: '' };
  it('is false when only other fields, such as the name, changed', () =>
    expect(loanChanged({ ...terms, name: 'Home loan' } as typeof terms, { ...terms, name: 'Mortgage' } as typeof terms)).toBe(false));
  it('is true when any loan term changed', () => expect(loanChanged(terms, { ...terms, rate: '5.50' })).toBe(true));
});

describe('loanTermsBody', () => {
  const shown: LoanFields = { rate: '5.50', rateFrom: '', repay: '3200.00', every: 'monthly', nextDue: '2026-12-21', offset: '' };

  it('sends nothing when no loan term was touched', () => expect(loanTermsBody(shown, shown, true)).toBeNull());

  it('leaves the next repayment out when the owner did not edit it, so the repayment need keeps its schedule', () => {
    const body = loanTermsBody(shown, { ...shown, repay: '3300.00' }, true);
    expect(body).toEqual({ repaymentCents: 330000, frequency: 'monthly', offsetAccountId: null });
    expect(body).not.toHaveProperty('nextDue');
  });

  it('leaves it out when only how often changed', () =>
    expect(loanTermsBody(shown, { ...shown, every: 'fortnightly' }, true)).not.toHaveProperty('nextDue'));

  it('sends the next repayment the owner typed', () =>
    expect(loanTermsBody(shown, { ...shown, nextDue: '2026-12-28' }, true)).toMatchObject({ nextDue: '2026-12-28' }));

  it('refuses an emptied next repayment', () => expect(loanTermsBody(shown, { ...shown, nextDue: '' }, true)).toBe('invalid'));

  it('needs and sends the next repayment with a loan’s first terms', () => {
    const blank: LoanFields = { ...shown, rate: '', repay: '', nextDue: '' };
    expect(loanTermsBody(blank, { ...shown, nextDue: '' }, false)).toBe('invalid');
    expect(loanTermsBody(blank, shown, false)).toMatchObject({ nextDue: '2026-12-21', repaymentCents: 320000 });
  });

  it('saves a loan that has no repayment date (no need by a date) without asking for one', () =>
    expect(loanTermsBody({ ...shown, nextDue: '' }, { ...shown, nextDue: '', repay: '3300.00' }, true))
      .toEqual({ repaymentCents: 330000, frequency: 'monthly', offsetAccountId: null }));

  it('sends the rate only when it changed, however it is written, or with a loan’s first terms', () => {
    expect(loanTermsBody(shown, { ...shown, rate: '5.24' }, true)).toMatchObject({ rateBasisPoints: 524 });
    expect(loanTermsBody(shown, { ...shown, rate: '5.5' }, true)).not.toHaveProperty('rateBasisPoints');
    expect(loanTermsBody(shown, shown, false)).toMatchObject({ rateBasisPoints: 550 });
    // A loan whose rate the server does not know keeps it unknown.
    expect(loanTermsBody({ ...shown, rate: '' }, { ...shown, rate: '', repay: '1.00' }, true)).toMatchObject({ repaymentCents: 100 });
  });

  it('refuses a rate or repayment it cannot read', () => {
    expect(loanTermsBody(shown, { ...shown, rate: 'abc' }, true)).toBe('invalid');
    expect(loanTermsBody(shown, { ...shown, repay: '0' }, true)).toBe('invalid');
  });
});

describe('the fields changed before a trip to openfeed', () => {
  const start: Form = { ...loanFields(null), name: 'Everyday', kind: 'cash', amount: '', asAt: '2026-12-10', inCredit: false };
  const account = (hasTransactions: boolean) => ({ hasTransactions }) as Account;

  it('are the ones that differ from how the form started, one put back to how it was not among them', () => {
    expect(changedFields(start, start)).toEqual({});
    expect(changedFields(start, { ...start, name: 'Bills', inCredit: true, rate: '5' })).toEqual({ name: 'Bills', inCredit: true, rate: '5' });
    expect(changedFields({ ...start, name: 'Bills' }, { ...start, name: '' })).toEqual({ name: '' });
  });

  it('are laid over the form as it starts now, everything else staying as it is now', () => {
    const now: Form = { ...start, name: 'Renamed', asAt: '2026-12-11' };
    expect(withChanged(now, { amount: '5' }, undefined)).toEqual({ ...now, amount: '5' });
    expect(withChanged(now, undefined, undefined)).toEqual(now);
  });

  it('include the kind only of an account whose kind may still change, to one that takes a feed', () => {
    expect(withChanged(start, { kind: 'loan' }, account(false)).kind).toBe('loan');
    expect(withChanged(start, { kind: 'loan' }, account(true)).kind).toBe('cash');
    expect(withChanged(start, { kind: 'super' }, account(false)).kind).toBe('cash');
    // A new account's kind is the return address's, which the form already starts with.
    expect(withChanged(start, { kind: 'loan' }, undefined).kind).toBe('cash');
  });
});
