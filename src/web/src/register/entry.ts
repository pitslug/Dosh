// The register's add and edit row: what the user typed, read into a request.
// Pure, so the rules are tested without a browser.
import type { Account, CreateTransactionRequest, EditTransactionRequest, IsoDate, SplitRequest, TransactionBase, TransferCategory, UsedCategory } from '../api/types';
import { DATE_ENTRY_HELP, numericDate, parseDateEntry } from '../dates';
import { L } from '../labels';
import { centsToEntry, formatMoney, parseAmountEntry } from '../money';

/** Where a transaction's money goes, as the Category box says. A split's money goes to its lines. */
export type Choice =
  | { kind: 'category'; id: string }
  | { kind: 'income' }
  | { kind: 'split' }
  | { kind: 'none' };

/** An answer in the Category box. */
export interface EntryOption { label: string; choice: Choice }

/** A category as the Category box is given it; `group` names it when its own name is taken. */
export interface CategoryChoiceSource { value: string; label: string; unallocated?: boolean; group?: string }

/**
 * The account a transfer goes to. `carriesEffect`: it has a budget effect (cash with a loan or tracking account,
 * SPEC 2.4). `payment`: cash with a card or a loan, from either side, listed as "Payment: {account}" (owner, 1 December
 * 2026). A payment's category is fixed (owner, 4 December 2026): `fixedCategoryId` is the card's or loan's payment
 * category, shown greyed as words and never sent (a card leg carries it; the server sets a loan payment's, a payment into
 * the loan and a redraw alike). Only a transfer with a tracking account takes a category chosen in the box.
 */
export interface TransferTarget { accountId: string; carriesEffect: boolean; payment: boolean; fixedCategoryId: string | null }

/** Whether a transfer's Category box is shown and read: it carries a budget effect and is not a payment (a tracking account's). */
export const choosesCategory = (t: TransferTarget): boolean => t.carriesEffect && !t.payment;

/**
 * An answer in the Payee box: a transfer to another account, or a saved payee (by its own name) with the categories used
 * with it (`usedCategories`, the server's Suggested list, SPEC 4.12) and the category set for it (`lastCategoryId`).
 */
export interface PayeeOption { label: string; transfer?: TransferTarget; payee?: { name: string; lastCategoryId: string | null; usedCategories: UsedCategory[] } }

/** A saved payee as the Payee box is given it. */
export interface PayeeSource { name: string; lastCategoryId?: string | null; usedCategories?: UsedCategory[] }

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
 * only to choose which fields an edit clears and whether the Category box is shown; the server remains the judge. An
 * unknown group may carry an effect, so nothing is cleared on a guess.
 */
export const transferCarriesEffect = (a?: Account['group'], b?: Account['group']): boolean =>
  a === undefined || b === undefined
  || (a === 'cash' && (b === 'loan' || b === 'tracking')) || (b === 'cash' && (a === 'loan' || a === 'tracking'));

/** Whether a transfer between these groups is a payment: cash with a card or a loan, from either side. */
export const isPaymentPair = (a?: Account['group'], b?: Account['group']): boolean =>
  (a === 'cash' && (b === 'credit' || b === 'loan')) || (b === 'cash' && (a === 'credit' || a === 'loan'));

/**
 * Whether the add or edit row on an account of this group may be saved with an empty Category box: only for a plain
 * row on a loan, which has no budget effect (SPEC 2.4). A transfer chosen in Payee follows its own rule in
 * `readEntry` (a transfer with cash asks for a category from either side), and a stored transfer is never made a
 * plain row by an emptied box: an emptied Payee box is refused. The client's one copy of the server's
 * `TransactionRules.PlainRowTakesNoCategory` (the fixtures use it too), kept only so the row does not refuse what the
 * server accepts; the server remains the judge. Pinned to the server by `plainRowTakesNoCategory.cases.json`.
 */
export const plainRowTakesNoCategory = (group?: Account['group']): boolean => group === 'loan';

/**
 * Every leaf category, Unallocated (income) and Split. A transfer is chosen in the Payee box (`payeeOptions`), never
 * here. Every answer has its own label, case ignored, so the box's text can never mean two things: Unallocated and
 * Split keep their words, and a category whose name matches one of them or another category's is shown with its group.
 */
export function entryOptions(categories: CategoryChoiceSource[]): EntryOption[] {
  const used = new Set<string>();
  const labels = new Map<CategoryChoiceSource, string>();
  for (const c of categories) if (c.unallocated) labels.set(c, claimLabel(used, c.label, undefined, false));
  const split: EntryOption = { label: claimLabel(used, L.split, undefined, false), choice: { kind: 'split' } };
  const leaves = categories.filter((c) => !c.unallocated);
  const named = new Map<string, number>();
  for (const c of leaves) named.set(lower(c.label), (named.get(lower(c.label)) ?? 0) + 1);
  for (const c of leaves) labels.set(c, claimLabel(used, c.label, c.group, (named.get(lower(c.label)) ?? 0) > 1));
  return [
    ...categories.map((c): EntryOption => ({ label: labels.get(c) ?? c.label, choice: c.unallocated ? { kind: 'income' } : { kind: 'category', id: c.value } })),
    split,
  ];
}

/**
 * The Payee box's answers: a payment to each card and loan (from a card or loan, to each cash account), "Payment: Home
 * loan", then a transfer to each other open account, "Transfer: Bills account", each in account order, then the saved
 * payees. Every label is unique, case ignored: a saved payee named like a payment or transfer is "Name (payee)".
 * `include` is the account of the transfer being edited, offered even when closed; `offerTransfers` is false on a
 * starting balance.
 */
export function payeeOptions(
  accounts: Account[], accountId: string, payees: PayeeSource[], { include, offerTransfers = true }: { include?: string | null; offerTransfers?: boolean } = {},
): PayeeOption[] {
  const here = accounts.find((a) => a.id === accountId);
  const used = new Set<string>();
  const others = !offerTransfers ? [] : accounts.filter((a) => a.id !== accountId && (!a.isClosed || a.id === include));
  const paid = (a: Account) => isPaymentPair(here?.group, a.group);
  const transfers = [...others.filter(paid), ...others.filter((a) => !paid(a))].map((a): PayeeOption => {
    const payment = paid(a);
    // The card or loan of a payment: whichever side is not the cash account.
    const paidAccount = !payment ? undefined : here?.group === 'cash' ? a : here;
    return {
      label: claimLabel(used, payment ? paymentLabel(a.name) : transferLabel(a.name), undefined, false),
      transfer: { accountId: a.id, carriesEffect: transferCarriesEffect(here?.group, a.group), payment, fixedCategoryId: paidAccount?.paymentCategoryId ?? null },
    };
  });
  const transferLabels = new Set(used);
  const saved = payees.map((p): PayeeOption => ({
    label: claimLabel(used, p.name, 'payee', transferLabels.has(lower(p.name))),
    payee: { name: p.name, lastCategoryId: p.lastCategoryId ?? null, usedCategories: p.usedCategories ?? [] },
  }));
  return [...transfers, ...saved];
}

/**
 * The Category box's Suggested answers for a saved payee (owner, 1 December 2026): the categories used with it, in the
 * server's order (most used, then most recent), income as Unallocated; then the category set for it in Budget settings
 * (`lastCategoryId`) if it is not among them. Only answers the box offers (`options`) are kept, so a hidden category is
 * never suggested. The first is what choosing the payee fills in.
 */
export function suggestedOptions(payee: PayeeOption['payee'] | undefined, options: EntryOption[]): EntryOption[] {
  if (!payee) return [];
  const choices: Choice[] = payee.usedCategories.map((u): Choice => (u.categoryId === null ? { kind: 'income' } : { kind: 'category', id: u.categoryId }));
  if (payee.lastCategoryId) choices.push({ kind: 'category', id: payee.lastCategoryId });
  const out: EntryOption[] = [];
  for (const c of choices) {
    const o = options.find((x) => sameChoice(x.choice, c));
    if (o && !out.includes(o)) out.push(o);
  }
  return out;
}

/** The answer the box's text names, case ignored. Labels are unique, so there is at most one. */
export const findOption = <T extends { label: string }>(options: T[], text: string): T | undefined => {
  const t = lower(text.trim());
  return t ? options.find((o) => lower(o.label) === t) : undefined;
};

/**
 * Whether Payee text that names no answer begins like a payment or transfer ("Payment:" or "Transfer:", case ignored).
 * It is refused rather than saved as a new payee of that name: the person meant an account and mistyped it.
 */
export const looksLikeTransfer = (text: string): boolean =>
  [L.payment, L.transfer].some((word) => lower(text.trim()).startsWith(lower(`${word}:`)));

/** The Payee box's text for a stored transaction: its transfer's label, or its payee's (qualified if it must be). */
export function payeeTextFor(options: PayeeOption[], t: Pick<TransactionBase, 'payeeName' | 'transferAccountId'> & { loneLeg?: boolean }): string {
  // A lone leg opens as the ordinary row it is (owner, 5 December 2026): its own payee, or none.
  const found = t.transferAccountId && !t.loneLeg
    ? options.find((o) => o.transfer?.accountId === t.transferAccountId)
    : options.find((o) => o.payee !== undefined && o.payee.name === t.payeeName);
  return found?.label ?? t.payeeName ?? '';
}
/** What a split line can be given: leaf categories only (income cannot be split, and a transfer is not a line). */
export const lineOptions = (options: EntryOption[]): EntryOption[] => options.filter((o) => o.choice.kind === 'category');

/** A category's full name by id ("Living: Fuel"), where it is known. */
export type NameOf = (id: string) => string | undefined;

/**
 * A stored split line's category that the box does not offer (it is hidden), as an extra answer for the lines, so
 * the line opens showing it, in full where `nameOf` knows it: "Living: Fuel (hidden)".
 */
export function hiddenLineOptions(t: TransactionBase, options: EntryOption[], nameOf: NameOf = () => undefined): EntryOption[] {
  const known = new Set(options.flatMap((o) => (o.choice.kind === 'category' ? [o.choice.id] : [])));
  const used = new Set(options.map((o) => lower(o.label)));
  const extra: EntryOption[] = [];
  for (const s of t.splits) {
    if (!s.categoryId || known.has(s.categoryId)) continue;
    known.add(s.categoryId);
    extra.push({ label: claimLabel(used, `${nameOf(s.categoryId) ?? s.categoryName ?? 'A hidden category'} (hidden)`, undefined, false), choice: { kind: 'category', id: s.categoryId } });
  }
  return extra;
}

/**
 * A stored row's own category that the box does not offer (it is hidden: a closed card's or loan's payment category,
 * or any category hidden by hand), as an extra answer for that row only, so the row opens showing it and a save that
 * leaves it alone sends nothing about it, in full where `nameOf` knows it: "Living: Fuel (hidden)", "Car loan (hidden)". A transfer's is read from `transferCategory`, on either
 * leg. Empty for anything else: a category the box offers, income, a split (its lines have `hiddenLineOptions`), no
 * category, or a card payment's fixed category.
 */
export function hiddenRowOptions(t: TransactionBase, options: EntryOption[], nameOf: NameOf = () => undefined): EntryOption[] {
  const c = choiceOf(t);
  if (c.kind !== 'category' || options.some((o) => sameChoice(o.choice, c))) return [];
  const name = nameOf(c.id) ?? (t.transferAccountId && !t.loneLeg ? t.transferCategory?.categoryName : t.categoryName) ?? 'A hidden category';
  return [{ label: claimLabel(new Set(options.map((o) => lower(o.label))), `${name} (hidden)`, undefined, false), choice: c }];
}

export const transferLabel = (accountName: string): string => `${L.transfer}: ${accountName}`;

/**
 * The line beneath a lone leg's edit row (owner, 5 December 2026): what it is and what answers it. `answer` is the Payee box's
 * answer for its account ("Transfer: Savings", "Payment: Credit card"), which makes the transfer whole.
 */
export const loneLegNote = (answer: string): string =>
  `The other side of this transfer is missing, so it counts as an ordinary transaction. Choose a category for it, or choose ${answer} in Payee to make the transfer whole.`;
export const paymentLabel = (accountName: string): string => `${L.payment}: ${accountName}`;

type StoredPayment = Pick<TransactionBase, 'transferAccountId' | 'transferCategory'>;

/** A stored payment's fixed effect, while Payee still names its account; null otherwise. */
const storedEffect = (transfer: TransferTarget, stored: StoredPayment | undefined) =>
  stored?.transferAccountId === transfer.accountId && stored.transferCategory?.fixed ? stored.transferCategory : null;

/** What a stored effect is called: its category's name, Unallocated for income, or '' for nothing. */
const effectText = (e: { categoryId: string | null; categoryName: string | null; isIncome: boolean }, nameOf: (c: Choice) => string): string =>
  e.categoryId ? e.categoryName ?? nameOf({ kind: 'category', id: e.categoryId }) : e.isIncome ? nameOf({ kind: 'income' }) : '';

/**
 * The greyed words in a payment's Category cell (owner, 4 December 2026), or null for anything else: what Save stores, never
 * worked out here. A stored payment to the same account shows the category the server says a hand write stores
 * (`onWriteCategoryId`, review B2), or, where a write keeps what is stored (a reconciled cash leg, a closed loan), what it holds:
 * its category's name, Unallocated for income, '' for nothing. A new payment, or one moved to another account, shows the card's
 * or loan's payment category. `nameOf` gives a category's label.
 */
export function fixedCategoryText(transfer: TransferTarget | undefined, stored: StoredPayment | undefined, nameOf: (c: Choice) => string): string | null {
  if (!transfer?.payment) return null;
  const effect = storedEffect(transfer, stored);
  if (effect?.onWriteCategoryId) return effect.onWriteCategoryName ?? nameOf({ kind: 'category', id: effect.onWriteCategoryId });
  if (effect) return effectText(effect, nameOf);
  return transfer.fixedCategoryId ? nameOf({ kind: 'category', id: transfer.fixedCategoryId }) || null : null;
}

/**
 * The line under the edit row when Save changes a stored loan payment's category (review B2): "Was Unallocated. Save gives
 * it Home loan." ("Had no category." for one holding nothing). Null when the server says a write keeps what is stored, when
 * it already holds that category, and for anything but a stored payment to the same account.
 */
export function fixedCategoryNote(transfer: TransferTarget | undefined, stored: StoredPayment | undefined, nameOf: (c: Choice) => string): string | null {
  const effect = transfer?.payment ? storedEffect(transfer, stored) : null;
  return effect?.onWriteCategoryId ? changeNote(effect, effect.onWriteCategoryId, effect.onWriteCategoryName, nameOf) : null;
}

/**
 * The same line for a reconciled loan payment opened by Change category (review A3), whose Save names the loan's payment
 * category (`transferCategory.paymentCategoryId`): null when it already holds it, and for anything but a loan payment.
 */
export function reconciledPaymentNote(stored: StoredPayment, nameOf: (c: Choice) => string): string | null {
  const effect = stored.transferCategory?.fixed ? stored.transferCategory : null;
  return effect?.paymentCategoryId ? changeNote(effect, effect.paymentCategoryId, effect.paymentCategoryName, nameOf) : null;
}

/** "Was X. Save gives it Y." for a stored effect that Save changes to category `to`; null when it already holds it. */
function changeNote(effect: TransferCategory, to: string, toName: string | null, nameOf: (c: Choice) => string): string | null {
  if (effect.categoryId === to && !effect.isIncome) return null;
  const was = effectText(effect, nameOf);
  return `${was ? `Was ${was}.` : 'Had no category.'} Save gives it ${toName ?? nameOf({ kind: 'category', id: to })}.`;
}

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
 * `date` is the Date box's text (dd/mm/yyyy, read with `parseDateEntry`). `lines` are kept while the box says something
 * other than Split, so they come back if Split is chosen again. `storedLines` is how many lines the stored split had (0 or
 * absent for anything else).
 */
export interface EntryForm { date: string; payee: string; category: string; memo: string; out: string; in: string; lines: LineForm[]; storedLines?: number }

export interface LineEntry { categoryId: string; amountCents: number; memo: string }

/**
 * `transfer` is the account chosen in the Payee box, or null for an ordinary row. `choice` is the Category box's
 * answer ('none' on a transfer with no budget effect, whose box is not shown). `lines` is empty unless the choice is a
 * split whose lines are to be sent; `keepLines` says a stored split's lines and amount were left as they were, so
 * none are sent.
 */
export interface Entry {
  date: IsoDate; payeeName: string | null; transfer: TransferTarget | null; choice: Choice; memo: string; amountCents: number; lines: LineEntry[];
  keepLines: boolean;
}

/** The Out and In figures an existing row had, as positive cents (one of them is 0). */
export interface Columns { outCents: number; inCents: number }

export const columnsOf = (t: Pick<TransactionBase, 'amountCents'>): Columns =>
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

/**
 * A refusal, naming the field to mark when it is about one: the row's Payee or Category box, or (with `line`, its
 * index) a line's Category box.
 */
export interface EntryError { error: string; field?: 'category' | 'payee'; line?: number }

export const MISSING_CATEGORY = 'Choose a category. Use Unallocated for income. For a transfer, choose the account in Payee.';
export const CHOOSE_TRANSFER_ACCOUNT = 'Choose the account from the list.';
export const CHOOSE_EXISTING_PAYEE = 'Choose a payee or an account from the list.';
export const TRANSFER_NOT_SPLIT = 'A transfer cannot be split.';
export const MISSING_TRANSFER_CATEGORY = 'Choose a category for this transfer.';

/**
 * What the row knows beyond the Category box: the Payee box's answers (`payeeOptions`). `payeeMustExist` is set on a
 * stored transfer: Payee text that would make a new payee is refused, so a stray keystroke never unlinks it; choosing
 * an existing payee (or another transfer) still does.
 */
export interface RowContext { payees?: PayeeOption[]; payeeMustExist?: boolean; today?: Date }

/** A line with nothing typed in it, which is left out when the row is read. */
export const lineIsBlank = (l: LineForm): boolean => !l.category.trim() && !l.memo.trim() && !l.out.trim() && !l.in.trim();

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
 * (a leading operator applies to them) and null for a new row. The Payee box's
 * text is read only through `row.payees`: a transfer to another account, a saved
 * payee, or a new payee's name (refused when it begins like a transfer). A new
 * row, or a stored transfer (`requirePayee`), needs a payee unless it is a
 * transfer; an existing one may have none (a starting or balancing row).
 * Everything needs a category (SPEC 3): Unallocated counts for income, and a
 * split's lines carry theirs; `requireCategory` is false only for rows the server
 * lets stand without one (a starting balance, a plain row on a loan). A transfer
 * with no budget effect takes none and its box is ignored; one that carries an
 * effect needs one from either side (the server puts it on the cash leg), stored
 * or new, and is never a split.
 * A payment (cash with a card or a loan) takes no category from the box: its category is fixed.
 * Nothing is saved when this returns an error.
 * `lineExtras` are answers only a line may take (a stored line's hidden category). A stored split whose lines and
 * amount were left as they were sends no lines, so its lines are not read at all.
 */
export function readEntry(
  f: EntryForm, options: EntryOption[], requirePayee = true, existing: Columns | null = null, requireCategory = true,
  lineExtras: EntryOption[] = [], row: RowContext = {},
): Entry | EntryError {
  // A date the box cannot read is refused in plain words; dd/mm is a day in today's year (mockups/register.html).
  const date = parseDateEntry(f.date, row.today ?? new Date());
  if (!date) return { error: DATE_ENTRY_HELP };
  const outText = f.out.trim(), inText = f.in.trim();
  if (!outText && !inText) return { error: 'Enter an amount out or in.' };
  const amountCents = readAmount(outText, inText, existing, 'row');
  if (typeof amountCents !== 'number') return amountCents;
  const payeeText = f.payee.trim();
  const named = findOption(row.payees ?? [], payeeText);
  if (payeeText && !named && looksLikeTransfer(payeeText)) return { error: CHOOSE_TRANSFER_ACCOUNT, field: 'payee' };
  if (payeeText && !named && row.payeeMustExist) return { error: CHOOSE_EXISTING_PAYEE, field: 'payee' };
  const transfer = named?.transfer ?? null;
  let found: EntryOption | undefined;
  if ((!transfer || choosesCategory(transfer)) && f.category.trim()) {
    found = findOption(options, f.category);
    if (!found) return { error: 'Choose a category from the list.' };
  }
  const choice: Choice = found?.choice ?? { kind: 'none' };
  if (transfer && choice.kind === 'split') return { error: TRANSFER_NOT_SPLIT, field: 'category' };
  if (transfer ? choosesCategory(transfer) && choice.kind === 'none' : requireCategory && choice.kind === 'none') {
    return { error: transfer ? MISSING_TRANSFER_CATEGORY : MISSING_CATEGORY, field: 'category' };
  }
  const payee = named?.payee?.name ?? payeeText;
  if (requirePayee && !transfer && !payee) return { error: 'Enter a payee.', field: 'payee' };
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
  return { date, payeeName: transfer || !payee ? null : payee, transfer, choice, memo: f.memo.trim(), amountCents, lines, keepLines };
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
  if (e.transfer) body.transferAccountId = e.transfer.accountId;
  if (e.choice.kind === 'split') body.splits = splitRequests(e.lines);
  return body;
}

/**
 * What the Category box says for a stored row. A transfer's budget effect is read from `transferCategory`, which the
 * server sends on both legs whichever leg stores it (SPEC 4.4); a payment's fixed category (a card's or a loan's) is not a
 * choice.
 */
const choiceOf = (t: TransactionBase): Choice => {
  if (t.splits.length) return { kind: 'split' };
  const whole = !!t.transferAccountId && !t.loneLeg;
  const effect = whole ? t.transferCategory : t;
  if (!effect || (whole && t.transferCategory?.fixed)) return { kind: 'none' };
  return effect.categoryId ? { kind: 'category', id: effect.categoryId } : effect.isIncome ? { kind: 'income' } : { kind: 'none' };
};

const sameChoice = (a: Choice, b: Choice): boolean => JSON.stringify(a) === JSON.stringify(b);

/** Lines compared in order, by category, amount and memo. */
const sameLines = (t: TransactionBase, lines: LineEntry[]): boolean =>
  t.splits.length === lines.length
  && t.splits.every((s, i) => {
    const l = lines[i];
    return l !== undefined && s.categoryId === l.categoryId && s.amountCents === l.amountCents && s.memo === l.memo;
  });

/**
 * PATCH /transactions/{id}: only what changed. The Payee box decides whether the row is a transfer: a change of
 * account sends `transferAccountId` (null when it becomes an ordinary row, which then sends its payee); becoming a
 * transfer sends no payee, since the server takes a transfer's away. A split sends its lines only when they or the
 * amount changed, so an edit to its date, payee or note keeps the stored lines. Becoming a split clears the
 * category, income or transfer it had; leaving one sends an empty list of lines. A transfer's category and income
 * is compared against `transferCategory`, the same on both legs, and a change sent from either leg lands on the cash
 * leg. Leaving a transfer (for a split, a transfer with no budget effect, or an ordinary row with an empty box) clears
 * both legs' fields. Becoming a transfer with no budget effect clears the category or income the row had. A loan payment
 * sends nothing about its category: the server gives it the loan's payment category.
 */
export function editBody(t: TransactionBase, e: Entry): EditTransactionRequest {
  const body: EditTransactionRequest = {};
  if (e.date !== t.date) body.date = e.date;
  if (e.amountCents !== t.amountCents) body.amountCents = e.amountCents;
  if (e.memo !== t.memo) body.memo = e.memo;
  if (!e.transfer && (e.payeeName ?? '') !== (t.payeeName ?? '')) body.payeeName = e.payeeName;
  const before = choiceOf(t);
  // A lone leg is the ordinary row it is (owner, 5 December 2026): naming its account again makes the transfer whole, so it is
  // sent even though it is the account the row names; a payee named makes it an ordinary row; Payee left empty leaves its stored
  // transfer alone, its category simply its own.
  const wasTransfer = t.transferAccountId !== null && !t.loneLeg;
  const to = e.transfer?.accountId ?? null;
  const transferChanged = t.loneLeg ? to !== null || !!e.payeeName : to !== t.transferAccountId;
  if (transferChanged) body.transferAccountId = to;
  if (e.choice.kind === 'split') {
    if (before.kind === 'split' && body.amountCents === undefined && (e.keepLines || sameLines(t, e.lines))) return body;
    body.splits = splitRequests(e.lines);
    if (before.kind === 'category' || wasTransfer) body.categoryId = null;
    if (before.kind === 'income' || wasTransfer) body.isIncome = false;
    return body;
  }
  if (before.kind === 'split') body.splits = [];
  if (e.transfer && !e.transfer.carriesEffect) {
    // A transfer with no budget effect takes no category or income: clear what the row had when it becomes one.
    if (transferChanged && (before.kind === 'category' || wasTransfer)) body.categoryId = null;
    if (transferChanged && (before.kind === 'income' || wasTransfer)) body.isIncome = false;
    return body;
  }
  if (e.choice.kind === 'none') {
    // A loan payment's box is not read, so its choice is none: nothing is sent for its category, which the server sets to
    // the loan's payment category (owner, 4 December 2026), a stored one with another category or income included.
    if (e.transfer) return body;
    if (!sameChoice(before, e.choice) || wasTransfer) {
      body.categoryId = null;
      if (before.kind === 'income' || wasTransfer) body.isIncome = false;
    }
    return body;
  }
  if (!sameChoice(before, e.choice)) {
    if (e.choice.kind === 'category') body.categoryId = e.choice.id;
    if (e.choice.kind === 'income') body.isIncome = true;
  }
  return body;
}

/**
 * The edit row's starting text for a transaction. `payee` is the Payee box's text for it (`payeeTextFor`: a
 * transfer's label, or the payee's). A split's lines are labelled as its Category box would label them.
 */
export function formFromTransaction(t: TransactionBase, labelOf: (c: Choice) => string, payee: string = t.payeeName ?? ''): EntryForm {
  return {
    date: numericDate(t.date), payee, category: labelOf(choiceOf(t)), memo: t.memo,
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
