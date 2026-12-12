// Download CSV (docs/SPEC.md 4.28, Profit and loss): the table as it stands, every row expanded, built in the browser from the
// server's answer. It writes figures out and adds nothing up.
import type { Cents, ProfitLossReport, ReportFigures } from '../api/types';
import { columnTitle } from './words';

/** A cell: text (a name or a heading), or a figure in cents (null writes an empty cell). */
export type CsvCell = string | { cents: Cents | null };

/** A spreadsheet reads a cell beginning with one of these as a formula: such a name is written with an apostrophe first. */
const FORMULA_START = /^[=+\-@\t\r]/;

/** Cents as digits only: a leading minus and a decimal point, no symbol or separator ("-1234.56"). */
function figure(cents: Cents | null): string {
  if (cents === null) return '';
  const abs = Math.abs(cents);
  return `${cents < 0 ? '-' : ''}${Math.floor(abs / 100)}.${String(abs % 100).padStart(2, '0')}`;
}

/**
 * The one CSV writer: every cell quoted (RFC 4180, a quote doubled), a text cell beginning with =, +, -, @, a tab or a carriage
 * return neutralised with a leading apostrophe, lines ending CRLF.
 */
export function toCsv(rows: readonly (readonly CsvCell[])[]): string {
  const cell = (c: CsvCell) => {
    const text = typeof c === 'string' ? (FORMULA_START.test(c) ? `'${c}` : c) : figure(c.cents);
    return `"${text.replace(/"/g, '""')}"`;
  };
  return rows.map((r) => r.map(cell).join(',')).join('\r\n') + '\r\n';
}

/** Profit and loss as CSV: a row per payee, group, category and line item, the total rows and Net, as the answer has them. */
export function profitLossCsv(r: ProfitLossReport): string {
  const n = r.months.length;
  const head: CsvCell[] = ['Section', 'Payee or group', 'Category', 'Line item', ...r.months.map((m, i) => columnTitle(m, i, n, r.from, r.to)), 'Total', 'Average (whole months)'];
  const rows: CsvCell[][] = [head];
  const add = (names: [string, string, string, string], f: ReportFigures) =>
    rows.push([...names, ...f.months.map((cents) => ({ cents })), { cents: f.totalCents }, { cents: f.averageCents }]);
  for (const row of r.income.rows) add(['Income', row.name, '', ''], row);
  add(['Total income', '', '', ''], r.income);
  for (const g of r.spending.groups) {
    add(['Spending', g.name, '', ''], g);
    for (const c of g.categories) {
      add(['Spending', g.name, c.name, ''], c);
      for (const it of c.items ?? []) add(['Spending', g.name, c.name, it.name], it);
    }
  }
  if (r.spending.uncategorised) add(['Spending', 'Uncategorised', '', ''], r.spending.uncategorised);
  add(['Total spending', '', '', ''], r.spending);
  add(['Net', '', '', ''], r.net);
  return toCsv(rows);
}
