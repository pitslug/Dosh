import { describe, expect, it } from 'vitest';
import { atMonth, filtersOf, forTab, searchOf, withAccounts, withBy, withDate, withFocus, withMonth, withRange } from './filters';

describe('report filters in the address', () => {
  it('reads the API’s own names, keeping an empty accounts apart from one left out', () => {
    expect(filtersOf('profit-loss', '?range=custom&from=2026-01-01&to=2026-02-01&accounts=a,b')).toEqual({ range: 'custom', from: '2026-01-01', to: '2026-02-01', accounts: 'a,b' });
    expect(filtersOf('net-worth', '?accounts=')).toEqual({ accounts: '' });
    expect(filtersOf('net-worth', '')).toEqual({});
  });

  it('reads by and focus on Spending only', () => {
    expect(filtersOf('spending', '?by=payee&focus=k')).toEqual({ by: 'payee', focus: 'k' });
    expect(filtersOf('balances', '?by=payee&focus=k')).toEqual({});
  });

  it('keeps a filter given twice as both values, and writes both back, so the server judges what was asked', () => {
    expect(filtersOf('net-worth', '?range=all&range=last-month')).toEqual({ range: ['all', 'last-month'] });
    expect(searchOf({ range: ['all', 'last-month'] })).toBe('?range=all&range=last-month');
  });

  it('writes the filters back in one order, commas as they are', () => {
    expect(searchOf({ focus: 'f', accounts: 'a,b', range: 'custom', to: '2026-02-01', from: '2026-01-01', by: 'payee' }))
      .toBe('?range=custom&from=2026-01-01&to=2026-02-01&accounts=a,b&by=payee&focus=f');
    expect(searchOf({ accounts: '' })).toBe('?accounts=');
    expect(searchOf({})).toBe('');
    expect(searchOf({ focus: 'a&b=c' })).toBe('?focus=a%26b%3Dc');
  });

  it('keeps the filters the tabs share on a tab change, and leaves Spending’s own behind', () => {
    const f = { range: 'custom', from: '2026-01-01', to: '2026-02-01', accounts: 'a', by: 'payee', focus: 'k' };
    expect(forTab(f, 'net-worth')).toEqual({ range: 'custom', from: '2026-01-01', to: '2026-02-01', accounts: 'a' });
    expect(forTab(f, 'spending')).toEqual(f);
  });

  it('starts a custom range from the dates on screen, and drops the dates for any other word', () => {
    expect(withRange({ focus: 'k' }, 'custom', { from: '2026-01-01', to: '2026-12-10' })).toEqual({ range: 'custom', from: '2026-01-01', to: '2026-12-10' });
    expect(withRange({ range: 'custom', from: '2026-01-01', to: '2026-12-10' }, 'all', null)).toEqual({ range: 'all' });
    expect(withDate({ range: 'custom', from: '2026-01-01', to: '2026-12-10', focus: 'k' }, 'to', '2026-03-01')).toEqual({ range: 'custom', from: '2026-01-01', to: '2026-03-01' });
  });

  it('writes the accounts chosen in the order given, and none as accounts=', () => {
    expect(withAccounts({ focus: 'k', range: 'all' }, ['b', 'a'])).toEqual({ range: 'all', accounts: 'b,a' });
    expect(withAccounts({}, [])).toEqual({ accounts: '' });
  });

  it('chooses by and toggles the focus', () => {
    expect(withBy({ focus: 'k', by: 'payee' }, 'category')).toEqual({});
    expect(withBy({}, 'payee')).toEqual({ by: 'payee' });
    expect(withFocus({ range: 'all' }, 'k')).toEqual({ range: 'all', focus: 'k' });
    expect(withFocus({ focus: 'k' }, 'k')).toEqual({});
    expect(withFocus({ focus: 'k' }, null)).toEqual({});
  });

  it('reads and writes month on Spending only, and only beside focus', () => {
    expect(filtersOf('spending', '?focus=k&month=2026-06')).toEqual({ focus: 'k', month: '2026-06' });
    expect(filtersOf('spending', '?month=2026-06')).toEqual({});
    expect(filtersOf('net-worth', '?focus=k&month=2026-06')).toEqual({});
    expect(searchOf({ month: '2026-06', focus: 'k', by: 'payee' })).toBe('?by=payee&focus=k&month=2026-06');
    expect(searchOf({ month: '2026-06' })).toBe('');
    expect(filtersOf('spending', '?focus=k&month=a&month=b')).toEqual({ focus: 'k', month: ['a', 'b'] });
  });

  it('sets the month, and takes it out for the same month again or Every month', () => {
    expect(withMonth({ focus: 'k' }, '2026-06')).toEqual({ focus: 'k', month: '2026-06' });
    expect(withMonth({ focus: 'k', month: '2026-06' }, '2026-05')).toEqual({ focus: 'k', month: '2026-05' });
    expect(withMonth({ focus: 'k', month: '2026-06' }, '2026-06')).toEqual({ focus: 'k' });
    expect(withMonth({ focus: 'k', month: '2026-06' }, null)).toEqual({ focus: 'k' });
  });

  it('the Month box sets the month it names, the one already set included, and Every month takes it out', () => {
    expect(atMonth({ focus: 'k', month: '2026-06' }, '2026-06')).toEqual({ focus: 'k', month: '2026-06' });
    expect(atMonth({ focus: 'k' }, '2026-05')).toEqual({ focus: 'k', month: '2026-05' });
    expect(atMonth({ focus: 'k', month: '2026-06' }, null)).toEqual({ focus: 'k' });
  });

  it('drops the month whenever the focus changes or goes, and with every filter change that drops the focus', () => {
    const f = { range: 'all', focus: 'k', month: '2026-06' };
    expect(withFocus(f, 'j')).toEqual({ range: 'all', focus: 'j' });
    expect(withFocus(f, 'k')).toEqual({ range: 'all' });
    expect(withFocus(f, null)).toEqual({ range: 'all' });
    expect(withRange(f, 'last-month', null)).toEqual({ range: 'last-month' });
    expect(withDate({ ...f, range: 'custom', from: '2026-01-01', to: '2026-06-30' }, 'to', '2026-05-31')).toEqual({ range: 'custom', from: '2026-01-01', to: '2026-05-31' });
    expect(withAccounts(f, ['a'])).toEqual({ range: 'all', accounts: 'a' });
    expect(withBy(f, 'payee')).toEqual({ range: 'all', by: 'payee' });
    expect(forTab(f, 'net-worth')).toEqual({ range: 'all' });
    expect(forTab(f, 'spending')).toEqual(f);
  });
});
