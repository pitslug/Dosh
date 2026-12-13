// Growth a year (docs/SPEC.md 4.29), ported line for line from the engine's `Budgeting.Engine.Growth` so the invented server
// answers a history as the real one does. Integers only: BigInt where the engine uses 128 bits, never floating point. A value
// compounds on each anniversary of its first date (rounded to the cent half away from zero) and rises in a straight line
// between them; growth a year is the whole basis points from -10,000 to 1,000,000 whose grown value comes nearest the later
// one, of rates equally near the one nearest zero, found by bisection. Pinned against the engine's own tests (growth.test.ts).
import type { IsoDate } from '../types';

const DAY_DIVISOR = 3_650_000n;
export const LOWEST_BP = -10_000;
export const HIGHEST_BP = 1_000_000;

const dayNumber = (iso: IsoDate) => { const [y = 1970, m = 1, d = 1] = iso.split('-').map(Number); return Date.UTC(y, m - 1, d) / 86_400_000; };

/** The date `months` months after `iso`, the day held to the month's last (DateOnly.AddMonths). */
export function addMonthsIso(iso: IsoDate, months: number): IsoDate {
  const [y = 1970, m = 1, d = 1] = iso.split('-').map(Number);
  const t = m - 1 + months, Y = y + Math.floor(t / 12), M = ((t % 12) + 12) % 12;
  const last = new Date(Date.UTC(Y, M + 1, 0)).getUTCDate();
  return `${String(Y).padStart(4, '0')}-${String(M + 1).padStart(2, '0')}-${String(Math.min(d, last)).padStart(2, '0')}`;
}
/** The nth anniversary (the 0th is the date itself): 29 February's falls on 28 February in other years. */
const anniversaryOf = (from: IsoDate, n: number) => addMonthsIso(from, 12 * n);

/** Divides by a positive denominator, rounding half away from zero. */
function roundDiv(numerator: bigint, denominator: bigint): bigint {
  const q = numerator / denominator, r = numerator % denominator;
  return (r < 0n ? -r : r) * 2n >= denominator ? q + (numerator < 0n ? -1n : 1n) : q;
}
const anniversaryCore = (base: bigint, g: number) => roundDiv(base * BigInt(10_000 + g), 10_000n);
const betweenCore = (base: bigint, g: number, days: number) => base + roundDiv(base * BigInt(g) * BigInt(days), DAY_DIVISOR);

/** The rule itself; with a cap, the value is held there once it passes it. */
function grow(fromCents: number, g: number, fromDate: IsoDate, day: IsoDate, cap: bigint | null): bigint {
  let value = BigInt(fromCents), last = fromDate;
  for (let n = 1; ; n++) {
    const next = anniversaryOf(fromDate, n);
    if (next > day) break;
    value = anniversaryCore(value, g);
    last = next;
    if (cap !== null && value > cap) return cap;
  }
  value = betweenCore(value, g, dayNumber(day) - dayNumber(last));
  return cap !== null && value > cap ? cap : value;
}

/** `fromCents` on `fromDate` grown at `growthBp` a year to `day` (on or after it), as the simulator grows a property. */
export function valueAt(fromCents: number, growthBp: number, fromDate: IsoDate, day: IsoDate): number {
  if (day < fromDate) throw new RangeError('The day is before the first date.');
  return Number(grow(fromCents, growthBp, fromDate, day, null));
}

function firstReaching(value: bigint, lo: number, hi: number, at: (g: number) => bigint): number {
  while (lo < hi) {
    const mid = lo + Math.floor((hi - lo) / 2);
    if (at(mid) >= value) hi = mid; else lo = mid + 1;
  }
  return lo;
}
function lastWith(value: bigint, lo: number, hi: number, at: (g: number) => bigint): number {
  while (lo < hi) {
    const mid = lo + Math.floor((hi - lo + 1) / 2);
    if (at(mid) <= value) lo = mid; else hi = mid - 1;
  }
  return lo;
}

/**
 * Growth a year (Growth.AnnualRateBp): null when the later date is not after the earlier, when the first value is 0 or less,
 * when the later one is below 0, or when no rate up to 1,000,000 reaches it (too fast to say).
 */
export function annualRateBp(fromCents: number, toCents: number, fromDate: IsoDate, toDate: IsoDate): number | null {
  if (toDate <= fromDate || fromCents <= 0 || toCents < 0) return null;
  const to = BigInt(toCents);
  const cap = 2n * BigInt(Math.max(fromCents, toCents)) + 1n;
  const at = (g: number) => grow(fromCents, g, fromDate, toDate, cap);
  if (at(HIGHEST_BP) < to) return null;
  const lo = firstReaching(to, LOWEST_BP, HIGHEST_BP, at);
  const above = at(lo);
  let first = lo, last = lastWith(above, lo, HIGHEST_BP, at);
  if (lo > LOWEST_BP) {
    const below = at(lo - 1);
    const shortBy = to - below, overBy = above - to;
    if (shortBy <= overBy) first = firstReaching(below, LOWEST_BP, lo - 1, at);
    if (shortBy < overBy) last = lo - 1;
  }
  // Math.Clamp(0, first, last): zero held within [first, last].
  return Math.min(Math.max(0, first), last);
}
