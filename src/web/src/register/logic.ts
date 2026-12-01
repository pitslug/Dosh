// Pure account-register rules (brief 5.2).
import type { Account, Transaction } from '../api/types';
import { L } from '../labels';
import { isPaymentPair } from './entry';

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

/** A category's full name by id ("Group: Category"), or undefined where it is not known; then the server's name is shown. */
export type CategoryNameOf = (id: string) => string | undefined;

/**
 * The category column's text for a row, the category in full (`nameOf`, owner 1 December 2026). A transfer shows its
 * budget effect as the server reports it on either leg (`transferCategory`: a category, Unallocated for income, a card
 * payment's payment category), "Transfer" where none.
 */
export function categoryText(t: Transaction, nameOf: CategoryNameOf = () => undefined): string {
  if (t.transferAccountId) {
    const c = t.transferCategory;
    return (c?.categoryId ? nameOf(c.categoryId) : undefined) ?? c?.categoryName ?? (c?.isIncome ? L.unallocated : L.transfer);
  }
  if (t.splits.length) return L.split;
  if (t.categoryName) return (t.categoryId ? nameOf(t.categoryId) : undefined) ?? t.categoryName;
  if (t.isIncome || t.isStartingBalance) return L.unallocated;
  return '';
}

type GroupOf = (id: string) => Account['group'] | undefined;

/**
 * The payee column's text for a row. Transfers name the other account when they have no payee: money going into a card
 * or loan from cash is "Payment to Home loan" on the cash side and "Payment from Everyday" on the card's or loan's;
 * money coming out of one (a redraw, a refund) and every other pair is "Transfer to" or "Transfer from". The direction is
 * the stored amount's sign; without the accounts' groups nothing is called a payment.
 */
export function payeeText(t: Transaction, accountName: (id: string) => string | undefined, groupOf: GroupOf = () => undefined): string {
  if (t.payeeName) return t.payeeName;
  if (t.transferAccountId) {
    const other = accountName(t.transferAccountId) ?? 'another account';
    const here = groupOf(t.accountId);
    const intoCardOrLoan = isPaymentPair(here, groupOf(t.transferAccountId)) && (here === 'cash' ? t.amountCents < 0 : t.amountCents > 0);
    if (intoCardOrLoan) return here === 'cash' ? `Payment to ${other}` : `Payment from ${other}`;
    return t.amountCents < 0 ? `Transfer to ${other}` : `Transfer from ${other}`;
  }
  if (t.isStartingBalance) return L.startingBalance;
  return '';
}

/** A box in the add or edit row. */
export type EntryField = 'date' | 'payee' | 'category' | 'memo' | 'out' | 'in';

const FIELD_AT: readonly (EntryField | null)[] = [null, 'date', 'payee', 'category', 'memo', 'out', 'in'];

/**
 * The edit row's box under a register column (by cell index, as the header has them), or null where the edit row has
 * none (the select box, the running total and the state). A click on a current row opens it with that box ready to
 * type in (owner, 1 December 2026).
 */
export const fieldAtColumn = (index: number): EntryField | null => FIELD_AT[index] ?? null;

export function matchesSearch(t: Transaction, query: string, accountName: (id: string) => string | undefined, groupOf?: GroupOf, nameOf?: CategoryNameOf): boolean {
  if (!query) return true;
  return `${payeeText(t, accountName, groupOf)} ${categoryText(t, nameOf)}`.toLowerCase().includes(query.toLowerCase());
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
