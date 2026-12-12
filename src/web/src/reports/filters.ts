// The reports' filters (docs/SPEC.md 4.28, "The filters"): they live in the address under the API's own names, so a report
// can be bookmarked and Back works. The page passes them to the server as they are; it works out no date and no default.
import type { IsoDate, ReportFilters, ReportTab } from '../api/types';

/** The filters every tab shares; `by` and `focus` belong to Spending. */
const SHARED = ['range', 'from', 'to', 'accounts'] as const;
const ORDER = [...SHARED, 'by', 'focus'] as const;

/** The filters in an address's query, for one tab: a filter left out stays undefined, `accounts=` stays ''. */
export function filtersOf(tab: ReportTab, search: string): ReportFilters {
  const q = new URLSearchParams(search);
  const f: ReportFilters = {};
  for (const name of tab === 'spending' ? ORDER : SHARED) {
    const v = q.get(name);
    if (v !== null) f[name] = v;
  }
  return f;
}

/** The query for the filters, in one order, with commas left as they are (an account list reads as written). */
export function searchOf(f: ReportFilters): string {
  const parts = ORDER.flatMap((name) => {
    const v = f[name];
    return v === undefined ? [] : [`${name}=${encodeURIComponent(v).replace(/%2C/g, ',')}`];
  });
  return parts.length ? `?${parts.join('&')}` : '';
}

const without = (f: ReportFilters, ...names: (keyof ReportFilters)[]): ReportFilters =>
  Object.fromEntries(Object.entries(f).filter(([k]) => !names.includes(k as keyof ReportFilters))) as ReportFilters;

/** A tab change keeps the filters both tabs share; Spending's own stay behind when leaving it. */
export const forTab = (f: ReportFilters, tab: ReportTab): ReportFilters => (tab === 'spending' ? { ...f } : without(f, 'by', 'focus'));

/** A range word; custom starts from the dates the server answered for the report on screen. Any change drops the focus. */
export function withRange(f: ReportFilters, range: string, shown: { from: IsoDate; to: IsoDate } | null): ReportFilters {
  const rest = without(f, 'range', 'from', 'to', 'focus');
  if (range !== 'custom') return { range, ...rest };
  return { range, ...(shown ? { from: shown.from, to: shown.to } : { from: f.from ?? '', to: f.to ?? '' }), ...rest };
}

export const withDate = (f: ReportFilters, which: 'from' | 'to', value: string): ReportFilters => ({ ...without(f, 'focus'), [which]: value });

/** The accounts chosen, in the order given (the side panel's); none is `accounts=`. */
export const withAccounts = (f: ReportFilters, ids: readonly string[]): ReportFilters => ({ ...without(f, 'focus', 'accounts'), accounts: ids.join(',') });

/** By category (the default, so left out) or by payee; the focus names an item of the other kind, so it goes. */
export const withBy = (f: ReportFilters, by: 'category' | 'payee'): ReportFilters => {
  const rest = without(f, 'by', 'focus');
  return by === 'payee' ? { ...rest, by } : rest;
};

/** Chooses an item to see month by month; choosing the one shown, or none, puts it away. */
export const withFocus = (f: ReportFilters, key: string | null): ReportFilters =>
  key === null || f.focus === key ? without(f, 'focus') : { ...f, focus: key };
