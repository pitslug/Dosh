// Pure account-register rules (brief 5.2).
import type { Account, AccountGroup, TransactionBase, TransferCategory } from '../api/types';
import type { RegisterLayout } from './columns';
import { L } from '../labels';
import { isPaymentPair } from './entry';

/**
 * On the to-do list: the server counts it as waiting for approval or a category (`countsForAttention`), so a transfer
 * between cash and a loan with no category is listed once, on its cash leg (owner, 3 December 2026).
 */
export const isTodo = (t: TransactionBase): boolean => t.countsForAttention;

export type TickCheck = 'ok' | 'reconciled' | 'needsCategory';

/**
 * One of a transfer's two legs: a transfer leg that is not lone (the server's `loneLeg`). A lone leg is the ordinary row it is in
 * the budget (owner, 5 December 2026): it may take a category or be split, its words say its other side is missing, and deleting
 * it deletes nothing else.
 */
export const isWholeTransfer = (t: Pick<TransactionBase, 'transferAccountId' | 'loneLeg'>): boolean => !!t.transferAccountId && !t.loneLeg;

/** Whether a row's tick can be toggled. A transaction cannot be ticked without a category. */
export function tickCheck(t: TransactionBase): TickCheck {
  if (t.state === 'reconciled') return 'reconciled';
  // A loan payment that a tick gives its payment category may be ticked (the server's `tickGivesCategory`, review A2).
  if (t.state === 'uncleared' && t.needsCategory && !t.tickGivesCategory) return 'needsCategory';
  return 'ok';
}

/**
 * Why the row menu's Split cannot act on these rows, or '' (owner, 2 December 2026): one row at a time, never a reconciled
 * row, a transfer or payment, a starting balance, or a row that is already a split (Edit is the way in there).
 */
/**
 * Whether the row menu offers Merge for these rows (SPEC 4.19): exactly two, one the server names a bank row and one a typed row
 * (`matchRole`), on one account with one amount. The server judges the rest and its words show if it refuses.
 */
export const mergeable = (list: TransactionBase[]): boolean =>
  list.length === 2 && list[0]?.accountId === list[1]?.accountId && list[0]?.amountCents === list[1]?.amountCents
  && list.some((t) => t.matchRole === 'bank') && list.some((t) => t.matchRole === 'typed');

/** The bank row and the typed row of a pair `mergeable` accepts. */
export const mergePair = (list: TransactionBase[]) => ({
  bankId: list.find((t) => t.matchRole === 'bank')?.id ?? '', typedId: list.find((t) => t.matchRole === 'typed')?.id ?? '',
});

export function splitOff(list: TransactionBase[]): string {
  const t = list[0];
  if (list.length !== 1 || !t) return 'Split one transaction at a time';
  if (t.state === 'reconciled') return 'Reconciled. Unlock it first.';
  if (isWholeTransfer(t)) return 'A transfer cannot be split.';
  if (t.isStartingBalance) return 'A starting balance cannot be split.';
  if (t.splits.length) return 'Already split. Use Edit to change its lines.';
  return '';
}

/** Whether a row can be given a category here: not a split (edit its lines), a starting balance, or a transfer with no category of its own (a lone leg takes one). */
export const takesCategory = (t: TransactionBase): boolean =>
  !t.splits.length && !t.isStartingBalance && (!isWholeTransfer(t) || (!!t.transferCategory && !t.transferCategory.fixed));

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
 * payment's payment category), "Transfer" where none. A lone leg shows its own, as an ordinary row does.
 */
export function categoryText(t: TransactionBase, nameOf: CategoryNameOf = () => undefined): string {
  if (isWholeTransfer(t)) {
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
 * The payee column's text for a row. Transfers name the other account when they have no payee: any transfer between
 * cash and a card or loan, either way, is a payment (owner, 3 December 2026), "Payment to Home loan" or "Payment from
 * Everyday"; every other pair is "Transfer to" or "Transfer from". The direction is the stored amount's sign; without
 * the accounts' groups nothing is called a payment. A lone leg (owner, 5 December 2026) adds that its other side is missing.
 */
export function payeeText(t: TransactionBase, accountName: (id: string) => string | undefined, groupOf: GroupOf = () => undefined): string {
  if (t.payeeName) return t.payeeName;
  if (t.transferAccountId) {
    const other = accountName(t.transferAccountId) ?? 'another account';
    const word = isPaymentPair(groupOf(t.accountId), groupOf(t.transferAccountId)) ? 'Payment' : 'Transfer';
    const words = `${word} ${t.amountCents < 0 ? 'to' : 'from'} ${other}`;
    return t.loneLeg ? L.otherSideMissing(words) : words;
  }
  if (t.isStartingBalance) return L.startingBalance;
  return '';
}

/** A box in the add or edit row. */
export type EntryField = 'date' | 'account' | 'payee' | 'category' | 'memo' | 'out' | 'in';

const FIELD_AT: Record<RegisterLayout, readonly (EntryField | null)[]> = {
  account: [null, null, 'date', 'payee', 'category', 'memo', 'out', 'in'],
  all: [null, null, 'date', 'account', 'payee', 'category', 'memo', 'out', 'in'],
};

/**
 * The edit row's box under a register column (by cell index, as the header has them), or null where the edit row has
 * none (the select box, the running total and the state). A click on a current row opens it with that box ready to
 * type in (owner, 1 December 2026).
 */
export const fieldAtColumn = (index: number, layout: RegisterLayout = 'account'): EntryField | null => FIELD_AT[layout][index] ?? null;

/** A box on one of a split's lines in the add or edit row. */
export type LineField = 'category' | 'memo' | 'out' | 'in';

/** A box to open the edit row on: one of the row's own, or one on a split's line (`line`, its index). */
export type EntryFocus = EntryField | { line: number; field: LineField };

const LINE_FIELD_AT: Record<RegisterLayout, readonly (LineField | null)[]> = {
  account: [null, null, null, null, 'category', 'memo', 'out', 'in'],
  all: [null, null, null, null, null, 'category', 'memo', 'out', 'in'],
};

/**
 * The box under a register column on a split's line, or null where a line has none: a line's boxes sit under the row's
 * own Category, Note, Out and In (owner, 2 December 2026). A click on a line of the current split opens it there.
 */
export const lineFieldAtColumn = (index: number, layout: RegisterLayout = 'account'): LineField | null => LINE_FIELD_AT[layout][index] ?? null;

/**
 * Whether a reconciled row opens with only its category to change (owner, 2 December 2026; SPEC 4.4, ReconciledLock): a
 * plain row or a split (its lines' categories), a transfer with a tracking account, or a loan payment holding anything but
 * the loan's payment category (`reconciledPaymentChanges`: it may take only that one, review A3). Not a starting balance, a
 * card payment (its category is the card's), a loan payment already holding its payment category or a transfer with no
 * budget effect: those ask to unlock. A lone leg (owner, 5 December 2026) is the plain row it is: its category is its own, which
 * the lock leaves open. Edit on a reconciled row always asks first (owner, 4 December 2026); this chooses whether that prompt
 * offers Change category and which boxes the edit row then offers; the server judges the write.
 */
export const categoryOnly = (t: TransactionBase): boolean =>
  t.state === 'reconciled' && !t.isStartingBalance && (!isWholeTransfer(t) || (!!t.transferCategory && (!t.transferCategory.fixed || reconciledPaymentChanges(t.transferCategory))));

/**
 * A reconciled loan payment whose stored effect is not the loan's payment category (review A3): the one change its lock takes
 * (ReconciledLock with TransactionShape.LoanPaymentOnWrite) is to name that category, which Change category offers. One
 * already holding it, and a card payment (no `paymentCategoryId`), can only be unlocked.
 */
export const reconciledPaymentChanges = (c: TransferCategory): boolean =>
  !!c.paymentCategoryId && !(c.categoryId === c.paymentCategoryId && !c.isIncome);

/**
 * How many of these rows are reconciled rows the change of category on ticked rows reaches (owner, 4 December 2026): bulk
 * setCategory leaves a leg of a whole transfer, a split and a starting balance alone whatever their state, so only a reconciled plain row (or lone leg)
 * changes. The same rule as the server's `reconciledCount` on All accounts (TransactionQueries); the bar asks first when
 * this is above zero. For a change to Unallocated (`incomeGroupOf`, each row's account group) it counts only the rows that
 * take income (`takesBulkIncome`), as the server's `reconciledIncomeCount` does.
 */
export const reconciledReached = (rows: TransactionBase[], incomeGroupOf?: (accountId: string) => AccountGroup | undefined): number =>
  rows.filter((t) => t.state === 'reconciled' && (incomeGroupOf ? takesBulkIncome(t, incomeGroupOf(t.accountId)) : takesBulkCategory(t))).length;

/** The fields the bulk category rule reads, so the fixtures' stored rows can be judged by it too. */
type BulkCategoryFacts = Pick<TransactionBase, 'transferAccountId' | 'isStartingBalance'> & { splits: readonly unknown[]; loneLeg?: boolean };

/**
 * Why bulk setCategory leaves a row alone, whatever its state, or null for a row it reaches: a leg of a whole transfer (a lone leg
 * is reached as the plain row it is, owner 5 December 2026), a starting balance, a split, in that order. The client's copy of the server's one rule (`TransactionRules.SkipForBulkCategory`), used by
 * `reconciledReached`, the category question's note and the fixtures' bulk write and `reconciledCount`.
 */
export const bulkCategorySkip = (t: BulkCategoryFacts): 'transfer' | 'startingBalance' | 'split' | null =>
  t.transferAccountId && !t.loneLeg ? 'transfer' : t.isStartingBalance ? 'startingBalance' : t.splits.length ? 'split' : null;

/** Whether bulk setCategory reaches the row (`bulkCategorySkip` is null). */
export const takesBulkCategory = (t: BulkCategoryFacts): boolean => bulkCategorySkip(t) === null;

/**
 * Whether bulk setCategory to Unallocated makes the row income (SPEC 4.4): a row it reaches (`takesBulkCategory`) on a cash
 * account, `group` being the row's account's. The client's copy of the server's `TransactionShape.AcceptsIncome` (only a cash
 * account receives income), used by `reconciledReached` for an income target and by the fixtures' bulk write and
 * `reconciledIncomeCount`.
 */
export const takesBulkIncome = (t: BulkCategoryFacts, group: AccountGroup | undefined): boolean => takesBulkCategory(t) && group === 'cash';

export function matchesSearch(t: TransactionBase, query: string, accountName: (id: string) => string | undefined, groupOf?: GroupOf, nameOf?: CategoryNameOf): boolean {
  if (!query) return true;
  return `${payeeText(t, accountName, groupOf)} ${categoryText(t, nameOf)}`.toLowerCase().includes(query.toLowerCase());
}

const rank = (t: Pick<TransactionBase, 'state'>) => (t.state === 'uncleared' ? 1 : 0);

/**
 * The default register order (brief 5.2), as the API returns it: uncleared
 * above everything settled, newest first within each, with the running total
 * following that order from the bottom up. Split children are not rows here.
 */
export function orderRegister<T extends TransactionBase>(rows: T[]): (T & { runningBalanceCents: number })[] {
  let running = 0;
  return rows
    .map((t, i) => ({ t, i }))
    .sort((a, b) => rank(a.t) - rank(b.t) || a.t.date.localeCompare(b.t.date) || a.i - b.i)
    .map(({ t }) => { running += t.amountCents; return { ...t, runningBalanceCents: running }; })
    .reverse();
}
