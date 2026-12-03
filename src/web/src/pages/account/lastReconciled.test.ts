import { describe, expect, it } from 'vitest';
import { lastReconciledText } from './lastReconciled';

// The account header's "Last reconciled" (owner, 4 December 2026): a day in today's year keeps the short form, a day in
// any other year carries its year.
const today = new Date(2026, 11, 4);

describe('lastReconciledText', () => {
  it('says so when the account was never reconciled', () => {
    expect(lastReconciledText(null, today)).toBe('Not reconciled yet');
  });
  it('says today for a reconcile today', () => {
    expect(lastReconciledText('2026-12-04', today)).toBe('Last reconciled today');
  });
  it('keeps the short form for a day in the current year', () => {
    expect(lastReconciledText('2026-11-30', today)).toBe('Last reconciled 30 Nov');
    expect(lastReconciledText('2026-01-01', today)).toBe('Last reconciled 1 Jan');
  });
  it('carries the year for a day in an earlier year', () => {
    expect(lastReconciledText('2025-11-30', today)).toBe('Last reconciled 30 Nov 2025');
    expect(lastReconciledText('2025-12-31', today)).toBe('Last reconciled 31 Dec 2025');
  });
  it('carries the year for a day in a later year too', () => {
    expect(lastReconciledText('2027-01-02', today)).toBe('Last reconciled 2 Jan 2027');
  });
  it('reads a timestamp as its local calendar day', () => {
    const at = new Date(2025, 10, 30, 23, 30).toISOString();
    expect(lastReconciledText(at, today)).toBe('Last reconciled 30 Nov 2025');
  });
});
