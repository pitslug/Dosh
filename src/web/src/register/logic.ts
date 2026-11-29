// Pure account-register rules (brief 5.2).
import type { Cents, ExpectedRow, Transaction } from '../api/types';
import { L } from '../labels';

/** A transaction with nothing to say where its money went: no category, transfer, split or income flag. */
export function needsCategory(t: Transaction): boolean {
  return !t.categoryId && !t.transferAccountId && t.splits.length === 0 && !t.isIncome && !t.isStartingBalance;
}

/** On the to-do banner: waiting for approval, or needing a category. */
export const isTodo = (t: Transaction): boolean => t.needsApproval || needsCategory(t);

export type TickCheck = 'ok' | 'reconciled' | 'needsCategory';

/** Whether a row's tick can be toggled. A transaction cannot be ticked without a category. */
export function tickCheck(t: Transaction): TickCheck {
  if (t.state === 'reconciled') return 'reconciled';
  if (t.state === 'uncleared' && needsCategory(t)) return 'needsCategory';
  return 'ok';
}

export interface ProjectedRow extends ExpectedRow { runningCents: Cents }

/**
 * Expected rows sit above everything else, newest first. Their running total
 * continues from the account balance as a projection, oldest first.
 */
export function projectExpected(expected: ExpectedRow[], balanceCents: Cents): ProjectedRow[] {
  let running = balanceCents;
  return [...expected]
    .map((e, i) => ({ e, i }))
    .sort((a, b) => a.e.date.localeCompare(b.e.date) || a.i - b.i)
    .map(({ e }) => { running += e.amountCents; return { ...e, runningCents: running }; })
    .reverse();
}

/** A stable key for an expected row (it has no id of its own). */
export const expectedId = (e: ExpectedRow): string => `expected:${e.scheduledItemId}:${e.date}`;

/** Ids from `anchor` to `target` inclusive in display order, for shift-click selection. */
export function rangeBetween(ids: string[], anchor: string, target: string): string[] {
  const a = ids.indexOf(anchor), b = ids.indexOf(target);
  if (a < 0 || b < 0) return [target];
  return ids.slice(Math.min(a, b), Math.max(a, b) + 1);
}

/** The category column's text for a row. */
export function categoryText(t: Transaction): string {
  if (t.transferAccountId) return L.transfer;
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
