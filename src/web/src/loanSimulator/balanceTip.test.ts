import { describe, expect, it } from 'vitest';
import type { SimPoint, SimulationResult } from '../api/types';
import { balanceTip } from './balanceTip';

const point = (date: string, balanceCents: number, offsetCents: number, interestToDateCents: number): SimPoint => ({
  date, balanceCents, offsetCents, netOwingCents: balanceCents - offsetCents, interestToDateCents, paidToDateCents: 0,
  propertyCents: 0, splitCents: 0, portfolioCents: 0, lvrBp: null,
});

// Your strategy ends (paid off) in January 2030 with $9,000 in the offset; minimum only runs to 2035.
const result = {
  tiles: { paidOff: '2030-01-01', cleared: true },
  series: {
    strategy: [point('2026-01-01', 50_000_00, 1_000_00, 0), point('2028-01-01', 20_000_00, 5_000_00, 3_000_00), point('2030-01-01', 0, 9_000_00, 4_000_00)],
    minimum: [point('2026-01-01', 50_000_00, 0, 0), point('2028-01-01', 40_000_00, 0, 5_000_00), point('2030-01-01', 30_000_00, 0, 8_000_00), point('2032-07-01', 15_000_00, 0, 11_000_00), point('2035-01-01', 0, 0, 13_000_00)],
    withoutRecycling: null, holdingBack: null,
  },
} as unknown as SimulationResult;

describe('the balance chart’s tip', () => {
  it('while your strategy runs shows both lines and the strategy’s figures on its point’s date', () => {
    const t = balanceTip(result, '2027-06-01');
    expect(t?.date).toBe('2028-01-01');
    expect(t?.rows).toEqual([['Minimum only', '$40,000'], ['Your strategy', '$20,000'], ['Offset', '$5,000'], ['Net owing', '$15,000'], ['Interest so far', '$3,000']]);
  });

  it('after your strategy has ended shows only what belongs to the minimum line’s date: no offset or interest from the strategy’s end', () => {
    const t = balanceTip(result, '2032-03-01');
    expect(t?.date).toBe('2032-07-01');
    expect(t?.rows).toEqual([['Minimum only', '$15,000'], ['Your strategy', 'Paid off Jan 2030']]);
  });

  it('on the strategy’s last date still shows its own figures there', () => {
    const t = balanceTip(result, '2030-01-01');
    expect(t?.date).toBe('2030-01-01');
    expect(t?.rows.map(([k]) => k)).toEqual(['Minimum only', 'Your strategy', 'Offset', 'Net owing', 'Interest so far']);
  });

  it('leaves minimum only out when it has no point on the strategy point’s date (a lump sum between repayments)', () => {
    const lump = { ...result, series: { ...result.series,
      strategy: [result.series.strategy[0], point('2027-03-15', 30_000_00, 2_000_00, 2_000_00), ...result.series.strategy.slice(1)] } } as SimulationResult;
    const t = balanceTip(lump, '2027-03-10');
    expect(t?.date).toBe('2027-03-15');
    expect(t?.rows).toEqual([['Your strategy', '$30,000'], ['Offset', '$2,000'], ['Net owing', '$28,000'], ['Interest so far', '$2,000']]);
  });

  it('when minimum only ended first, says so with the server’s month on the strategy’s later points', () => {
    const early = { ...result, tiles: { ...result.tiles, minimumPaidOff: '2029-01-01' },
      series: { ...result.series, minimum: [result.series.minimum[0], point('2028-01-01', 40_000_00, 0, 5_000_00), point('2029-01-01', 0, 0, 6_000_00)] } } as SimulationResult;
    const t = balanceTip(early, '2029-06-01');
    expect(t?.date).toBe('2030-01-01');
    expect(t?.rows[0]).toEqual(['Minimum only', 'Paid off Jan 2029']);
    expect(t?.rows[1]).toEqual(['Your strategy', '$0']);
  });

  it('past both ends, with minimum only ending first, shows the strategy’s last point', () => {
    const later = { ...result, series: { ...result.series, minimum: result.series.minimum.slice(0, 3) } } as SimulationResult;
    const t = balanceTip(later, '2031-01-01');
    expect(t?.date).toBe('2030-01-01');
    expect(t?.rows[0]).toEqual(['Minimum only', '$30,000']);
    expect(t?.rows[1]).toEqual(['Your strategy', '$0']);
  });
});
