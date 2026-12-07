import { describe, expect, it } from 'vitest';
import { bankLabel, connectReturnTo, errorWords, feedTimeText, firstOfMonth, readFeedReturn, withoutFeedReturn } from './logic';

describe('bank feed words and return addresses', () => {
  it('words only the callback’s own codes, exactly as the mock-up, and nothing for an unknown one', () => {
    expect(errorWords('declined')).toBe('The bank was not connected, so nothing was changed. Choose Connect a bank… to try again.');
    expect(errorWords('state_invalid')).toBe('That connection attempt had expired or was already used. Choose Connect a bank… to start again.');
    expect(errorWords('issuer_mismatch')).toBe('The answer did not come from openfeed, so it was ignored. Choose Connect a bank… to start again.');
    expect(errorWords('exchange_failed')).toBe('openfeed did not finish the connection. Try again in a few minutes.');
    expect(errorWords('not_admin')).toBe('Only an administrator can connect a bank.');
    expect(errorWords('something_else')).toBeNull();
    expect(errorWords('constructor')).toBeNull();
    expect(errorWords(null)).toBeNull();
  });

  it('names a bank account as institution, name and masked number', () => {
    expect(bankLabel({ institution: 'Example Bank', name: 'Bills Saver', maskedNumber: '••4410' })).toBe('Example Bank · Bills Saver · ••4410');
    expect(bankLabel({ institution: null, name: 'Bills Saver', maskedNumber: null })).toBe('Bills Saver');
  });

  it('returns to the page path with only what reopens the dialog, and reads it back', () => {
    expect(connectReturnTo('/b/b1/accounts/a1', { mode: 'edit', id: 'a1' })).toBe('/b/b1/accounts/a1?bankFeedFor=a1');
    expect(connectReturnTo('/b/b1/budget', { mode: 'add', kind: 'credit' })).toBe('/b/b1/budget?bankFeedFor=new-credit');
    expect(readFeedReturn('?bankFeedFor=a1&bankFeed=connected')).toEqual({ target: { mode: 'edit', id: 'a1' }, connected: true, error: null });
    expect(readFeedReturn('?bankFeedFor=new-cash&bankFeedError=declined')).toEqual({ target: { mode: 'add', kind: 'cash' }, connected: false, error: 'declined' });
    expect(readFeedReturn('?bankFeedError=not_admin')).toEqual({ target: null, connected: false, error: 'not_admin' });
    expect(readFeedReturn('?bankFeedFor=../x')).toEqual({ target: null, connected: false, error: null });
    expect(readFeedReturn('')).toBeNull();
    expect(withoutFeedReturn('?todo=1&bankFeedFor=a1&bankFeed=connected&bankFeedError=x')).toBe('?todo=1');
    expect(withoutFeedReturn('?bankFeedFor=a1')).toBe('');
  });

  it('says a moment as today, a day this year, or a day with its year', () => {
    const now = new Date(2026, 11, 10, 10, 30);
    expect(feedTimeText(new Date(2026, 11, 10, 8, 2).toISOString(), now)).toBe('today, 8:02 am');
    expect(feedTimeText(new Date(2026, 11, 9, 16, 2).toISOString(), now)).toBe('9 Dec, 4:02 pm');
    expect(feedTimeText(new Date(2025, 0, 3, 12, 0).toISOString(), now)).toBe('3 Jan 2025, 12:00 pm');
  });

  it('starts the feed from the first of this month', () => {
    expect(firstOfMonth(new Date(2026, 11, 10))).toBe('2026-12-01');
  });
});
