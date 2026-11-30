// The register's add and edit row: what the user typed, read into a request.
// Pure, so the rules are tested without a browser.
import type { Account, CreateTransactionRequest, EditTransactionRequest, IsoDate, SplitRequest, Transaction } from '../api/types';
import { L } from '../labels';
import { centsToEntry, formatMoney, parseAmountEntry } from '../money';

/** Where a transaction's money goes. A split's money goes to its lines. */
export type Choice =
  | { kind: 'category'; id: string }
  | { kind: 'income' }
  | { kind: 'transfer'; accountId: string }
  | { kind: 'split' }
  | { kind: 'none' };

export interface EntryOption { label: string; choice: Choice }

/** Every leaf category, Unallocated (income), Split, and a transfer to each other open account. */
export function entryOptions(categories: { value: string; label: string; unallocated?: boolean }[], accounts: Account[], accountId: string): EntryOption[] {
  return [
    ...categories.map((c): EntryOption => ({ label: c.label, choice: c.unallocated ? { kind: 'income' } : { kind: 'category', id: c.value } })),
    { label: L.split, choice: { kind: 'split' } },
    ...accounts.filter((a) => a.id !== accountId && !a.isClosed).map((a): EntryOption => ({ label: transferLabel(a.name), choice: { kind: 'transfer', accountId: a.id } })),
  ];
}

/** What a split line can be given: leaf categories only (income cannot be split, and a transfer is not a line). */
export const lineOptions = (options: EntryOption[]): EntryOption[] => options.filter((o) => o.choice.kind === 'category');

export const transferLabel = (accountName: string): string => `${L.transfer}: ${accountName}`;

/** Whether the Category box's text chooses Split. */
export const isSplitText = (category: string): boolean => category.trim().toLowerCase() === L.split.toLowerCase();

/** One split line as typed. `existing` is the figure a stored line had (a leading operator applies to it), null for a new line. */
export interface LineForm { key: number; category: string; memo: string; out: string; in: string; existing: Columns | null }

let lastKey = 0;
/** A new, empty line (its key only tells React the lines apart). */
export const newLine = (category = ''): LineForm => ({ key: ++lastKey, category, memo: '', out: '', in: '', existing: null });

/** `lines` are kept while the box says something other than Split, so they come back if Split is chosen again. */
export interface EntryForm { date: IsoDate; payee: string; category: string; memo: string; out: string; in: string; lines: LineForm[] }

export interface LineEntry { categoryId: string; amountCents: number; memo: string }

/** `lines` is empty unless the choice is a split. */
export interface Entry { date: IsoDate; payeeName: string | null; choice: Choice; memo: string; amountCents: number; lines: LineEntry[] }

/** The Out and In figures an existing row had, as positive cents (one of them is 0). */
export interface Columns { outCents: number; inCents: number }

export const columnsOf = (t: Pick<Transaction, 'amountCents'>): Columns =>
  ({ outCents: t.amountCents < 0 ? -t.amountCents : 0, inCents: t.amountCents > 0 ? t.amountCents : 0 });

// parseAmountEntry ignores a leading "=", so this must too: "=*2" is a sum on the existing figure like "*2".
const startsWithOperator = (text: string): boolean => /^[+\-*/]/.test(text.replace(/[$\s]/g, '').replace(/^=/, ''));

/**
 * One amount column. A leading operator ("+5", "-10", "*2") works on that
 * column's current figure, so it is only allowed when editing a row or a line
 * that had one; otherwise it is refused rather than read as a sum from zero. A
 * column is never negative: money the other way goes in the other column.
 */
function readColumn(text: string, current: number | null, what: 'row' | 'line' = 'row'): number | { error: string } {
  if (!text) return 0;
  if (startsWithOperator(text) && current === null) {
    return { error: `Type the amount itself in a new ${what}, such as 12.50. A sum starting with +, −, × or ÷ only changes an existing figure.` };
  }
  const cents = parseAmountEntry(text, current ?? 0);
  if (cents === null) return { error: 'Could not read that amount.' };
  if (cents < 0) return { error: 'An amount cannot be negative. Put money in under In and money out under Out.' };
  return cents;
}

const BOTH = 'Fill in Out or In, not both. Clear one of them.';

/** Out and In read as one signed amount in cents (in less out). Both empty is 0. */
function readAmount(outText: string, inText: string, existing: Columns | null, what: 'row' | 'line'): number | { error: string } {
  if (outText && inText) return { error: BOTH };
  const out = readColumn(outText, existing ? existing.outCents : null, what);
  if (typeof out !== 'number') return out;
  const inn = readColumn(inText, existing ? existing.inCents : null, what);
  if (typeof inn !== 'number') return inn;
  return inn - out;
}

/** A refusal, naming the field to mark when it is about one. */
export interface EntryError { error: string; field?: 'category' }

export const MISSING_CATEGORY = 'Choose a category. Use Unallocated for income, or a transfer.';

const lineIsBlank = (l: LineForm): boolean => !l.category.trim() && !l.memo.trim() && !l.out.trim() && !l.in.trim();

/**
 * A split's lines, in the order shown; a line with nothing typed in it is left out. Only what cannot become a
 * request is refused here (an amount that cannot be read, a line with no category or one not in the list). Lines
 * that do not add up are the server's to refuse. A line with a category and no amount is sent as 0.
 */
function readLines(lines: LineForm[], options: EntryOption[]): LineEntry[] | EntryError {
  const allowed = lineOptions(options);
  const read: LineEntry[] = [];
  for (const [i, l] of lines.entries()) {
    if (lineIsBlank(l)) continue;
    const n = i + 1;
    const amount = readAmount(l.out.trim(), l.in.trim(), l.existing, 'line');
    if (typeof amount !== 'number') return { error: `Line ${n}: ${amount.error}` };
    const label = l.category.trim().toLowerCase();
    if (!label) return { error: `Choose a category for line ${n}.` };
    const found = allowed.find((o) => o.label.toLowerCase() === label);
    if (found?.choice.kind !== 'category') return { error: `Line ${n}: Choose a category from the list.` };
    read.push({ categoryId: found.choice.id, amountCents: amount, memo: l.memo.trim() });
  }
  // An empty list of lines is how a request says "no longer a split", so a split with none cannot be sent as one.
  if (!read.length) return { error: 'A split needs at least one line.' };
  return read;
}

/**
 * Reads the typed row. Amounts go through parseAmountEntry, so "12.50+3" works
 * and nothing is floating point. `existing` is the row's figures when editing
 * (a leading operator applies to them) and null for a new row. A new row needs
 * a payee unless it is a transfer; an existing one may have none (a starting
 * or balancing row). Everything needs a category (SPEC 3): Unallocated counts
 * for income, a transfer counts as one, and a split's lines carry theirs;
 * `requireCategory` is false only for rows the server lets stand without one
 * (a starting balance). Nothing is saved when this returns an error.
 */
export function readEntry(
  f: EntryForm, options: EntryOption[], requirePayee = true, existing: Columns | null = null, requireCategory = true,
): Entry | EntryError {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(f.date)) return { error: 'Enter a date.' };
  const outText = f.out.trim(), inText = f.in.trim();
  if (!outText && !inText) return { error: 'Enter an amount out or in.' };
  const amountCents = readAmount(outText, inText, existing, 'row');
  if (typeof amountCents !== 'number') return amountCents;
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
  let lines: LineEntry[] = [];
  if (choice.kind === 'split') {
    const read = readLines(f.lines, options);
    if ('error' in read) return read;
    lines = read;
  }
  return { date: f.date, payeeName: choice.kind === 'transfer' || !payee ? null : payee, choice, memo: f.memo.trim(), amountCents, lines };
}

/**
 * What is still to assign to a split's lines: the row's amount less the lines', in cents, positive while some is
 * left and negative past it. Null while any amount cannot be read. Display arithmetic only: nothing is filled in
 * and nothing is refused because of it.
 */
export function stillToAssign(f: EntryForm, existing: Columns | null): number | null {
  const total = readAmount(f.out.trim(), f.in.trim(), existing, 'row');
  if (typeof total !== 'number') return null;
  let assigned = 0;
  for (const l of f.lines) {
    if (lineIsBlank(l)) continue;
    const amount = readAmount(l.out.trim(), l.in.trim(), l.existing, 'line');
    if (typeof amount !== 'number') return null;
    assigned += amount;
  }
  if (total === 0) return -Math.abs(assigned);
  return total < 0 ? assigned - total : total - assigned;
}

export function stillToAssignText(left: number | null): string {
  if (left === null) return 'Check the amounts';
  if (left === 0) return 'All assigned';
  return left > 0 ? `Still to assign ${formatMoney(left)}` : `${formatMoney(-left)} more than the total`;
}

const splitRequests = (lines: LineEntry[]): SplitRequest[] =>
  lines.map((l) => ({ categoryId: l.categoryId, amountCents: l.amountCents, ...(l.memo ? { memo: l.memo } : {}) }));

/** POST /transactions for a new row. */
export function createBody(accountId: string, e: Entry): CreateTransactionRequest {
  const body: CreateTransactionRequest = { accountId, date: e.date, amountCents: e.amountCents };
  if (e.payeeName) body.payeeName = e.payeeName;
  if (e.memo) body.memo = e.memo;
  if (e.choice.kind === 'category') body.categoryId = e.choice.id;
  if (e.choice.kind === 'income') body.isIncome = true;
  if (e.choice.kind === 'transfer') body.transferAccountId = e.choice.accountId;
  if (e.choice.kind === 'split') body.splits = splitRequests(e.lines);
  return body;
}

const choiceOf = (t: Transaction): Choice =>
  t.transferAccountId ? { kind: 'transfer', accountId: t.transferAccountId }
    : t.splits.length ? { kind: 'split' }
      : t.categoryId ? { kind: 'category', id: t.categoryId }
        : t.isIncome ? { kind: 'income' } : { kind: 'none' };

const sameChoice = (a: Choice, b: Choice): boolean => JSON.stringify(a) === JSON.stringify(b);

/** Lines compared in order, by category, amount and memo. */
const sameLines = (t: Transaction, lines: LineEntry[]): boolean =>
  t.splits.length === lines.length
  && t.splits.every((s, i) => {
    const l = lines[i];
    return l !== undefined && s.categoryId === l.categoryId && s.amountCents === l.amountCents && s.memo === l.memo;
  });

/**
 * PATCH /transactions/{id}: only what changed. A split sends its lines only when they or the amount changed, so
 * an edit to its date, payee or note keeps the stored lines. Becoming a split clears the category, income or
 * transfer it had; leaving one sends an empty list of lines.
 */
export function editBody(t: Transaction, e: Entry): EditTransactionRequest {
  const body: EditTransactionRequest = {};
  if (e.date !== t.date) body.date = e.date;
  if (e.amountCents !== t.amountCents) body.amountCents = e.amountCents;
  if (e.memo !== t.memo) body.memo = e.memo;
  if (e.choice.kind !== 'transfer' && (e.payeeName ?? '') !== (t.payeeName ?? '')) body.payeeName = e.payeeName;
  const before = choiceOf(t);
  if (e.choice.kind === 'split') {
    if (before.kind === 'split' && sameLines(t, e.lines) && body.amountCents === undefined) return body;
    body.splits = splitRequests(e.lines);
    if (before.kind === 'category') body.categoryId = null;
    if (before.kind === 'income') body.isIncome = false;
    if (before.kind === 'transfer') body.transferAccountId = null;
    return body;
  }
  if (!sameChoice(before, e.choice)) {
    if (before.kind === 'split') body.splits = [];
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

/** The edit row's starting text for a transaction. A split's lines are labelled as its Category box would label them. */
export function formFromTransaction(t: Transaction, labelOf: (c: Choice) => string): EntryForm {
  return {
    date: t.date, payee: t.payeeName ?? '', category: labelOf(choiceOf(t)), memo: t.memo,
    out: t.amountCents < 0 ? centsToEntry(-t.amountCents) : '', in: t.amountCents > 0 ? centsToEntry(t.amountCents) : '',
    lines: t.splits.map((s) => ({
      ...newLine(s.categoryId ? labelOf({ kind: 'category', id: s.categoryId }) : ''), memo: s.memo,
      out: s.amountCents < 0 ? centsToEntry(-s.amountCents) : '', in: s.amountCents > 0 ? centsToEntry(s.amountCents) : '', existing: columnsOf(s),
    })),
  };
}

/** The label an option list gives a choice, or '' for none. */
export function labelFor(options: EntryOption[], c: Choice): string {
  return c.kind === 'none' ? '' : options.find((o) => sameChoice(o.choice, c))?.label ?? '';
}
