// The reports (docs/SPEC.md 4.28) as the invented server answers them. Each answer is the server's own, recorded by the API's
// ReportFixtureTests for a budget built with the household seed's accounts, categories and names on the fixtures' day: one per
// tab, Spending by payee, Spending focused on Groceries, and that focus in June 2026. The filters are echoed (custom dates, the
// accounts asked for) but change no figure: another month answers the focus over the whole range, as the server answers a month
// that is not a column; the server's first refusals are given in its words.
import { ApiError } from '../api';
import type { ReportAnswers, ReportFilters, ReportTab, SpendingReport } from '../types';
import profitLoss from './reports.profitLoss.json';
import netWorth from './reports.netWorth.json';
import spending from './reports.spending.json';
import spendingByPayee from './reports.spendingByPayee.json';
import spendingFocus from './reports.spendingFocus.json';
import spendingFocusMonth from './reports.spendingFocusMonth.json';
import balances from './reports.balances.json';

/** TransactionQueries.BadQueryCode. */
export const BAD_QUERY = 'bad_query';
/** ReportQuery's words, copied exactly. */
export const REPORT_WORDS = {
  range: 'range must be this-month, last-month, last-3-months, last-6-months, last-12-months, this-year, last-year, this-fy, last-fy, all or custom.',
  customNeedsBoth: 'A custom range needs both from and to.',
  datesOnlyWithCustom: 'Dates need the Custom range.',
  startAfterEnd: 'The start date must be on or before the end date.',
  tooFarApart: 'Choose dates no more than 10 years apart.',
  by: 'by must be category or payee.',
  month: 'month must be a month, as yyyy-MM.',
  accounts: 'accounts must be a comma-separated list of account ids.',
} as const;
/** ReportQuery.Text's words for a filter given more than once. */
export const givenOnce = (name: string) => `${name} must be given once.`;
/** TransactionQueries.ParseDate's words. */
export const dateWords = (name: 'from' | 'to') => `${name} must be a date written yyyy-MM-dd.`;
/** ReportQuery.Accounts' words for an id that is not an account of the budget. */
export const noAccountWords = (id: string) => `There is no account with id ${id}.`;

const RANGES = ['this-month', 'last-month', 'last-3-months', 'last-6-months', 'last-12-months', 'this-year', 'last-year', 'this-fy', 'last-fy', 'all', 'custom'];
const bad = (words: string) => new ApiError(400, words, null, BAD_QUERY);

function validDate(text: string): boolean {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(text)) return false;
  const [y = 0, m = 0, d = 0] = text.split('-').map(Number);
  const t = new Date(Date.UTC(y, m - 1, d));
  return t.getUTCFullYear() === y && t.getUTCMonth() === m - 1 && t.getUTCDate() === d;
}
/** ReportQuery.Month: yyyy-MM, a real month (year 0001 to 9999). */
function validMonth(text: string): boolean {
  if (!/^\d{4}-\d{2}$/.test(text)) return false;
  const y = Number(text.slice(0, 4)), m = Number(text.slice(5));
  return y >= 1 && m >= 1 && m <= 12;
}
/** ReportQuery.EarliestFrom: the same day 10 years before (29 February falls back to the 28th). */
function earliestFrom(to: string): string {
  const y = Number(to.slice(0, 4)) - 10, md = to.slice(5);
  const leap = (y % 4 === 0 && y % 100 !== 0) || y % 400 === 0;
  return `${String(y).padStart(4, '0')}-${md === '02-29' && !leap ? '02-28' : md}`;
}

/** The reports of one budget: `accountIds` are its accounts in the side panel's order, for judging an `accounts` filter. */
export function fixtureReports(accountIds: () => string[]) {
  /** A filter's text, as ReportQuery.Text reads it: a filter given more than once is refused. */
  const text = (f: ReportFilters, name: keyof ReportFilters): string | undefined => {
    const v = f[name];
    if (Array.isArray(v)) throw bad(givenOnce(name));
    return v;
  };

  function refuse(tab: ReportTab, f: ReportFilters) {
    if (tab === 'spending') {
      const by = text(f, 'by');
      if (by !== undefined && by !== '' && by !== 'category' && by !== 'payee') throw bad(REPORT_WORDS.by);
      text(f, 'focus');
      const month = text(f, 'month');
      if (month !== undefined && !validMonth(month)) throw bad(REPORT_WORDS.month);
    }
    const range = text(f, 'range') || 'last-12-months';
    if (!RANGES.includes(range)) throw bad(REPORT_WORDS.range);
    const from = text(f, 'from'), to = text(f, 'to');
    const hasFrom = !!from?.trim(), hasTo = !!to?.trim();
    if (range !== 'custom') {
      if (hasFrom || hasTo) throw bad(REPORT_WORDS.datesOnlyWithCustom);
      return;
    }
    if (!hasFrom || !hasTo) throw bad(REPORT_WORDS.customNeedsBoth);
    if (!validDate(from ?? '')) throw bad(dateWords('from'));
    if (!validDate(to ?? '')) throw bad(dateWords('to'));
    if ((from ?? '') > (to ?? '')) throw bad(REPORT_WORDS.startAfterEnd);
    if ((from ?? '') < earliestFrom(to ?? '')) throw bad(REPORT_WORDS.tooFarApart);
  }

  function chosen(f: ReportFilters, recorded: string[]): string[] {
    if (f.accounts === undefined) return recorded;
    if (Array.isArray(f.accounts)) throw bad(givenOnce('accounts'));
    if (f.accounts === '') return [];
    const all = accountIds(), asked = f.accounts.split(',');
    // The server reads each part as an id; an empty part is not one. (The fixtures' ids are words, not GUIDs.)
    if (asked.some((id) => id.trim() === '')) throw bad(REPORT_WORDS.accounts);
    for (const id of asked) if (!all.includes(id)) throw bad(noAccountWords(id));
    return all.filter((id) => asked.includes(id));
  }

  function recordedFor(tab: ReportTab, f: ReportFilters): ReportAnswers[ReportTab] {
    if (tab === 'profit-loss') return profitLoss as ReportAnswers['profit-loss'];
    if (tab === 'net-worth') return netWorth as ReportAnswers['net-worth'];
    if (tab === 'balances') return balances as ReportAnswers['balances'];
    if (f.by === 'payee') return spendingByPayee as SpendingReport;
    // Only the recorded focus answers a focus; any other key names nothing recorded, so it answers none.
    const focused = spendingFocus as SpendingReport;
    const inMonth = spendingFocusMonth as SpendingReport;
    if (f.focus !== focused.focus?.key) return spending as SpendingReport;
    return f.month === inMonth.focus?.transactions.month ? inMonth : focused;
  }

  return {
    getReport<T extends ReportTab>(tab: T, f: ReportFilters): ReportAnswers[T] {
      refuse(tab, f);
      const recorded = structuredClone(recordedFor(tab, f));
      const custom = f.range === 'custom' ? { from: text(f, 'from') ?? recorded.from, to: text(f, 'to') ?? recorded.to } : {};
      return { ...recorded, ...custom, accountIds: chosen(f, recorded.accountIds) } as ReportAnswers[T];
    },
  };
}
