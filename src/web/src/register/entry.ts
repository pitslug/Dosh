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

/** `carriesEffect` is set on a transfer: whether it has a budget effect (cash with a loan or tracking account, SPEC 2.4). */
export interface EntryOption { label: string; choice: Choice; carriesEffect?: boolean }

/** A category as the Category box is given it; `group` names it when its own name is taken. */
export interface CategoryChoiceSource { value: string; label: string; unallocated?: boolean; group?: string }

const lower = (s: string) => s.toLowerCase();

/**
 * Claims a label no other answer has, case ignored: the name itself, or (when it must be qualified or is taken)
 * the name with its group, "Split (Bills)", then a number, "Groceries (Food, 2)".
 */
function claimLabel(used: Set<string>, name: string, group: string | undefined, qualify: boolean): string {
  let label = name;
  if (qualify || used.has(lower(label))) {
    label = group ? `${name} (${group})` : name;
    for (let n = 2; used.has(lower(label)); n++) label = group ? `${name} (${group}, ${n})` : `${name} (${n})`;
  }
  used.add(lower(label));
  return label;
}

/**
 * Whether a transfer between these groups has a budget effect. Mirrors the server's rule
 * (`TransactionRules.LegCarriesBudgetEffect` / `IsTransferWithoutBudgetEffect` in src/Api/Transactions/TransactionRules.cs)
 * only to choose which fields an edit clears; the server remains the judge. An unknown group may carry an effect,
 * so nothing is cleared on a guess.
 */
export const transferCarriesEffect = (a?: Account['group'], b?: Account['group']): boolean =>
  a === undefined || b === undefined
  || (a === 'cash' && (b === 'loan' || b === 'tracking')) || (b === 'cash' && (a === 'loan' || a === 'tracking'));

/**
 * Whether the add or edit row on an account of this group may be saved with an empty Category box: only for a plain
 * row on a loan, which has no budget effect (SPEC 2.4). `editing` is the stored row being edited, if any: when it is
 * a transfer, an empty box is unanswered, never "make it a plain row". Mirrors the server's
 * `TransactionRules.TakesNoCategory` and `TransactionShape` only so the row does not refuse what the server accepts;
 * the server remains the judge.
 */
export const plainRowTakesNoCategory = (group?: Account['group'], editing?: Pick<Transaction, 'transferAccountId'>): boolean =>
  group === 'loan' && !editing?.transferAccountId;

/**
 * Every leaf category, Unallocated (income), Split, and a transfer to each other open account. Every answer has its
 * own label, case ignored, so the box's text can never mean two things: Unallocated, Split and the transfers keep
 * their words, and a category whose name matches one of them or another category's is shown with its group.
 */
export function entryOptions(categories: CategoryChoiceSource[], accounts: Account[], accountId: string): EntryOption[] {
  const here = accounts.find((a) => a.id === accountId);
  const used = new Set<string>();
  const labels = new Map<CategoryChoiceSource, string>();
  for (const c of categories) if (c.unallocated) labels.set(c, claimLabel(used, c.label, undefined, false));
  const split: EntryOption = { label: claimLabel(used, L.split, undefined, false), choice: { kind: 'split' } };
  const transfers = accounts.filter((a) => a.id !== accountId && !a.isClosed).map((a): EntryOption => ({
    label: claimLabel(used, transferLabel(a.name), undefined, false), choice: { kind: 'transfer', accountId: a.id }, carriesEffect: transferCarriesEffect(here?.group, a.group),
  }));
  const leaves = categories.filter((c) => !c.unallocated);
  const named = new Map<string, number>();
  for (const c of leaves) named.set(lower(c.label), (named.get(lower(c.label)) ?? 0) + 1);
  for (const c of leaves) labels.set(c, claimLabel(used, c.label, c.group, (named.get(lower(c.label)) ?? 0) > 1));
  return [
    ...categories.map((c): EntryOption => ({ label: labels.get(c) ?? c.label, choice: c.unallocated ? { kind: 'income' } : { kind: 'category', id: c.value } })),
    split,
    ...transfers,
  ];
}

/** The answer the box's text names, case ignored. Labels are unique, so there is at most one. */
export const findOption = (options: EntryOption[], text: string): EntryOption | undefined => {
  const t = lower(text.trim());
  return t ? options.find((o) => lower(o.label) === t) : undefined;
};

/** What a split line can be given: leaf categories only (income cannot be split, and a transfer is not a line). */
export const lineOptions = (options: EntryOption[]): EntryOption[] => options.filter((o) => o.choice.kind === 'category');

/**
 * A stored split line's category that the box does not offer (it is hidden), as an extra answer for the lines, so
 * the line opens showing it: "Fuel (hidden)".
 */
export function hiddenLineOptions(t: Transaction, options: EntryOption[]): EntryOption[] {
  const known = new Set(options.flatMap((o) => (o.choice.kind === 'category' ? [o.choice.id] : [])));
  const used = new Set(options.map((o) => lower(o.label)));
  const extra: EntryOption[] = [];
  for (const s of t.splits) {
    if (!s.categoryId || known.has(s.categoryId)) continue;
    known.add(s.categoryId);
    extra.push({ label: claimLabel(used, `${s.categoryName ?? 'A hidden category'} (hidden)`, undefined, false), choice: { kind: 'category', id: s.categoryId } });
  }
  return extra;
}

export const transferLabel = (accountName: string): string => `${L.transfer}: ${accountName}`;

/** What a line held when the row opened, to tell whether it was changed. */
interface LineText { category: string; memo: string; out: string; in: string }

/**
 * One split line as typed. `existing` is the figure a stored line had (a leading operator applies to it), null for
 * a new line; `initial` is its text and place when the row opened, null for a new line.
 */
export interface LineForm extends LineText { key: number; existing: Columns | null; initial: (LineText & { at: number }) | null }

let lastKey = 0;
/** A new, empty line (its key only tells React the lines apart). */
export const newLine = (category = ''): LineForm => ({ key: ++lastKey, category, memo: '', out: '', in: '', existing: null, initial: null });

/**
 * `lines` are kept while the box says something other than Split, so they come back if Split is chosen again.
 * `storedLines` is how many lines the stored split had (0 or absent for anything else).
 */
export interface EntryForm { date: IsoDate; payee: string; category: string; memo: string; out: string; in: string; lines: LineForm[]; storedLines?: number }

export interface LineEntry { categoryId: string; amountCents: number; memo: string }

/**
 * `lines` is empty unless the choice is a split whose lines are to be sent; `keepLines` says a stored split's lines
 * and amount were left as they were, so none are sent. `transferCarriesEffect` is the chosen transfer's.
 */
export interface Entry {
  date: IsoDate; payeeName: string | null; choice: Choice; memo: string; amountCents: number; lines: LineEntry[];
  keepLines: boolean; transferCarriesEffect: boolean;
}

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

/** A refusal, naming the field to mark when it is about one: the row's Category box, or (with `line`, its index) a line's. */
export interface EntryError { error: string; field?: 'category'; line?: number }

export const MISSING_CATEGORY = 'Choose a category. Use Unallocated for income, or a transfer.';

const lineIsBlank = (l: LineForm): boolean => !l.category.trim() && !l.memo.trim() && !l.out.trim() && !l.in.trim();

/**
 * A split's lines, in the order shown; a line with nothing typed in it is left out. Only what cannot become a
 * request is refused here (an amount that cannot be read, a line with no category or one not in the list). Lines
 * that do not add up are the server's to refuse. A line with a category and no amount is sent as 0.
 */
function readLines(lines: LineForm[], allowed: EntryOption[]): LineEntry[] | EntryError {
  const read: LineEntry[] = [];
  for (const [i, l] of lines.entries()) {
    if (lineIsBlank(l)) continue;
    const n = i + 1;
    const amount = readAmount(l.out.trim(), l.in.trim(), l.existing, 'line');
    if (typeof amount !== 'number') return { error: `Line ${n}: ${amount.error}` };
    if (!l.category.trim()) return { error: `Choose a category for line ${n}.`, field: 'category', line: i };
    const found = findOption(allowed, l.category);
    if (found?.choice.kind !== 'category') return { error: `Line ${n}: Choose a category from the list.`, field: 'category', line: i };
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
 * (a starting balance, a plain row on a loan). Nothing is saved when this returns an error.
 * `lineExtras` are answers only a line may take (a stored line's hidden category). A stored split whose lines and
 * amount were left as they were sends no lines, so its lines are not read at all.
 */
export function readEntry(
  f: EntryForm, options: EntryOption[], requirePayee = true, existing: Columns | null = null, requireCategory = true,
  lineExtras: EntryOption[] = [],
): Entry | EntryError {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(f.date)) return { error: 'Enter a date.' };
  const outText = f.out.trim(), inText = f.in.trim();
  if (!outText && !inText) return { error: 'Enter an amount out or in.' };
  const amountCents = readAmount(outText, inText, existing, 'row');
  if (typeof amountCents !== 'number') return amountCents;
  let found: EntryOption | undefined;
  if (f.category.trim()) {
    found = findOption(options, f.category);
    if (!found) return { error: 'Choose a category from the list.' };
  }
  const choice: Choice = found?.choice ?? { kind: 'none' };
  if (requireCategory && choice.kind === 'none') return { error: MISSING_CATEGORY, field: 'category' };
  const payee = f.payee.trim();
  if (requirePayee && choice.kind !== 'transfer' && !payee) return { error: 'Enter a payee.' };
  let lines: LineEntry[] = [];
  let keepLines = false;
  if (choice.kind === 'split') {
    keepLines = linesUnchanged(f) && existing !== null && amountCents === existing.inCents - existing.outCents;
    if (!keepLines) {
      const read = readLines(f.lines, [...lineOptions(options), ...lineExtras]);
      if ('error' in read) return read;
      lines = read;
    }
  }
  return {
    date: f.date, payeeName: choice.kind === 'transfer' || !payee ? null : payee, choice, memo: f.memo.trim(), amountCents, lines,
    keepLines, transferCarriesEffect: found?.carriesEffect ?? false,
  };
}

/** Whether a stored split's lines are all there and as they were when the row opened. */
const linesUnchanged = (f: EntryForm): boolean =>
  !!f.storedLines && f.lines.length === f.storedLines
  && f.lines.every((l, i) => l.initial !== null && l.initial.at === i && l.category === l.initial.category && l.memo === l.initial.memo && l.out === l.initial.out && l.in === l.initial.in);

/**
 * What is left to split among a split's lines: the row's amount less the lines', in cents, positive while some is
 * left and negative past it. Null while any amount cannot be read. Display arithmetic only: nothing is filled in
 * and nothing is refused because of it.
 */
export function leftToSplit(f: EntryForm, existing: Columns | null): number | null {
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

export function leftToSplitText(left: number | null): string {
  if (left === null) return 'Check the amounts';
  if (left === 0) return 'All split';
  return left > 0 ? `Left to split ${formatMoney(left)}` : `${formatMoney(-left)} over the total`;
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
 * transfer it had (a transfer's category and income may sit on either leg, so both are cleared); leaving one sends
 * an empty list of lines. Becoming a transfer with no budget effect clears the category or income the row had.
 */
export function editBody(t: Transaction, e: Entry): EditTransactionRequest {
  const body: EditTransactionRequest = {};
  if (e.date !== t.date) body.date = e.date;
  if (e.amountCents !== t.amountCents) body.amountCents = e.amountCents;
  if (e.memo !== t.memo) body.memo = e.memo;
  if (e.choice.kind !== 'transfer' && (e.payeeName ?? '') !== (t.payeeName ?? '')) body.payeeName = e.payeeName;
  const before = choiceOf(t);
  if (e.choice.kind === 'split') {
    if (before.kind === 'split' && body.amountCents === undefined && (e.keepLines || sameLines(t, e.lines))) return body;
    body.splits = splitRequests(e.lines);
    if (before.kind === 'category') body.categoryId = null;
    if (before.kind === 'income') body.isIncome = false;
    if (before.kind === 'transfer') { body.transferAccountId = null; body.categoryId = null; body.isIncome = false; }
    return body;
  }
  if (!sameChoice(before, e.choice)) {
    if (before.kind === 'split') body.splits = [];
    if (e.choice.kind === 'transfer') {
      body.transferAccountId = e.choice.accountId;
      // A transfer with no budget effect takes no category or income: clear what the row had. A transfer's may sit
      // on either leg, so leaving one clears both.
      if (!e.transferCarriesEffect && (before.kind === 'category' || before.kind === 'transfer')) body.categoryId = null;
      if (!e.transferCarriesEffect && (before.kind === 'income' || before.kind === 'transfer')) body.isIncome = false;
    } else {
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
    lines: t.splits.map((s, at) => {
      const text: LineText = {
        category: s.categoryId ? labelOf({ kind: 'category', id: s.categoryId }) : '', memo: s.memo,
        out: s.amountCents < 0 ? centsToEntry(-s.amountCents) : '', in: s.amountCents > 0 ? centsToEntry(s.amountCents) : '',
      };
      return { ...newLine(), ...text, existing: columnsOf(s), initial: { ...text, at } };
    }),
    storedLines: t.splits.length,
  };
}

/** The label an option list gives a choice, or '' for none. */
export function labelFor(options: EntryOption[], c: Choice): string {
  return c.kind === 'none' ? '' : options.find((o) => sameChoice(o.choice, c))?.label ?? '';
}
