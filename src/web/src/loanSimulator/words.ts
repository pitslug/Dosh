// Words for the figures a run answers (docs/SPEC.md 4.27). Formatting only: every figure, date, duration and difference
// comes from the server, and nothing here works one out. The page compares cents only to choose words (more or less,
// above or below the minimum), never to make a figure it shows.
import type { SimDuration, SimFrequency, SimIgnored, IsoDate } from '../api/types';
import { monthShortYear, shortDateYear } from '../dates';
import { formatMoney } from '../money';

export const PERIOD: Record<SimFrequency, string> = { weekly: 'week', fortnightly: 'fortnight', monthly: 'month' };

/** "15 years 7 months", "1 year", "0 months", as the mock-up words a duration. */
export function durationText(d: SimDuration): string {
  const y = d.years ? `${d.years} ${d.years === 1 ? 'year' : 'years'}` : '';
  const m = d.months || !d.years ? `${d.months} ${d.months === 1 ? 'month' : 'months'}` : '';
  return [y, m].filter(Boolean).join(' ');
}
export const isZero = (d: SimDuration) => d.years === 0 && d.months === 0;

/** "Jul 2042" */
export const monthText = (iso: IsoDate) => monthShortYear(iso);
/** "17 Jul 2042" */
export const dateText = (iso: IsoDate) => shortDateYear(iso);

/** Cents to the nearest dollar, as the mock-up's figures show them: "$219,527". Rounded half away from zero, in integers. */
export function wholeMoney(cents: number): string {
  const rest = cents % 100;
  const dollars = (cents - rest) / 100 + (Math.abs(rest) >= 50 ? Math.sign(cents) : 0);
  return formatMoney(dollars * 100, true);
}
/** "+$92,183" or "−$1,200": a signed difference the server gave. */
export const signedWholeMoney = (cents: number) => (cents >= 0 ? '+' : '') + wholeMoney(cents);

/** Basis points as a rate: "6.10%". */
export function rateText(bp: number): string {
  const abs = Math.abs(bp);
  return `${bp < 0 ? '−' : ''}${Math.floor(abs / 100)}.${String(abs % 100).padStart(2, '0')}%`;
}
/** Basis points to one decimal place: 2525 is "25.3%" (half away from zero, in integers). */
export function pctOne(bp: number): string {
  const abs = Math.abs(bp), tenths = Math.floor(abs / 10) + (abs % 10 >= 5 ? 1 : 0);
  return `${bp < 0 ? '−' : ''}${Math.floor(tenths / 10)}.${tenths % 10}%`;
}
/** Basis points with no trailing zeros: "4%", "32.5%", "5.25%". */
export function growthText(bp: number): string {
  const abs = Math.abs(bp), frac = abs % 100;
  const tail = frac === 0 ? '' : '.' + String(frac).padStart(2, '0').replace(/0$/, '');
  return `${bp < 0 ? '−' : ''}${Math.floor(abs / 100)}${tail}%`;
}

const IGNORED_KIND: Record<SimIgnored['kind'], string> = { lumpSum: 'a lump sum', redraw: 'a redraw', rateChange: 'a rate change' };
/** "Left out, dated on or before the start: a lump sum on 15 Jul 2026." The engine leaves out an entry dated on the start too. */
export function ignoredText(list: readonly SimIgnored[]): string {
  const items = list.map((x) => `${IGNORED_KIND[x.kind] ?? 'an entry'} on ${dateText(x.date)}`);
  const joined = items.length > 1 ? `${items.slice(0, -1).join(', ')} and ${items[items.length - 1]}` : items[0] ?? '';
  return `Left out, dated on or before the start: ${joined}.`;
}

const axisDollars = new Intl.NumberFormat('en-AU', { maximumFractionDigits: 0 });
/**
 * Chart axis money at the axis's own resolution, so no two ticks share a label and each label is its tick: "$1.2k" on a $200
 * step, "$650k" on a $100k step, "$1.1m", "$800", "$0.50" on a step under a dollar. A minus sign for a figure below zero.
 */
export function axisMoney(cents: number, stepCents: number): string {
  const sign = cents < 0 ? '−' : '', abs = Math.abs(cents), step = Math.max(1, Math.abs(stepCents));
  const dollars = abs / 100, stepDollars = step / 100;
  if (stepDollars < 1) {
    const c = Math.round(abs);
    return `${sign}$${axisDollars.format(Math.floor(c / 100))}.${String(c % 100).padStart(2, '0')}`;
  }
  const unit = dollars >= 1e6 && stepDollars >= 1e5 ? 1e6 : dollars >= 1e3 && stepDollars >= 100 ? 1e3 : 1;
  if (unit === 1) return `${sign}$${axisDollars.format(Math.round(dollars))}`;
  const decimals = Math.max(0, -Math.floor(Math.log10(stepDollars / unit) + 1e-9));
  const text = (Math.round((dollars / unit) * 10 ** decimals) / 10 ** decimals).toFixed(decimals);
  const shown = decimals > 0 ? text.replace(/\.?0+$/, '') : text;
  return `${sign}$${shown}${unit === 1e6 ? 'm' : 'k'}`;
}
