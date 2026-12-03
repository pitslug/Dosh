import { describe, expect, it, vi } from 'vitest';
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
  it('reads a timestamp as its local calendar day, not its UTC one', () => {
    vi.stubEnv('TZ', 'Australia/Brisbane');
    try {
      // 8 pm UTC on 30 November is 6 am on 1 December in Brisbane.
      expect(lastReconciledText('2025-11-30T20:00:00Z', new Date(2026, 11, 4, 12))).toBe('Last reconciled 1 Dec 2025');
    } finally {
      vi.unstubAllEnvs();
    }
  });
  it('never rolls an impossible plain date into another month', () => {
    expect(lastReconciledText('2025-02-30', today)).toBe('Last reconciled 2025-02-30');
  });
  it.each(['America/Los_Angeles', 'Pacific/Auckland', 'UTC'])('reads a plain date as that day in %s', (zone) => {
    // Node reads TZ again when it changes, so this runs the dates under that zone.
    vi.stubEnv('TZ', zone);
    try {
      expect(lastReconciledText('2025-11-30', new Date(2026, 11, 4, 12))).toBe('Last reconciled 30 Nov 2025');
      expect(lastReconciledText('2026-12-04', new Date(2026, 11, 4, 12))).toBe('Last reconciled today');
    } finally {
      vi.unstubAllEnvs();
    }
  });
});
