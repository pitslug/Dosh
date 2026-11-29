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

/** The Out and In figures an existing row had, as positive cents (one of them is 0). */
export interface Columns { outCents: number; inCents: number }

export const columnsOf = (t: Pick<Transaction, 'amountCents'>): Columns =>
  ({ outCents: t.amountCents < 0 ? -t.amountCents : 0, inCents: t.amountCents > 0 ? t.amountCents : 0 });

// parseAmountEntry ignores a leading "=", so this must too: "=*2" is a sum on the existing figure like "*2".
const startsWithOperator = (text: string): boolean => /^[+\-*/]/.test(text.replace(/[$\s]/g, '').replace(/^=/, ''));

/**
 * One amount column. A leading operator ("+5", "-10", "*2") works on that
 * column's current figure, so it is only allowed when editing a row; in a new
 * row it is refused rather than read as a sum from zero. A column is never
 * negative: money the other way goes in the other column.
 */
function readColumn(text: string, current: number | null): number | { error: string } {
  if (!text) return 0;
  if (startsWithOperator(text) && current === null) {
    return { error: 'Type the amount itself in a new row, such as 12.50. A sum starting with +, −, × or ÷ only changes an existing figure.' };
  }
  const cents = parseAmountEntry(text, current ?? 0);
  if (cents === null) return { error: 'Could not read that amount.' };
  if (cents < 0) return { error: 'An amount cannot be negative. Put money in under In and money out under Out.' };
  return cents;
}

/** A refusal, naming the field to mark when it is about one. */
export interface EntryError { error: string; field?: 'category' }

export const MISSING_CATEGORY = 'Choose a category. Use Unallocated for income, or a transfer.';

/**
 * Reads the typed row. Amounts go through parseAmountEntry, so "12.50+3" works
 * and nothing is floating point. `existing` is the row's figures when editing
 * (a leading operator applies to them) and null for a new row. A new row needs
 * a payee unless it is a transfer; an existing one may have none (a starting
 * or balancing row). Everything needs a category (SPEC 3): Unallocated counts
 * for income and a transfer counts as one; `requireCategory` is false only for
 * rows the server lets stand without one (a starting balance, a split's parent).
 * Nothing is saved when this returns an error.
 */
export function readEntry(
  f: EntryForm, options: EntryOption[], requirePayee = true, existing: Columns | null = null, requireCategory = true,
): Entry | EntryError {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(f.date)) return { error: 'Enter a date.' };
  const outText = f.out.trim(), inText = f.in.trim();
  if (!outText && !inText) return { error: 'Enter an amount out or in.' };
  if (outText && inText) return { error: 'Fill in Out or In, not both. Clear one of them.' };
  const out = readColumn(outText, existing ? existing.outCents : null);
  if (typeof out !== 'number') return out;
  const inn = readColumn(inText, existing ? existing.inCents : null);
  if (typeof inn !== 'number') return inn;
  const amountCents = inn - out;
  const label = f.category.trim().toLowerCase();
  let choice: Choice = { kind: 'none' };
  if (label) {
    const found = options.find((o) => o.label.toLowerCase() === label);
    if (!found) return { error: 'Choose a category from the list.' };
    choice = found.choice;
  }
  if (requireCategory && choice.kind === 'none') return { error: MISSING_CATEGORY, field: 'category' };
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
