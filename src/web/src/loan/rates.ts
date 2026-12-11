import type { IsoDate, LoanRate, LoanTerms } from '../api/types';
import { LOAN_FREQUENCY_LABEL } from '../labels';
import { parseIso, shortDateYear } from '../dates';
import { centsToEntry, formatMoney } from '../money';

/** "5.50%": basis points read like cents. */
export const rateText = (basisPoints: number): string => `${centsToEntry(basisPoints)}%`;

/** A loan's details in a line, what is missing left out: "5.50% a year · $3,200.00 monthly · next 21 Dec 2026" (SPEC 4.25). */
export function loanLine(loan: LoanTerms | null): string {
  if (!loan) return 'No loan details yet';
  return [
    loan.rateBasisPoints !== null && `${rateText(loan.rateBasisPoints)} a year`,
    `${formatMoney(loan.repaymentCents)} ${LOAN_FREQUENCY_LABEL[loan.frequency].toLowerCase()}`,
    loan.nextDue && `next ${shortDateYear(loan.nextDue)}`,
  ].filter(Boolean).join(' · ');
}

/** The rate chart's frame, in the mock-up's units. */
export const FRAME = { W: 480, H: 190, L: 40, R: 14, T: 22, B: 24 };

/**
 * Where to draw a loan's rates (oldest first, at least one): one line, stepped, since a rate holds until the next one starts,
 * from the first to today, or to the last when that starts later (mockups/loan-details.html). `now` is the rate in force, with
 * its `mark`; both are null while no rate has started.
 */
export function rateChart(rates: readonly LoanRate[], today: IsoDate) {
  const { W, H, L, R, T, B } = FRAME;
  const at = (d: IsoDate) => parseIso(d).getTime();
  const first = rates[0], last = rates[rates.length - 1];
  if (!first || !last) throw new Error('A chart needs a rate.');
  const end = last.fromDate > today ? last.fromDate : today;
  const z = at(end);
  // A single rate starting today still draws a flat line.
  const a = first.fromDate === end ? z - 86_400_000 : at(first.fromDate);
  const all = rates.map((r) => r.rateBasisPoints);
  const low = Math.min(...all), high = Math.max(...all);
  // Grid lines every half per cent, or further apart when the rates are.
  const step = [50, 100, 200, 500, 1000].find((s) => high - low <= s * 5) ?? 2500;
  const lo = Math.max(0, Math.floor((low - 1) / step) * step), hi = Math.ceil((high + 1) / step) * step;
  const xAt = (ms: number) => L + (Math.min(Math.max(ms, a), z) - a) / (z - a) * (W - L - R);
  const x = (d: IsoDate) => xAt(at(d));
  const y = (r: number) => T + (hi - r) / (hi - lo) * (H - T - B);
  const n = (v: number) => v.toFixed(1);
  const path = rates.map((r, i) => (i ? `H${n(x(r.fromDate))}V${n(y(r.rateBasisPoints))}` : `M${n(xAt(a))} ${n(y(r.rateBasisPoints))}`)).join('') + `H${n(xAt(z))}`;
  const grid = Array.from({ length: Math.round((hi - lo) / step) + 1 }, (_, i) => lo + i * step).map((r) => ({ y: y(r), label: `${centsToEntry(r).slice(0, -1)}%` }));
  const from = new Date(a).getFullYear(), to = parseIso(end).getFullYear();
  const every = Math.max(1, Math.ceil((to - from) / 10));
  const years = Array.from({ length: to - from }, (_, i) => from + 1 + i).filter((_, i) => i % every === 0).map((year) => ({ x: x(`${year}-01-01`), label: String(year) }));
  /** The rate on the day a fraction of the way along the chart. */
  const rateAt = (fraction: number) => [...rates].reverse().find((r) => at(r.fromDate) <= a + fraction * (z - a)) ?? first;
  const now = [...rates].reverse().find((r) => r.fromDate <= today) ?? null;
  return { path, grid, years, rateAt, first, start: { x: xAt(a), y: y(first.rateBasisPoints) }, now, mark: now && { x: x(today), y: y(now.rateBasisPoints) } };
}
