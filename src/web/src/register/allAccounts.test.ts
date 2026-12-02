import { describe, expect, it } from 'vitest';
import { bulkFilter, filterParams, filtersOn, grownCount, listQuery, MAX_ROWS, quickRange, rangeOf, readFilters, NO_FILTERS, ROWS_STEP } from './allAccounts';

const today = new Date(2026, 11, 10);

describe('All accounts filters in the address', () => {
  it('reads every filter by the API names, ids and words only', () => {
    const f = readFilters(new URLSearchParams('category=c1&payeeId=p1&accountId=a1&from=2026-12-01&to=2026-12-31&search=swim&attention=true&transfers=hide'));
    expect(f).toEqual({ category: 'c1', payeeId: 'p1', accountId: 'a1', from: '2026-12-01', to: '2026-12-31', search: 'swim', attention: true, hideTransfers: true });
  });

  it('reads an empty address as no filters, and attention only when it is the word true', () => {
    expect(readFilters(new URLSearchParams(''))).toEqual(NO_FILTERS);
    expect(readFilters(new URLSearchParams('attention=yes')).attention).toBe(false);
    expect(readFilters(new URLSearchParams('transfers=show')).hideTransfers).toBe(false);
  });

  it('writes only the filters that are set, so an unfiltered page has a bare address', () => {
    expect(filterParams(NO_FILTERS).toString()).toBe('');
    expect(filterParams({ ...NO_FILTERS, category: 'none', from: '2026-11-01' }).toString()).toBe('category=none&from=2026-11-01');
    expect(filterParams({ ...NO_FILTERS, attention: true }).toString()).toBe('attention=true');
    expect(filterParams({ ...NO_FILTERS, hideTransfers: true }).toString()).toBe('transfers=hide');
  });

  it('round-trips through the address', () => {
    const f = { ...NO_FILTERS, category: 'income', accountId: 'a1', search: 'pay' };
    expect(readFilters(filterParams(f))).toEqual(f);
  });

  it('says whether anything filters, the search included', () => {
    expect(filtersOn(NO_FILTERS)).toBe(false);
    expect(filtersOn({ ...NO_FILTERS, search: 'x' })).toBe(true);
    expect(filtersOn({ ...NO_FILTERS, attention: true })).toBe(true);
    expect(filtersOn({ ...NO_FILTERS, hideTransfers: true })).toBe(true);
  });
});

describe('the quick date ranges', () => {
  it('this month, last month and this year run from today; All clears both ends', () => {
    expect(quickRange('month', today)).toEqual({ from: '2026-12-01', to: '2026-12-31' });
    expect(quickRange('lastmonth', today)).toEqual({ from: '2026-11-01', to: '2026-11-30' });
    expect(quickRange('year', today)).toEqual({ from: '2026-01-01', to: '2026-12-31' });
    expect(quickRange('all', today)).toEqual({ from: '', to: '' });
  });

  it('last month in January is December of the year before', () => {
    expect(quickRange('lastmonth', new Date(2027, 0, 5))).toEqual({ from: '2026-12-01', to: '2026-12-31' });
  });

  it('presses the quick range the dates match, and none for other dates', () => {
    expect(rangeOf({ ...NO_FILTERS, from: '2026-12-01', to: '2026-12-31' }, today)).toBe('month');
    expect(rangeOf(NO_FILTERS, today)).toBe('all');
    expect(rangeOf({ ...NO_FILTERS, from: '2026-12-02', to: '2026-12-31' }, today)).toBeNull();
  });
});

describe('the list query', () => {
  it('sends the filters as the server names them and reads the first `count` rows as one list, leaving out what is not set', () => {
    expect(listQuery({ ...NO_FILTERS, category: 'none', attention: true, search: '  swim ' }, 200)).toEqual({ category: 'none', attention: true, search: 'swim', offset: 0, limit: 200 });
    expect(listQuery(NO_FILTERS, 100)).toEqual({ offset: 0, limit: 100 });
    expect(listQuery({ ...NO_FILTERS, hideTransfers: true }, 100)).toEqual({ transfers: 'hide', offset: 0, limit: 100 });
  });
});

describe('how many rows the list asks for', () => {
  it('starts at 100 and grows by 100 to at most 5,000, the server’s limit', () => {
    expect([ROWS_STEP, MAX_ROWS]).toEqual([100, 5000]);
    expect(grownCount(100)).toBe(200);
    expect(grownCount(4950)).toBe(5000);
    expect(grownCount(5000)).toBe(5000);
  });
});

describe('the bulk filter', () => {
  it('is the list read’s filters in the read’s own words, without paging', () => {
    expect(bulkFilter({ category: 'none', payeeId: 'p1', accountId: 'a1', from: '2026-12-01', to: '2026-12-31', search: 'swim', attention: true, transfers: 'hide', offset: 0, limit: 300 }))
      .toEqual({ category: 'none', payeeId: 'p1', accountId: 'a1', from: '2026-12-01', to: '2026-12-31', search: 'swim', attention: 'true', transfers: 'hide' });
    expect(bulkFilter(listQuery(NO_FILTERS, 100))).toEqual({});
  });
});