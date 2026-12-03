// Undo and redo on the client (SPEC 4.14): the server keeps the journal; the client keeps only the ids of the steps it
// may ask about, in memory, with the words to show for each. These are the pure parts: the stacks, the keys and the
// button titles. The stacks live in `UndoProvider`.
import type { Account, Id, TransactionBase } from '../api/types';
import { UNDO_TEXT } from '../labels';
import { formatMoney } from '../money';
import { isPaymentPair } from './entry';

/**
 * A transaction as a step names it, from what is on screen: "Woolworths, $45.20", "a transfer to Savings, $200.00", or
 * "a payment to Visa, $50.00" between cash and a card or loan, either way (owner, 3 December 2026; the register's own
 * rule, `isPaymentPair`). Without the accounts' groups nothing is called a payment. The amount is shown as the register
 * shows it, in its Out or In column, without a sign.
 */
export function aboutTransaction(
  t: Pick<TransactionBase, 'payeeName' | 'amountCents' | 'transferAccountId'> & { accountId?: Id },
  accountName: (id: Id) => string | undefined, groupOf: (id: Id) => Account['group'] | undefined = () => undefined,
): string {
  const money = formatMoney(Math.abs(t.amountCents));
  if (t.transferAccountId) {
    const other = accountName(t.transferAccountId) ?? UNDO_TEXT.anotherAccount;
    const payment = t.accountId !== undefined && isPaymentPair(groupOf(t.accountId), groupOf(t.transferAccountId));
    return UNDO_TEXT.about((payment ? UNDO_TEXT.aPayment : UNDO_TEXT.aTransfer)(t.amountCents < 0, other), money);
  }
  return UNDO_TEXT.about(t.payeeName || UNDO_TEXT.aTransaction, money);
}

export type UndoDirection = 'undo' | 'redo';

/** Each page keeps its newest 5 steps. */
export const UNDO_KEEP = 5;

/** A step the server recorded. `order` is when its request was sent, so stacks follow the order of the writes. */
export interface UndoStep { id: Id; label: string; order: number }

/** One page's two stacks, oldest first: the last of each is the one the button acts on. */
export interface UndoPair { undo: readonly UndoStep[]; redo: readonly UndoStep[] }

export const NO_STEPS: UndoPair = { undo: [], redo: [] };

/**
 * One page's undo history: the account page has one per budget and account, All accounts and the budget page one per budget. `budgetId`
 * is the budget the steps belong to, so a budget's history can be dropped as a whole.
 */
export interface UndoPage { key: string; budgetId: Id }
export const registerUndoPage = (budgetId: Id, accountId: Id): UndoPage => ({ key: `register:${budgetId}:${accountId}`, budgetId });
export const budgetUndoPage = (budgetId: Id): UndoPage => ({ key: `budget:${budgetId}`, budgetId });
/**
 * All accounts keeps its own history (owner, 2 December 2026): its writes reach rows of many accounts at once, so a step
 * made there would read as nothing in particular on one account's buttons, and an account page's step names one account.
 */
export const allAccountsUndoPage = (budgetId: Id): UndoPage => ({ key: `register-all:${budgetId}`, budgetId });

const newest = (list: readonly UndoStep[]) => list.slice(-UNDO_KEEP);

/** A new step clears the redo stack. A step whose answer came late still takes its place by when it was sent. */
export function pushStep(p: UndoPair, step: UndoStep): UndoPair {
  return { undo: newest([...p.undo.filter((s) => s.id !== step.id), step].sort((a, b) => a.order - b.order)), redo: [] };
}

/** After the server accepted an undo (or redo) of the step: it moves to the top of the other stack. */
export function stepDone(p: UndoPair, id: Id, direction: UndoDirection): UndoPair {
  const from = direction === 'undo' ? p.undo : p.redo;
  const to = direction === 'undo' ? p.redo : p.undo;
  const step = from.find((s) => s.id === id);
  if (!step) return p;
  // A write that answered while this ran pushed a newer step, which cleared redo: the step leaves, redo stays empty.
  if (from[from.length - 1] !== step) return direction === 'undo' ? { undo: from.filter((s) => s !== step), redo: p.redo } : { undo: p.undo, redo: from.filter((s) => s !== step) };
  const moved = { from: from.filter((s) => s !== step), to: newest([...to.filter((s) => s.id !== id), step]) };
  return direction === 'undo' ? { undo: moved.from, redo: moved.to } : { undo: moved.to, redo: moved.from };
}

/** A step the server says can never be used again leaves whichever stack holds it. */
export function dropStep(p: UndoPair, id: Id): UndoPair {
  return { undo: p.undo.filter((s) => s.id !== id), redo: p.redo.filter((s) => s.id !== id) };
}

export function nextStep(p: UndoPair, direction: UndoDirection): UndoStep | undefined {
  const list = direction === 'undo' ? p.undo : p.redo;
  return list[list.length - 1];
}

const NOT_TEXT = new Set(['checkbox', 'radio', 'button', 'submit', 'reset', 'image']);

/**
 * Whether focus is in a control where the browser's own text undo applies: an input other than a checkbox, radio or
 * button; a textarea; a select; editable content. Its own check, not the register's "typing" test, because a row's
 * checkbox must not block the undo keys.
 */
export function isTextEntry(el: EventTarget | null): boolean {
  if (!(el instanceof HTMLElement)) return false;
  if (el instanceof HTMLInputElement) return !NOT_TEXT.has(el.type);
  if (el instanceof HTMLTextAreaElement || el instanceof HTMLSelectElement) return true;
  return el.isContentEditable || el.closest('[contenteditable=""], [contenteditable="true"], [contenteditable="plaintext-only"]') !== null;
}

type KeyLike = Pick<KeyboardEvent, 'key' | 'ctrlKey' | 'metaKey' | 'shiftKey' | 'altKey' | 'repeat'>;

/** Ctrl+Z undoes; Ctrl+Y and Ctrl+Shift+Z redo; on a Mac, Cmd stands for Ctrl. A held key does nothing. */
export function undoKeyOf(e: KeyLike, mac: boolean): UndoDirection | null {
  if (!(mac ? e.metaKey : e.ctrlKey) || (mac ? e.ctrlKey : e.metaKey) || e.altKey || e.repeat) return null;
  const k = e.key.toLowerCase();
  if (k === 'z') return e.shiftKey ? 'redo' : 'undo';
  if (k === 'y' && !e.shiftKey) return 'redo';
  return null;
}

export const isMac = (): boolean => typeof navigator !== 'undefined' && /Mac|iPhone|iPad|iPod/.test(navigator.platform || navigator.userAgent);
export const modKeyName = (mac: boolean): string => (mac ? 'Cmd' : 'Ctrl');

/** The keys a title names: Ctrl+Z and Ctrl+Y; on a Mac Cmd+Z and Cmd+Shift+Z, the Mac's own redo. */
const redoKeys = (direction: UndoDirection, mac: boolean): string =>
  direction === 'undo' ? `${modKeyName(mac)}+Z` : mac ? 'Cmd+Shift+Z' : 'Ctrl+Y';

/** The button's title: why it cannot act now, that there is nothing to do, or the step it would act on and its key. */
export function undoTitle(direction: UndoDirection, step: UndoStep | undefined, blocked: string | null, mac: boolean): string {
  if (blocked) return blocked;
  if (!step) return UNDO_TEXT.nothingTo(direction);
  const word = direction === 'undo' ? UNDO_TEXT.undo : UNDO_TEXT.redo;
  return `${word} ${step.label} (${redoKeys(direction, mac)})`;
}
