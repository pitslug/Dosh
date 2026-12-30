import { amountOf, amountShown, KEYS, pressKey, type Key } from './amount';

const press = (keys: string, from = '') => (keys.match(/00|./g) ?? []).reduce((t, k) => pressKey(t, (k === '<' ? 'erase' : k) as Key), from);

describe('typing an amount', () => {
  it('takes the cents first, so the point is never typed (owner, 31 December 2026)', () => {
    const shown: string[] = [];
    let text = '';
    for (const k of ['1', '2', '5'] as const) { text = pressKey(text, k); shown.push(amountShown(text)); }
    expect(shown).toEqual(['$0.01', '$0.12', '$1.25']);
  });
  it.each([['5000', 5000, '$50.00'], ['425000', 425000, '$4,250.00'], ['5', 5, '$0.05'], ['', 0, '$0.00'], ['007', 7, '$0.07'], ['0', 0, '$0.00'], ['125<', 12, '$0.12'], ['12<<<', 0, '$0.00'],
    ['999999999', 999999999, '$9,999,999.99'], ['9999999991', 999999999, '$9,999,999.99'], ['9999999900', 99999999, '$999,999.99']])('%s', (keys, cents, shown) => {
    const text = press(keys);
    expect(amountOf(text)).toBe(cents);
    expect(amountShown(text)).toBe(shown);
  });
  it('is empty again at nothing, which is how a form knows that nothing is typed', () => {
    expect(press('0')).toBe(''); expect(press('00')).toBe(''); expect(press('5<')).toBe('');
  });
  it('goes on from an amount that was filled in, one past the most that can be typed too', () => {
    expect(press('<', '45.50')).toBe('4.55');
    expect(press('1', '45.50')).toBe('455.01');
    expect(press('1', '123456789.00')).toBe('123456789.00');
    expect(press('<', '123456789.00')).toBe('12345678.90');
  });
  it('gives whole cents for every amount a person can type', () => {
    for (let c = 1; c < 10000; c += 7) expect(amountOf(press(String(c)))).toBe(c);
    expect(KEYS).toHaveLength(12);
  });
});
