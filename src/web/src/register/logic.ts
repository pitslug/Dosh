// Pure account-register rules (brief 5.2).
import type { Transaction } from '../api/types';
import { L } from '../labels';

/** On the to-do banner: the server says it waits for approval or a category. */
export const isTodo = (t: Transaction): boolean => t.needsAttention;

export type TickCheck = 'ok' | 'reconciled' | 'needsCategory';

/** Whether a row's tick can be toggled. A transaction cannot be ticked without a category. */
export function tickCheck(t: Transaction): TickCheck {
  if (t.state === 'reconciled') return 'reconciled';
  if (t.state === 'uncleared' && t.needsCategory) return 'needsCategory';
  return 'ok';
}

/** Ids from `anchor` to `target` inclusive in display order, for shift-click selection. */
export function rangeBetween(ids: string[], anchor: string, target: string): string[] {
  const a = ids.indexOf(anchor), b = ids.indexOf(target);
  if (a < 0 || b < 0) return [target];
  return ids.slice(Math.min(a, b), Math.max(a, b) + 1);
}

/** The category column's text for a row. A transfer shows its category or income when this leg carries one (SPEC 2.4). */
export function categoryText(t: Transaction): string {
  if (t.transferAccountId) return t.categoryName ?? (t.isIncome ? L.unallocated : L.transfer);
  if (t.splits.length) return L.split;
  if (t.categoryName) return t.categoryName;
  if (t.isIncome || t.isStartingBalance) return L.unallocated;
  return '';
}

/** The payee column's text for a row. Transfers name the other account when they have no payee. */
export function payeeText(t: Transaction, accountName: (id: string) => string | undefined): string {
  if (t.payeeName) return t.payeeName;
  if (t.transferAccountId) {
    const other = accountName(t.transferAccountId) ?? 'another account';
    return t.amountCents < 0 ? `Transfer to ${other}` : `Transfer from ${other}`;
  }
  if (t.isStartingBalance) return L.startingBalance;
  return '';
}

export function matchesSearch(t: Transaction, query: string, accountName: (id: string) => string | undefined): boolean {
  if (!query) return true;
  return `${payeeText(t, accountName)} ${categoryText(t)}`.toLowerCase().includes(query.toLowerCase());
}

const rank = (t: Pick<Transaction, 'state'>) => (t.state === 'uncleared' ? 1 : 0);

/**
 * The default register order (brief 5.2), as the API returns it: uncleared
 * above everything settled, newest first within each, with the running total
 * following that order from the bottom up. Split children are not rows here.
 */
export function orderRegister(rows: Omit<Transaction, 'runningBalanceCents'>[]): Transaction[] {
  let running = 0;
  return rows
    .map((t, i) => ({ t, i }))
    .sort((a, b) => rank(a.t) - rank(b.t) || a.t.date.localeCompare(b.t.date) || a.i - b.i)
    .map(({ t }) => { running += t.amountCents; return { ...t, runningBalanceCents: running }; })
    .reverse();
}
