import { describe, expect, it } from 'vitest';
import { FRAME, rateChart } from './rates';

const TODAY = '2026-12-10';
const { W, L, R } = FRAME;
const RIGHT = W - R;
const chart = (...rates: [string, number][]) => rateChart(rates.map(([fromDate, rateBasisPoints]) => ({ id: fromDate, fromDate, rateBasisPoints })), TODAY);

describe('the rate chart', () => {
  it('draws a rate starting today as a flat line across, marked now', () => {
    const c = chart([TODAY, 550]);
    expect(c.path).toMatch(new RegExp(`^M${L}\\.0 [\\d.]+H${RIGHT}\\.0$`));
    expect(c.now?.rateBasisPoints).toBe(550);
    expect(c.mark?.x).toBe(RIGHT);
    expect(c.rateAt(0).rateBasisPoints).toBe(550);
  });

  it('runs from a first rate starting today to the last one to come', () => {
    const c = chart([TODAY, 550], ['2027-06-01', 500]);
    expect(c.path).toMatch(/^M40\.0 [\d.]+H466\.0V[\d.]+H466\.0$/);
    expect(c.now?.rateBasisPoints).toBe(550);
    expect(c.mark?.x).toBe(L);
  });

  it('marks no rate as now when none has started', () => {
    const c = chart(['2027-01-01', 500], ['2027-06-01', 525]);
    expect([c.now, c.mark]).toEqual([null, null]);
    expect(c.start.x).toBe(L);
    expect(c.path).not.toContain('NaN');
    const one = chart(['2027-01-01', 500]);
    expect([one.now, one.mark]).toEqual([null, null]);
    expect(one.path).toMatch(/^M40\.0 [\d.]+H466\.0$/);
  });

  it('keeps the line on the chart, with a few grid lines, however far the rates are apart', () => {
    for (const c of [chart(['2020-01-01', 0]), chart(['1900-01-01', 0], ['2026-01-01', 10000])]) {
      expect(c.path).not.toContain('NaN');
      expect(c.grid.length).toBeGreaterThan(1);
      expect(c.grid.length).toBeLessThan(9);
      expect(c.years.length).toBeLessThan(12);
    }
  });
});
