import { amountOf, amountShown, KEYS, pressKey, pressSum, sumCents, sumSaid, sumShown, type Key, type Sum } from './amount';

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

/** The keys of an allocation, one after another, on the figure stored. */
const add = (keys: string, stored = 10000, from: Sum | null = null) => (keys.match(/00|./g) ?? []).reduce((sum, k) => pressSum(sum, stored, (k === '<' ? 'erase' : k) as Key), from);

describe('typing an allocation (owner, 1 January 2027)', () => {
  it.each([
    ['', 10000, null], // the figure stored, until something is pressed
    ['125', 125, null], // the first figure takes its place
    ['0', 0, null], ['00', 0, null],
    ['<', 1000, null], ['<<<<<<', 0, null],
    ['+5000', 15000, '$100.00 + $50.00'], ['-5000', 5000, '$100.00 \u2212 $50.00'],
    ['+', 10000, '$100.00 + $0.00'],
    ['-15000', -5000, '$100.00 \u2212 $150.00'], // below zero, as on the website
    ['500+250', 750, '$5.00 + $2.50'],
    ['+5000-2500', 12500, '$150.00 \u2212 $25.00'], // another operator folds the sum in and goes on from it
    ['+-5', 9995, '$100.00 \u2212 $0.05'], ['-+5', 10005, '$100.00 + $0.05'], // nothing typed yet: the last one pressed counts
  ])('%s', (keys, cents, words) => {
    const sum = add(keys);
    expect(sumCents(sum, 10000)).toBe(cents);
    expect(sumShown(sum)).toBe(words);
  });
  it('takes back the last figure, then the operator, then what was there before it', () => {
    const shown = (keys: string) => [sumShown(add(keys)), sumCents(add(keys), 10000)];
    expect(shown('+50<')).toEqual(['$100.00 + $0.05', 10005]);
    expect(shown('+5<')).toEqual(['$100.00 + $0.00', 10000]);
    expect(add('+5<<')).toBeNull(); // nothing typed at all: the figure stored again
    expect(shown('125+5<<')).toEqual([null, 125]);
    expect(shown('125+5<<<')).toEqual([null, 12]);
    expect(shown('+5000-<')).toEqual(['$100.00 + $50.00', 15000]); // the sum that was folded in
    expect(shown('+-<')).toEqual([null, 10000]); // one operator, changed, not two
  });
  it('starts from nothing when a stored figure below zero is erased, and types over it', () => {
    expect(sumCents(add('<', -5000), -5000)).toBe(0);
    expect(sumCents(add('125', -5000), -5000)).toBe(125);
    expect([sumShown(add('+5000', -5000)), sumCents(add('+5000', -5000), -5000)]).toEqual(['\u2212$50.00 + $50.00', 0]);
  });
  it('holds what a sum was started on when the figure stored changes, and follows that figure until then', () => {
    const sum = add('+5000', 10000);
    expect(sumShown(sum)).toBe('$100.00 + $50.00');
    expect(sumCents(sum, 12000)).toBe(15000);
    expect(sumCents(add('125', 10000), 12000)).toBe(125);
    expect(sumCents(null, 12000)).toBe(12000);
  });
  it('never goes past the most that can be typed, either way, but comes back from a figure beyond it', () => {
    expect(sumCents(add('9999999991', 0), 0)).toBe(999999999);
    expect(sumCents(add('+1', 999999999), 999999999)).toBe(999999999); // the key does nothing
    expect(sumCents(add('-999999999', -5), -5)).toBe(-5 - 99999999);
    expect(sumCents(add('-5000', 2000000000), 2000000000)).toBe(1999995000);
  });
  it('says the sum in words', () => {
    expect(sumSaid(add('+5000'))).toBe('$100.00 plus $50.00');
    expect(sumSaid(add('-5000'))).toBe('$100.00 minus $50.00');
    expect(sumSaid(add('5000'))).toBeNull();
  });
});
