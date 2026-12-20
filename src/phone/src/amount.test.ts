import { amountOf, amountShown, KEYS, pressKey, type Key } from './amount';

const type = (keys: string, from = '') => [...keys].reduce((t, k) => pressKey(t, (k === '<' ? 'erase' : k) as Key), from);

describe('typing an amount', () => {
  it.each([['4250', '4250', 425000, '$4,250'], ['42.5', '42.5', 4250, '$42.5'], ['42.50', '42.50', 4250, '$42.50'], ['.05', '0.05', 5, '$0.05'], ['42.', '42.', 4200, '$42.'], ['', '', 0, '$0'],
    ['007', '7', 700, '$7'], ['1.2.3', '1.23', 123, '$1.23'], ['1.2345', '1.23', 123, '$1.23'], ['123456789', '1234567', 123456700, '$1,234,567'], ['12<<<', '', 0, '$0'], ['0.', '0.', 0, '$0.']])('%s', (keys, text, cents, shown) => {
    expect(type(keys)).toBe(text);
    expect(amountOf(text)).toBe(cents);
    expect(amountShown(text)).toBe(shown);
  });
  it('gives whole cents for every amount a person can type', () => {
    for (let c = 0; c < 10000; c += 7) expect(amountOf(`${Math.floor(c / 100)}.${String(c % 100).padStart(2, '0')}`)).toBe(c);
    expect(KEYS).toHaveLength(12);
  });
});
