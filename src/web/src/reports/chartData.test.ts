import { describe, expect, it } from 'vitest';
import { dayOf, nearestDate, valueOn } from './chartData';

describe('the balance chart’s hover line', () => {
  const points = [{ date: '2025-12-31', cents: 100 }, { date: '2026-01-05', cents: 250 }, { date: '2026-01-20', cents: -40 }];

  it('snaps to the nearest day on which a drawn line has a point, an earlier day winning a tie', () => {
    const dates = ['2025-12-31', '2026-01-05', '2026-01-20'];
    expect(nearestDate(dates, dayOf('2026-01-06'))).toBe('2026-01-05');
    expect(nearestDate(dates, dayOf('2026-01-12'))).toBe('2026-01-05');
    expect(nearestDate(dates, dayOf('2026-01-13') - 0.5)).toBe('2026-01-05');
    expect(nearestDate(dates, dayOf('2026-01-13'))).toBe('2026-01-20');
    expect(nearestDate(dates, dayOf('2027-01-01'))).toBe('2026-01-20');
    expect(nearestDate([], 0)).toBeUndefined();
  });

  it('reads each line’s own point on or before the day, never adding anything up', () => {
    expect(valueOn(points, '2025-12-31')).toBe(100);
    expect(valueOn(points, '2026-01-04')).toBe(100);
    expect(valueOn(points, '2026-01-05')).toBe(250);
    expect(valueOn(points, '2026-02-01')).toBe(-40);
  });
});
