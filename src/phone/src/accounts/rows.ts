import type { Account, AllAccountsRow, Payee } from '../../../web/src/api/types';
import { dayText, toIso, addDays, parseIso } from '../../../web/src/dates';
import { categoryText, isWholeTransfer, payeeText, takesCategory, tickCheck } from '../../../web/src/register/logic';
import type { Side } from '../budget/sides';
import { splitShows } from './split';

/**
 * What a waiting row asks for, read from the server's flags alone. `choose`: a category. `transfer`: a category too, but a
 * payment's is fixed, so no one chooses it. `ready`: nothing but a yes.
 */
export type Asks = 'choose' | 'transfer' | 'ready';
export const asks = (t: AllAccountsRow): Asks => (t.needsCategory && !t.tickGivesCategory ? (isWholeTransfer(t) && !takesCategory(t) ? 'transfer' : 'choose') : 'ready');
export const mayTick = (t: AllAccountsRow) => t.state === 'uncleared' && tickCheck(t) === 'ok';

/** The kinds of account this app knows; any other is left to the website. */
export const isKnownKind = (a: Account) => ['cash', 'credit', 'loan', 'tracking'].includes(a.group);

/**
 * Whether the app's one form can hold a row. A starting balance, a split it cannot show as it is (`splitShows`) and a transfer
 * with a side missing or an account not among the open ones (`accounts`) are shown and changed on the website, and so is any state
 * or kind of account this app does not know. A tracking account has no rows but a transfer's.
 */
export function fitsForm(t: AllAccountsRow, accounts: Account[]): boolean {
  const known = (id: string | null) => accounts.find((a) => a.id === id && isKnownKind(a));
  return (isWholeTransfer(t) ? !!known(t.accountId) && !!known(t.transferAccountId) : (known(t.accountId)?.group ?? 'tracking') !== 'tracking')
    && !t.loneLeg && splitShows(t) && !t.isStartingBalance && ['uncleared', 'cleared', 'reconciled'].includes(t.state);
}
export const whyNotHere = (t: AllAccountsRow, accounts: Account[]) =>
  `${t.splits.length ? 'This split is' : isWholeTransfer(t) && !accounts.some((a) => a.id === t.transferAccountId) ? 'A transfer with a closed account is' : t.isStartingBalance ? 'A starting balance is' : 'This transaction is'} changed on the website.`;

export const who = (t: AllAccountsRow, accounts: Account[]) =>
  payeeText(t, (id) => accounts.find((a) => a.id === id)?.name, (id) => accounts.find((a) => a.id === id)?.group) || 'No payee';
export const what = (t: AllAccountsRow) => (t.splits.length ? `Split: ${t.splits.map((l) => l.categoryName ?? 'no category').join(', ')}` : categoryText(t)) || 'No category';

export function when(date: string, today = new Date()): string {
  return date === toIso(today) ? 'Today' : date === toIso(addDays(today, -1)) ? 'Yesterday' : `${dayText(date)}${parseIso(date).getFullYear() === today.getFullYear() ? '' : ` ${date.slice(0, 4)}`}`;
}

/** The categories used with a payee, in the server's order; Unallocated only on a cash account, the one kind that takes income. */
export const usedWith = (payee: Payee | undefined, account: Account | undefined): Side[] =>
  (payee?.usedCategories ?? []).filter((u) => u.categoryId !== null || account?.group === 'cash').map((u) => ({ id: u.categoryId }));

/** Whether a row's category may be Unallocated: only a cash account takes income, a transfer's cash side whichever side is asked. */
export const takesIncome = (accounts: Account[], accountId: string, transferAccountId: string | null = null) =>
  accounts.some((a) => a.group === 'cash' && (a.id === accountId || a.id === transferAccountId));

/** The list as it is drawn: what waits at its top, then everything else under its day. */
export type Item =
  | { kind: 'head'; key: string; words: string; approveAll?: AllAccountsRow[] }
  | { kind: 'waiting'; key: string; row: AllAccountsRow; asks: Asks }
  | { kind: 'row'; key: string; row: AllAccountsRow; first: boolean };
/**
 * A row is drawn once: never in the days while it is drawn above, whichever of the two reads lands first, and one that waits is
 * left out of them too, unless the read of those that wait `failed` and it could be drawn nowhere else.
 */
export function itemsOf(waiting: AllAccountsRow[], all: AllAccountsRow[], failed = false, today = new Date()): Item[] {
  const of = (a: Asks[]) => waiting.filter((t) => a.includes(asks(t))).map((row): Item => ({ kind: 'waiting', key: `w${row.id}`, row, asks: asks(row) }));
  const choose = of(['choose', 'transfer']), ready = of(['ready']);
  const items: Item[] = [];
  if (choose.length) items.push({ kind: 'head', key: 'choose', words: 'Choose a category' }, ...choose);
  if (ready.length) items.push({ kind: 'head', key: 'ready', words: 'Ready to approve', approveAll: waiting.filter((t) => asks(t) === 'ready' && mayTick(t)) }, ...ready);
  const above = new Set(waiting.map((t) => t.id));
  let day = '';
  for (const row of all) {
    if (above.has(row.id) || (row.countsForAttention && !failed)) continue;
    if (row.date !== day) items.push({ kind: 'head', key: `d${row.date}`, words: when(row.date, today) });
    items.push({ kind: 'row', key: `r${row.id}`, row, first: row.date !== day });
    day = row.date;
  }
  return items;
}
