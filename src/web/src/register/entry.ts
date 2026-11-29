// The register's add and edit row: what the user typed, read into a request.
// Pure, so the rules are tested without a browser.
import type { Account, CreateTransactionRequest, EditTransactionRequest, IsoDate, Transaction } from '../api/types';
import { L } from '../labels';
import { centsToEntry, parseAmountEntry } from '../money';

/** Where a transaction's money goes. */
export type Choice =
  | { kind: 'category'; id: string }
  | { kind: 'income' }
  | { kind: 'transfer'; accountId: string }
  | { kind: 'none' };

export interface EntryOption { label: string; choice: Choice }

/** Every leaf category, Unallocated (income), and a transfer to each other open account. */
export function entryOptions(categories: { value: string; label: string; unallocated?: boolean }[], accounts: Account[], accountId: string): EntryOption[] {
  return [
    ...categories.map((c): EntryOption => ({ label: c.label, choice: c.unallocated ? { kind: 'income' } : { kind: 'category', id: c.value } })),
    ...accounts.filter((a) => a.id !== accountId && !a.isClosed).map((a): EntryOption => ({ label: transferLabel(a.name), choice: { kind: 'transfer', accountId: a.id } })),
  ];
}

export const transferLabel = (accountName: string): string => `${L.transfer}: ${accountName}`;

export interface EntryForm { date: IsoDate; payee: string; category: string; memo: string; out: string; in: string }

export interface Entry { date: IsoDate; payeeName: string | null; choice: Choice; memo: string; amountCents: number }

/**
 * Reads the typed row. Amounts go through parseAmountEntry, so "12.50+3" works
 * and nothing is floating point. A new row needs a payee unless it is a
 * transfer; an existing one may have none (a starting or balancing row).
 */
export function readEntry(f: EntryForm, options: EntryOption[], requirePayee = true): Entry | { error: string } {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(f.date)) return { error: 'Enter a date.' };
  const outText = f.out.trim(), inText = f.in.trim();
  if (!outText && !inText) return { error: 'Enter an amount out or in.' };
  const out = outText ? parseAmountEntry(outText, 0) : 0;
  const inn = inText ? parseAmountEntry(inText, 0) : 0;
  if (out === null || inn === null) return { error: 'Could not read that amount.' };
  const amountCents = inn - out;
  const label = f.category.trim().toLowerCase();
  let choice: Choice = { kind: 'none' };
  if (label) {
    const found = options.find((o) => o.label.toLowerCase() === label);
    if (!found) return { error: 'Choose a category from the list.' };
    choice = found.choice;
  }
  const payee = f.payee.trim();
  if (requirePayee && choice.kind !== 'transfer' && !payee) return { error: 'Enter a payee.' };
  return { date: f.date, payeeName: choice.kind === 'transfer' || !payee ? null : payee, choice, memo: f.memo.trim(), amountCents };
}

/** POST /transactions for a new row. */
export function createBody(accountId: string, e: Entry): CreateTransactionRequest {
  const body: CreateTransactionRequest = { accountId, date: e.date, amountCents: e.amountCents };
  if (e.payeeName) body.payeeName = e.payeeName;
  if (e.memo) body.memo = e.memo;
  if (e.choice.kind === 'category') body.categoryId = e.choice.id;
  if (e.choice.kind === 'income') body.isIncome = true;
  if (e.choice.kind === 'transfer') body.transferAccountId = e.choice.accountId;
  return body;
}

const choiceOf = (t: Transaction): Choice =>
  t.transferAccountId ? { kind: 'transfer', accountId: t.transferAccountId }
    : t.categoryId ? { kind: 'category', id: t.categoryId }
      : t.isIncome ? { kind: 'income' } : { kind: 'none' };

const sameChoice = (a: Choice, b: Choice): boolean => JSON.stringify(a) === JSON.stringify(b);

/** PATCH /transactions/{id}: only what changed. A split row keeps its lines; its category box is not offered. */
export function editBody(t: Transaction, e: Entry): EditTransactionRequest {
  const body: EditTransactionRequest = {};
  if (e.date !== t.date) body.date = e.date;
  if (e.amountCents !== t.amountCents) body.amountCents = e.amountCents;
  if (e.memo !== t.memo) body.memo = e.memo;
  if (e.choice.kind !== 'transfer' &&(e.payeeName ?? '') !== (t.payeeName ?? '')) body.payeeName = e.payeeName;
  if (t.splits.length) return body;
  const before = choiceOf(t);
  if (!sameChoice(before, e.choice)) {
    if (e.choice.kind === 'transfer') body.transferAccountId = e.choice.accountId;
    else {
      if (before.kind === 'transfer') body.transferAccountId = null;
      if (e.choice.kind === 'category') body.categoryId = e.choice.id;
      if (e.choice.kind === 'income') body.isIncome = true;
      if (e.choice.kind === 'none') { body.categoryId = null; if (before.kind === 'income') body.isIncome = false; }
    }
  }
  return body;
}

/** The edit row's starting text for a transaction. */
export function formFromTransaction(t: Transaction, labelOf: (c: Choice) => string): EntryForm {
  return {
    date: t.date, payee: t.payeeName ?? '', category: t.splits.length ? '' : labelOf(choiceOf(t)), memo: t.memo,
    out: t.amountCents < 0 ? centsToEntry(-t.amountCents) : '', in: t.amountCents > 0 ? centsToEntry(t.amountCents) : '',
  };
}

/** The label an option list gives a choice, or '' for none. */
export function labelFor(options: EntryOption[], c: Choice): string {
  return c.kind === 'none' ? '' : options.find((o) => sameChoice(o.choice, c))?.label ?? '';
}
