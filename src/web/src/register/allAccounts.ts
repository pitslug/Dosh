// All accounts (owner, 2 December 2026; mockups/all-accounts.html): its filters, kept in the page's address so a reload
// or Back keeps them, and read into the list query. Ids and the server's words only, and the search as typed. Pure.
import type { AllAccountsQuery, BulkFilter, IsoDate } from '../api/types';
import { toIso } from '../dates';

/**
 * `category`: a category id, `none` or `income`, or '' for any. `attention`: only rows needing the person (the banner's
 * Show only these). `hideTransfers`: every transfer leg left out (owner, 2 December 2026).
 */
export interface AllAccountsFilters {
  category: string; payeeId: string; accountId: string; from: IsoDate | ''; to: IsoDate | ''; search: string; attention: boolean; hideTransfers: boolean;
}

export const NO_FILTERS: AllAccountsFilters = { category: '', payeeId: '', accountId: '', from: '', to: '', search: '', attention: false, hideTransfers: false };

const TEXT_KEYS = ['category', 'payeeId', 'accountId', 'from', 'to', 'search'] as const;

/** The filters an address holds, by the API's own names; anything else in it is ignored. */
export function readFilters(params: URLSearchParams): AllAccountsFilters {
  const f = { ...NO_FILTERS };
  for (const k of TEXT_KEYS) f[k] = params.get(k) ?? '';
  f.attention = params.get('attention') === 'true';
  f.hideTransfers = params.get('transfers') === 'hide';
  return f;
}

/** The address's query for the filters: only those set, in a fixed order. */
export function filterParams(f: AllAccountsFilters): URLSearchParams {
  const p = new URLSearchParams();
  for (const k of TEXT_KEYS) if (f[k]) p.set(k, f[k]);
  if (f.attention) p.set('attention', 'true');
  if (f.hideTransfers) p.set('transfers', 'hide');
  return p;
}

export const filtersOn = (f: AllAccountsFilters): boolean => filterParams(f).toString() !== '';

/** How many rows the list asks for first, and how many more each time it nears its end. */
export const ROWS_STEP = 100;
/** The most it asks for: the server's own limit (SPEC 4.4). Past it the page says to filter. */
export const MAX_ROWS = 5000;
/** The next row count as the list nears its end, never past `MAX_ROWS`. */
export const grownCount = (count: number): number => Math.min(MAX_ROWS, count + ROWS_STEP);

/**
 * The list's one read (owner, 2 December 2026): the filters as the server names them, the search trimmed, and the first
 * `count` rows. There are no pages: the list grows by asking for more rows from the start, so a write refreshes one read.
 */
export function listQuery(f: AllAccountsFilters, count: number): AllAccountsQuery {
  const q: AllAccountsQuery = {};
  if (f.category) q.category = f.category;
  if (f.payeeId) q.payeeId = f.payeeId;
  if (f.accountId) q.accountId = f.accountId;
  if (f.from) q.from = f.from;
  if (f.to) q.to = f.to;
  const search = f.search.trim();
  if (search) q.search = search;
  if (f.attention) q.attention = true;
  if (f.hideTransfers) q.transfers = 'hide';
  q.offset = 0;
  q.limit = count;
  return q;
}

/**
 * The bulk endpoint's filter (SPEC 4.4) for the list read on screen: its filters in the read's own words, without paging,
 * so the server matches exactly the rows that read counted.
 */
export function bulkFilter(q: AllAccountsQuery): BulkFilter {
  const f: BulkFilter = {};
  if (q.category) f.category = q.category;
  if (q.payeeId) f.payeeId = q.payeeId;
  if (q.accountId) f.accountId = q.accountId;
  if (q.from) f.from = q.from;
  if (q.to) f.to = q.to;
  if (q.search) f.search = q.search;
  if (q.attention) f.attention = 'true';
  if (q.transfers) f.transfers = q.transfers;
  return f;
}

export type QuickRange = 'month' | 'lastmonth' | 'year' | 'all';
export const QUICK_RANGES: readonly (readonly [QuickRange, string])[] = [['month', 'This month'], ['lastmonth', 'Last month'], ['year', 'This year'], ['all', 'All']];

/** The dates a quick range sets, from today; All clears both. */
export function quickRange(r: QuickRange, today: Date): { from: IsoDate | ''; to: IsoDate | '' } {
  const y = today.getFullYear(), m = today.getMonth();
  if (r === 'month') return { from: toIso(new Date(y, m, 1)), to: toIso(new Date(y, m + 1, 0)) };
  if (r === 'lastmonth') return { from: toIso(new Date(y, m - 1, 1)), to: toIso(new Date(y, m, 0)) };
  if (r === 'year') return { from: toIso(new Date(y, 0, 1)), to: toIso(new Date(y, 11, 31)) };
  return { from: '', to: '' };
}

/** The quick range the filter's dates are, or null for any other dates. */
export function rangeOf(f: Pick<AllAccountsFilters, 'from' | 'to'>, today: Date): QuickRange | null {
  return QUICK_RANGES.map(([r]) => r).find((r) => { const q = quickRange(r, today); return q.from === f.from && q.to === f.to; }) ?? null;
}
