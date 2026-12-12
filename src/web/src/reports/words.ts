// Words for the reports' figures and columns (docs/SPEC.md 4.28). Formatting only: every figure, date, total, share and average
// comes from the server's answer, and nothing here works one out.
import type { IsoDate, ReportMonth, ReportTab } from '../api/types';
import { longDate, monthName, monthShortYear, shortDate, shortDateYear } from '../dates';
import { formatMoney } from '../money';
import { pctOne, wholeMoney } from '../loanSimulator/words';

export { axisMoney, wholeMoney } from '../loanSimulator/words';

export const TAB_LABEL: Record<ReportTab, string> = {
  'profit-loss': 'Profit and loss', 'net-worth': 'Net worth', spending: 'Spending', balances: 'Balance over time',
};
export const RANGE_OPTIONS: readonly [string, string][] = [
  ['this-month', 'This month'], ['last-month', 'Last month'], ['last-3-months', 'Last 3 months'], ['last-6-months', 'Last 6 months'],
  ['last-12-months', 'Last 12 months'], ['this-year', 'This year'], ['last-year', 'Last year'], ['this-fy', 'This financial year'],
  ['last-fy', 'Last financial year'], ['all', 'All dates'], ['custom', 'Custom'],
];
/** The server's default range (ReportQuery.DefaultRange), shown when the address names none. */
export const DEFAULT_RANGE = 'last-12-months';

export const REPORT_TEXT = {
  nothing: 'Nothing in this range.',
  chooseAccount: 'Choose an account.',
  cut: 'All shows the last 10 years.',
  manyLines: (n: number) => `Showing the total of ${n} accounts. Choose 8 or fewer to see each one.`,
  noWholeMonths: 'No whole months in this range',
} as const;

/** The exact figure, for a cell's title: "−$1,234.56". */
export const exact = (cents: number) => formatMoney(cents);
/** A share in basis points to one decimal place: "44.9%". */
export const shareText = (bp: number) => pctOne(bp);
/** "Net worth $611,389" and "up $126,689 since 31 December 2025" (the date is the opening's). */
export function changeText(changeCents: number, openingDate: IsoDate): string {
  const since = `since ${longDate(openingDate)}`;
  if (changeCents === 0) return `no change ${since}`;
  return `${changeCents > 0 ? 'up' : 'down'} ${wholeMoney(Math.abs(changeCents))} ${since}`;
}

const day = (iso: IsoDate) => String(Number(iso.slice(8, 10)));
const monthDate = (m: string) => `${m}-01`;

/** A column's heading: "Jan", with its year on January and on the first column. */
export function columnLabel(month: string, i: number): { label: string; year: string } {
  const label = monthShortYear(monthDate(month)).slice(0, 3);
  return { label, year: i === 0 || month.endsWith('-01') ? month.slice(0, 4) : '' };
}

/**
 * The part of a month a partial column covers, from the range the server answered: only the first and last columns can be
 * partial, so the first starts on `from` and the last ends on `to`. Short ("1 to 10", "from 15", "to 10") for the table.
 */
export function partText(i: number, count: number, from: IsoDate, to: IsoDate): string {
  const first = i === 0, last = i === count - 1;
  if (first && last) return `${day(from)} to ${day(to)}`;
  return first ? `from ${day(from)}` : `to ${day(to)}`;
}

/** A column's full title, for a tip and the CSV: "January 2026", or the part a partial one covers ("To 10 Dec 2026"). */
export function columnTitle(m: ReportMonth, i: number, count: number, from: IsoDate, to: IsoDate): string {
  if (m.whole) return `${monthName(m.month)} ${m.month.slice(0, 4)}`;
  const first = i === 0, last = i === count - 1;
  if (first && last) return `${shortDate(from)} to ${shortDateYear(to)}`;
  return first ? `From ${shortDateYear(from)}` : `To ${shortDateYear(to)}`;
}

/** "December 2026" */
export const monthWords = (month: string) => `${monthName(month)} ${month.slice(0, 4)}`;
