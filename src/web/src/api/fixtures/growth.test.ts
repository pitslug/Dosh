import { describe, expect, it } from 'vitest';
import { annualRateBp, valueAt } from './growth';

// The fixtures' port of the engine's Growth.AnnualRateBp (docs/SPEC.md 4.29). Every case is pinned to the figure the server's
// own engine tests assert (tests/Engine.Tests/GrowthTests.cs), so the invented server answers growth as the real one does.
describe('growth a year, as the engine works it out', () => {
  it.each([
    ['an unchanged value over a year', 61_000_000, 61_000_000, '2025-03-01', '2026-03-01', 0],
    ['doubling in a year', 100_000, 200_000, '2025-01-01', '2026-01-01', 10_000],
    ['doubling in two years', 100_000, 200_000, '2024-01-01', '2026-01-01', 4_142],
    ['half a year, on the straight line', 100_000, 105_000, '2025-01-01', '2025-07-02', 1_003],
    ['a fall of a tenth in a year', 100_000, 90_000, '2025-01-01', '2026-01-01', -1_000],
    ['the home, 610,000.00 in May 2018 to 780,000.00 in September 2026', 61_000_000, 78_000_000, '2018-05-14', '2026-09-30', 298],
    ['a cent up on a dollar: of rates equally near, the one nearest zero', 100, 101, '2025-01-01', '2026-01-01', 50],
    ['a cent down on a dollar', 100, 99, '2025-01-01', '2026-01-01', -51],
    ['one cent unchanged', 1, 1, '2025-01-01', '2026-01-01', 0],
    ['unchanged over ten days', 100_000, 100_000, '2026-01-01', '2026-01-11', 0],
    ['the fastest rate searched', 1_000_000, 101_000_000, '2025-01-01', '2026-01-01', 1_000_000],
    ['a hundredfold in a year', 100_000, 10_000_000, '2025-01-01', '2026-01-01', 990_000],
    ['to nothing in a year', 100_000, 0, '2025-01-01', '2026-01-01', -10_000],
    ['29 February to 28 February, its anniversary', 100_000, 110_000, '2024-02-29', '2025-02-28', 1_000],
  ])('%s', (_, from, to, fromDate, toDate, bp) => {
    expect(annualRateBp(from, to, fromDate, toDate)).toBe(bp);
  });

  it.each([
    ['the later date on the earlier', 100_000, 110_000, '2026-01-01', '2026-01-01'],
    ['the later date before the earlier', 100_000, 110_000, '2026-01-02', '2026-01-01'],
    ['a first value of nothing', 0, 110_000, '2025-01-01', '2026-01-01'],
    ['a first value below nothing', -1, 110_000, '2025-01-01', '2026-01-01'],
    ['a later value below nothing', 100_000, -1, '2025-01-01', '2026-01-01'],
    ['too fast to say: $1.00 to $2.00 in a day', 100, 200, '2026-01-01', '2026-01-02'],
    ['too fast to say, however large', 1, 1_000_000_000_000, '2026-01-01', '2026-01-02'],
  ])('is null for %s', (_, from, to, fromDate, toDate) => {
    expect(annualRateBp(from, to, fromDate, toDate)).toBeNull();
  });

  it('grows a value as the engine does, so the rate it finds reproduces the history', () => {
    expect(valueAt(61_000_000, 297, '2018-05-14', '2026-09-30')).toBe(77_965_060);
    expect(valueAt(61_000_000, 298, '2018-05-14', '2026-09-30')).toBe(78_028_591);
    expect(valueAt(61_000_000, 299, '2018-05-14', '2026-09-30')).toBe(78_092_169);
    expect(valueAt(100_000, 1_003, '2025-01-01', '2025-07-02')).toBe(105_001);
    expect(valueAt(100_000, 1_000, '2024-02-29', '2025-02-28')).toBe(110_000);
    expect(valueAt(333, 15, '2024-01-01', '2026-01-01')).toBe(333);
    expect(valueAt(1_000, 5, '2025-01-01', '2026-01-01')).toBe(1_001);
  });
});
