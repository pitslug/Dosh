import type { IsoDate } from '../api/types';

/** The point of a line on or after a date (its last when none is): what a chart's hover line reads. A lookup, never a sum. */
export function pointAt<P extends { date: IsoDate }>(points: readonly P[], iso: IsoDate): P | undefined {
  let lo = 0, hi = points.length - 1;
  while (lo < hi) { const mid = (lo + hi) >> 1; if ((points[mid]?.date ?? '') < iso) lo = mid + 1; else hi = mid; }
  return points[lo];
}
