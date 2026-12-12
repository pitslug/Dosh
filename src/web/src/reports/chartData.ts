// The reports' chart colours and the lookups the hover line reads: positions and lookups only, never a sum.
import type { BalancePoint, IsoDate } from '../api/types';

/** The mock-up's chart colours: income and assets, spending and debts, net. */
export const C = { in: 'var(--now)', out: 'var(--plan)', net: 'var(--ink)' } as const;
/** Balance over time: one colour per open account, by its place in the side panel (contrast 3:1 on white, CVD-separated). */
export const ACCOUNT_COLOURS = ['#1f6fcc', '#c4561c', '#0f8a78', '#9a6a00', '#c2457d', '#2e7d32', '#6247b5', '#c23b3b'];

export const DAY_MS = 86_400_000;
export const dayOf = (iso: IsoDate) => { const [y = 1970, m = 1, d = 1] = iso.split('-').map(Number); return Date.UTC(y, m - 1, d) / DAY_MS; };

/** The value a stepped line holds on a date: its last point on or before it (its first before any). A lookup, never a sum. */
export function valueOn(points: readonly BalancePoint[], iso: IsoDate): number {
  let v = points[0]?.cents ?? 0;
  for (const p of points) { if (p.date > iso) break; v = p.cents; }
  return v;
}
/** The date among `dates` (sorted) nearest to `day`, an earlier one winning a tie: where the hover line snaps. */
export function nearestDate(dates: readonly IsoDate[], day: number): IsoDate | undefined {
  let best: IsoDate | undefined, gap = Infinity;
  for (const d of dates) { const g = Math.abs(dayOf(d) - day); if (g < gap) { best = d; gap = g; } }
  return best;
}

