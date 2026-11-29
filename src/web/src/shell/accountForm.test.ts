import { describe, expect, it } from 'vitest';
import { loanChanged, openingCents } from './accountForm';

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
  const terms = { rate: '', rateFrom: '', repay: '3200.00', every: 'monthly', nextDue: '2026-12-21', offset: '' };
  it('is false when only other fields, such as the name, changed', () =>
    expect(loanChanged({ ...terms, name: 'Home loan' } as typeof terms, { ...terms, name: 'Mortgage' } as typeof terms)).toBe(false));
  it('is true when any loan term changed', () => expect(loanChanged(terms, { ...terms, rate: '5.50' })).toBe(true));
});
