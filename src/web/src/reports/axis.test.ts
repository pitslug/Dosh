import { describe, expect, it } from 'vitest';
import { axisMoney } from '../loanSimulator/words';
import { niceStep, yScale } from './chartData';

/** A label read back as cents: "$1.2k" is 120000, "−$40k" is -4000000, "$0.50" is 50. */
function cents(label: string): number {
  const m = /^(−?)\$([\d,]+(?:\.\d+)?)([km]?)$/.exec(label);
  if (!m) throw new Error(`not an axis label: ${label}`);
  const n = Number((m[2] ?? '').replace(/,/g, '')) * (m[3] === 'm' ? 1e6 : m[3] === 'k' ? 1e3 : 1);
  return Math.round(n * 100) * (m[1] ? -1 : 1);
}

describe('axis labels', () => {
  it('are written at their step’s resolution: no two ticks share a label, and each label equals its tick', () => {
    const ranges = [[0, 120_000], [0, 98_000], [0, 140_000], [-60_000_000, 104_000_000], [-150_000, 1_200_000], [0, 1_250_000],
      [0, 300], [0, 7], [-4_500, 0], [0, 98_000_000_000], [-1_400_000, -200], [0, 260_000_000]];
    for (const vals of ranges) {
      const Y = yScale(vals, 0, 100);
      const labels = Y.ticks.map((t) => axisMoney(t, Y.step));
      expect(new Set(labels).size, labels.join(' ')).toBe(labels.length);
      labels.forEach((l, i) => expect(cents(l), `${l} for ${Y.ticks[i]}`).toBe(Math.round(Y.ticks[i] ?? NaN)));
    }
  });

  it('reads as the loan simulator’s and the reports’ charts draw them', () => {
    expect(axisMoney(120_000, 20_000)).toBe('$1.2k');
    expect(axisMoney(150_000, 50_000)).toBe('$1.5k');
    expect(axisMoney(80_000, 20_000)).toBe('$800');
    expect(axisMoney(0, 20_000)).toBe('$0');
    expect(axisMoney(-4_000_000, 2_000_000)).toBe('−$40k');
    expect(axisMoney(110_000_000, 10_000_000)).toBe('$1.1m');
    expect(axisMoney(100_000_000, 20_000_000)).toBe('$1m');
    expect(axisMoney(65_000_000, 10_000_000)).toBe('$650k');
    expect(axisMoney(50, 10)).toBe('$0.50');
    // The loan simulator's grid: steps from niceStep, from zero up.
    const step = niceStep(120_000_000 / 5);
    const labels = [0, 1, 2, 3, 4, 5].map((k) => axisMoney(k * step, step));
    expect(labels).toEqual(['$0', '$200k', '$400k', '$600k', '$800k', '$1m']);
  });
});
