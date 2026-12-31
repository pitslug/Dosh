import { useEffect, useId, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { ApiError, errorText } from '../../api';
import type { Account, AllocationMoves, CategoryGroup, EditTransactionRequest, IsoDate, Payee, TransactionBase } from '../../api/types';
import type { RegisterLayout } from '../../register/columns';
import { ACCOUNT_GROUP_LABEL } from '../../labels';
import { today } from '../../clock';
import { DATE_ENTRY_HELP, numericDate, parseIso, toIsoMonth } from '../../dates';
import {
  CHOOSE_TRANSFER_ACCOUNT, choosesCategory, columnsOf, createBody, editBody, findOption, fixedCategoryNote, fixedCategoryText, formFromTransaction, reconciledPaymentNote, hiddenLineOptions, hiddenRowOptions, labelFor, leftToSplit, lineIsBlank, lineOptions, loneLegNote,
  newLine, payeeOptions, payeeTextFor, plainRowTakesNoCategory, readEntry, suggestedOptions,
  type Choice, type EntryForm, type EntryOption,
} from '../../register/entry';
import { movesWords } from '../../register/allocationMoves';
import { categoryNames, categorySections, matchesQuery, payeeSections, type ListSection } from '../../register/lists';
import { keys as queryKeys } from '../../queries';
import { isWholeTransfer, RECONCILED_LOCKED, reconciledPaymentChanges, type EntryField, type EntryFocus } from '../../register/logic';
import { MOVE_ALLOCATIONS_TEXT, UNDO_TEXT } from '../../labels';
import { appliedWords, paymentLearnedWords, ruleMadeWords, withWords } from './useRegisterActions';
import { DateBox } from './DateBox';
import { EntryCombo } from './EntryCombo';
import { SplitLines, type LineField } from './SplitLines';
import { StatePicture } from './StatePicture';
import { holdRepeat } from '../../ui/heldKeys';

/** Where the row that Save & Add opens starts: on the date, and in the account, of the one just saved. */
export interface NextEntry { date: IsoDate; accountId: string }

/** A split line's box, by its key: Category, Note, Out or In. */
const lineBox = (key: number, field: LineField) =>
  field === 'category' ? `[data-line="${key}"]` : `[data-line-${field}="${key}"]`;
/**
 * The edit row's text boxes in order, as drawn: Date, Payee, Category, Note, Out, In, then each split line's. A box
 * whose column is not shown (Note while notes are hidden, or at phone width) is left out, so Enter never stops there.
 */
function entryBoxes(body: Element | null | undefined): HTMLInputElement[] {
  return [...(body?.querySelectorAll<HTMLInputElement>('tr.editing input:not([type=checkbox])') ?? [])].filter((el) => {
    const cell = el.closest('td');
    if (!cell) return true;
    if (cell.cellIndex === 5 && el.closest('table')?.classList.contains('no-note')) return false;
    return getComputedStyle(cell).display !== 'none';
  });
}
/**
 * The box after `el` in the edit row, as drawn now: the one rule for where Enter and a choice in a list move on to, so
 * the two never disagree (a hidden Note is skipped by both). Null after the last box.
 */
function nextBoxAfter(el: HTMLElement): HTMLInputElement | null {
  const boxes = entryBoxes(el.closest('tbody'));
  const at = boxes.indexOf(el as HTMLInputElement);
  return at < 0 ? null : boxes[at + 1] ?? null;
}
import type { useRegisterActions } from './useRegisterActions';

/** Words in the edit row's place of a box, cut short like an idle row's text, with the whole text as their title. */
const wordsOf = (text: string) => <span className="words" title={text || undefined}>{text}</span>;

/**
 * The row for adding a transaction, or editing one in place. The Payee box offers a
 * payment to each card and loan, then a transfer to each other account, then payees
 * used before as you type; choosing a payee fills in the category it last had (brief
 * 5.2), except on a split; a transfer fills in nothing. A payment (cash with a card or
 * a loan) shows its fixed category greyed as words, never a box (owner, 4 December 2026:
 * a loan payment always takes the loan's payment category, which the server sets); a
 * transfer with no budget effect shows a note in place of the Category box; one with a
 * tracking account keeps the box, showing what the server reports on either leg
 * (SPEC 2.4, 4.4). Choosing Split in the Category box opens its lines beneath the
 * row (SplitLines). Enter saves, Escape cancels. It opens with `focusField`'s box focused and its text selected, or
 * Payee's where that box is not shown (a payment's or transfer's Category) or none is named; `focusField` may name a split
 * line's box. `template` (Duplicate) fills a new row from a stored one, dated today; nothing is written until Save, and
 * only what a new row sends is sent. `startSplit` (the row menu's Split, owner 2 December 2026) opens a stored row already
 * a split: its category, if it has one, on the first line with the whole amount, a second line empty, the focus in the
 * second line's Category box.
 *
 * On All accounts (`layout` 'all', owner 2 December 2026; mockups/all-accounts.html) an Account cell follows Date: a new
 * row's is an Account box (`accountId` is where it starts, '' for none, and the focus starts there while it is empty), a
 * stored row's names its account in words. A reconciled row opens like any other (owner, 8 December 2026): Save sends its
 * change, and when the server refuses it because it changes a field the reconcile locks (`reconciled_locked`), `onLocked`
 * asks in the bar above the list whether to unlock and save; its yes sends the same change with `unlock: true`.
 */
export function EntryRow({ accountId: givenAccountId, accounts, groups, options: allOptions, transaction: openedFrom, template, actions, focusField = null, startSplit = false, showNote = true, startDate, onDone, layout = 'account', onLocked, onLockedGone, inert = false, inertNote }: {
  accountId: string; accounts: Account[]; groups: CategoryGroup[]; options: EntryOption[]; transaction?: TransactionBase; template?: TransactionBase;
  actions: ReturnType<typeof useRegisterActions>; focusField?: EntryFocus | null; startSplit?: boolean; showNote?: boolean;
  /** The day a new row starts on: the row's before it, when Save & Add opened this one; otherwise today. */
  startDate?: IsoDate;
  /** The row is finished with: `saved` is what was written, if anything; `next` is where another new row starts (Save & Add). */
  onDone: (saved?: TransactionBase, next?: NextEntry) => void;
  layout?: RegisterLayout;
  /**
   * Save was refused with `reconciled_locked`: `words` are the server's; `send` saves the same change with `unlock: true`;
   * `onKeep` is called when the question closes unanswered (Cancel), the row staying open with what was typed.
   */
  onLocked?: (words: string, send: () => Promise<unknown>, onKeep: () => void) => void;
  /** The form changed or the row closed after `onLocked` asked: the question is about values no longer shown, so it goes. */
  onLockedGone?: () => void;
  /** The list's rows are borrowed while a new read loads: Save waits until they land (`aria-disabled`). */
  inert?: boolean;
  /** Why Save waits, said beside it once Save is pressed while inert; without it Save does nothing silently. */
  inertNote?: string;
}) {
  // The row as it was when it opened (owner, 3 December 2026): the form is filled from it and Save diffs against it, never
  // against whatever a later read lands underneath, so a field the person did not touch is never sent.
  const [transaction] = useState(openedFrom);
  const all = layout === 'all';
  // The account a new row on All accounts goes to, chosen in its Account box; elsewhere the row's own or the register's.
  const choosesAccount = all && !transaction;
  const [accountText, setAccountText] = useState(() => accounts.find((a) => a.id === givenAccountId)?.name ?? '');
  const [chosenAccount, setChosenAccount] = useState(givenAccountId);
  const accountId = choosesAccount ? chosenAccount : givenAccountId;
  const accountGroup = accounts.find((a) => a.id === accountId)?.group;
  // A starting balance has only a date, an amount and a memo, so it is not offered Split or a transfer.
  const offered = useMemo(
    () => (transaction?.isStartingBalance ? allOptions.filter((o) => o.choice.kind !== 'split') : allOptions), [allOptions, transaction?.isStartingBalance]);
  // A stored row on a hidden category opens showing it, as an extra answer on this row only, so a save that leaves the
  // box alone never meets an empty, required box. Auto-fills read `offered`, so they never fill a hidden category.
  const names = useMemo(() => categoryNames(groups), [groups]);
  // The row the box's text comes from: the one being edited, or the one being duplicated.
  const source = transaction ?? template;
  const options = useMemo(() => (source ? [...offered, ...hiddenRowOptions(source, offered, (c) => names.get(c))] : offered), [source, offered, names]);
  // A stored split line on a hidden category opens showing it, as an extra answer for the lines only.
  const extras = useMemo(() => (source ? hiddenLineOptions(source, options, (c) => names.get(c)) : []), [source, options, names]);
  // Every saved payee the box has been given while the row is open, the row's own first, so an answer stays an answer
  // after the search moves on (a "Name (payee)" label searches for nothing). A provisional payee (SPEC 4.12) is an answer
  // only this way, since no search offers it: so a waiting row from the bank feed never reads its payee as new.
  const [known, setKnown] = useState<Payee[]>(() =>
    source?.payeeName && source.payeeId ? [{ id: source.payeeId, name: source.payeeName, categoryChoice: 'mostUsed', usedCategories: [] }] : []);
  const payeeOpts = useMemo(() => payeeOptions(accounts, accountId, known, { include: source?.transferAccountId, offerTransfers: !!accountId && !source?.isStartingBalance }),
    [accounts, accountId, known, source?.transferAccountId, source?.isStartingBalance]);
  // Opened as a split from the row menu: only where Split is an answer (the menu does not offer it on a transfer, a
  // starting balance or a split).
  const splitAnswer = options.find((o) => o.choice.kind === 'split');
  const openAsSplit = startSplit && !!transaction && !!splitAnswer && !isWholeTransfer(transaction) && !transaction.splits.length;
  // A stored transfer keeps needing an account or an existing payee in Payee; a lone leg is the ordinary row it is (owner, 5 December 2026).
  const storedTransfer = !!transaction && isWholeTransfer(transaction);
  const [f, setF] = useState<EntryForm>(() => {
    if (!source) return { date: numericDate(startDate ? parseIso(startDate) : today()), payee: '', category: '', memo: '', out: '', in: '', lines: [] };
    const form = formFromTransaction(source, (c) => labelFor([...options, ...extras], c), payeeTextFor(payeeOpts, source));
    if (openAsSplit && splitAnswer) {
      // The row's category (a line takes no Unallocated) goes on the first line with the whole amount.
      const first = source.categoryId ? labelFor(options, { kind: 'category', id: source.categoryId }) : '';
      return { ...form, category: splitAnswer.label, lines: [{ ...newLine(first), out: form.out, in: form.in }, newLine()] };
    }
    // A duplicate is a new row: dated today, its lines new lines (no stored figures to work a sum on).
    return transaction ? form : { ...form, date: numericDate(today()), lines: form.lines.map((l) => ({ ...l, existing: null, initial: null })), storedLines: 0 };
  });
  // A refusal, found before the round trip or given by the server, shown in the row (and the box it is about marked) until the row is edited.
  const [problem, setProblem] = useState<{ text: string; field?: 'category' | 'payee' | 'date' | 'account'; line?: number } | null>(null);
  // Where the focus goes once the row is drawn again, after a choice moved it on: one of the row's boxes, or a selector
  // (a line's Category or Note box, Add line). Set only by a choice the person made, never by a render or an answer.
  // `{ after }`: the box after that one (a field or a selector), found once the row is drawn again (`nextBoxAfter`).
  const [focusTo, setFocusTo] = useState<EntryField | string | { after: EntryField | string } | null>(null);
  const payeeRef = useRef<HTMLInputElement>(null);
  const amountRef = useRef<HTMLInputElement>(null);
  const dateRef = useRef<HTMLInputElement>(null);
  const categoryRef = useRef<HTMLInputElement>(null);
  const memoRef = useRef<HTMLInputElement>(null);
  const inRef = useRef<HTMLInputElement>(null);
  const accountRef = useRef<HTMLInputElement>(null);
  // The box to focus when the row opens, as it was asked for then: read once, so nothing later moves the focus again.
  // Opened as a split, that is the second line's Category box; a reconciled row's, its Category (on a split, the clicked
  // line's, else its first line's); a new row on All accounts with no account yet, its Account box.
  const openWith = useRef<EntryFocus | null>(
    openAsSplit ? { line: 1, field: 'category' }
      : choosesAccount && !givenAccountId ? 'account' : focusField);
  const saving = useRef(false);
  const [isSaving, showSaving] = useState(false);
  const setSaving = (on: boolean) => { saving.current = on; showSaving(on); };
  // A save can land after its row has closed (its wait includes the refresh). A closed row reports nothing back, or it would
  // close or replace whatever row is open by then, or start the next one on its date.
  const isOpen = useRef(true);
  useEffect(() => { isOpen.current = true; return () => { isOpen.current = false; }; }, []);
  const done = (saved: TransactionBase, next?: NextEntry) => { if (isOpen.current) onDone(saved, next); };
  // A new row's circle: pressed, the row is saved cleared (owner, 1 January 2027).
  const [cleared, setCleared] = useState(false);
  // A row opened at the foot of the list brings its buttons into view. Before the focus is placed, which keeps the box it goes to in
  // view however many lines a split has.
  const actsRef = useRef<HTMLTableRowElement>(null);
  useEffect(() => { actsRef.current?.scrollIntoView?.({ block: 'nearest' }); }, []);
  // The row's own category as the Category box holds it: none for a payment, whose category is fixed words (a loan payment's
  // cash leg stores the loan's payment category, which is never the box's).
  const boxCategoryId = source && !(source.transferAccountId && source.transferCategory?.fixed) ? source.categoryId : null;
  // The last category the box held, which the first line takes when the row becomes a split.
  const lastCategory = useRef(boxCategoryId ? labelFor(options, { kind: 'category', id: boxCategoryId }) : '');
  // The category a remembered payee filled in, while the person has not touched the box since; null otherwise.
  const autoFilled = useRef<string | null>(null);
  // The Payee answer (its label) that made the auto-fill, while there is one.
  const filledBy = useRef<string | null>(null);
  // Payee text the person gave that has no fill yet, until the payee search's answer gives it one (`fillFrom`).
  const fillWaits = useRef<string | null>(null);
  const untouched = (form: EntryForm) => autoFilled.current !== null && form.category === autoFilled.current;
  // The labels the row's category was given as the row opened, which may be before the categories have arrived (when it
  // has no full name yet): in the Category box, or on line 1 when it opened as a split (the row menu's Split). While a box
  // still holds the label it opened with, it takes the category's full name once the categories arrive, so a box is never
  // left naming no answer and a save never refuses for want of a category the row has.
  const opened = useRef({ row: f.category, line: openAsSplit ? f.lines[0]?.category ?? '' : null, last: lastCategory.current });
  const categoryId = boxCategoryId;
  useEffect(() => {
    if (!categoryId) return;
    const fresh = labelFor(options, { kind: 'category', id: categoryId });
    const was = opened.current;
    if (!fresh || (fresh === was.row && fresh === was.line && fresh === was.last)) return;
    if (lastCategory.current === was.last) lastCategory.current = fresh;
    setF((prev) => {
      const first = prev.lines[0];
      const row = was.line === null && prev.category === was.row ? fresh : prev.category;
      const line = was.line !== null && first && first.category === was.line ? { ...first, category: fresh } : first;
      return row === prev.category && line === first ? prev : { ...prev, category: row, lines: line ? [line, ...prev.lines.slice(1)] : prev.lines };
    });
    opened.current = { row: was.line === null ? fresh : was.row, line: was.line === null ? null : fresh, last: fresh };
  }, [options, categoryId]);
  const id = useId();
  // What each box says is found among its answers, whose labels are unique: no payee name can be read as a transfer
  // and no category name as Split.
  const transfer = findOption(payeeOpts, f.payee)?.transfer;
  const categoryShown = !transfer || choosesCategory(transfer);
  const isSplit = !transfer && findOption(options, f.category)?.choice.kind === 'split';
  // A transfer is never a split, so its Category box does not offer Split.
  const categoryOpts = useMemo(() => (transfer ? options.filter((o) => o.choice.kind !== 'split') : options), [transfer, options]);
  const existing = transaction ? columnsOf(transaction) : null;
  // A payment's category is fixed (a card's or a loan's payment category): shown greyed as words, never chosen or sent.
  // A stored payment to the same account shows what the server reports it holds (`fixedCategoryText`).
  // A reconciled loan payment holding anything but the loan's payment category (review A3), still paying that loan: Save names the
  // payment category, the one change its lock takes, with no question first (owner, 8 December 2026); a line beneath says so.
  const reconciledPayment = transaction?.state === 'reconciled' && transaction.transferCategory?.fixed && reconciledPaymentChanges(transaction.transferCategory)
    && transfer?.accountId === transaction.transferAccountId ? transaction.transferCategory : null;
  const paymentNote = reconciledPayment && transaction ? reconciledPaymentNote(transaction, (c) => labelFor(options, c)) : null;
  const fixedCategory = reconciledPayment?.paymentCategoryName ?? fixedCategoryText(transfer, transaction, (c) => labelFor(options, c));
  // When Save changes a stored loan payment's category, a line beneath says so (review B2).
  const fixedNote = paymentNote ?? fixedCategoryNote(transfer, transaction, (c) => labelFor(options, c));
  // A lone leg says what it is and what answers it, until a transfer is chosen in Payee (owner, 5 December 2026).
  const loneAnswer = transaction?.loneLeg ? payeeOpts.find((o) => o.transfer?.accountId === transaction.transferAccountId)?.label : undefined;
  const loneNote = loneAnswer && !transfer ? loneLegNote(loneAnswer) : null;
  const { data: payees } = useQuery({
    queryKey: queryKeys.payees(actions.api.budgetId, f.payee.trim().toLowerCase()), queryFn: () => actions.api.searchPayees(f.payee.trim()), placeholderData: (p) => p, enabled: !transfer,
  });
  // Suggested in the Category list: every category used with the payee in Payee (none for a transfer), from the server.
  const suggested = useMemo(() => (transfer ? [] : suggestedOptions(findOption(payeeOpts, f.payee)?.payee, offered)), [transfer, payeeOpts, f.payee, offered]);
  // What is Available in each category this month, from the budget month read (its own query key, so it is refreshed with
  // the budget and by every register write). Read only while a row is open; until it arrives the list shows no figures.
  const month = toIsoMonth(today());
  const { data: budget } = useQuery({
    queryKey: queryKeys.budget(actions.api.budgetId, month, 'month', 'now'), queryFn: () => actions.api.getBudget(month, 'month', 'now'),
  });
  const available = useMemo(() => {
    const m = new Map<string, number>();
    for (const g of budget?.groups ?? []) for (const c of g.categories) for (const leaf of c.items.length ? c.items : [c]) m.set(leaf.id, leaf.figures.availableCents);
    return m;
  }, [budget]);
  const figure = (c: Choice): number | undefined =>
    !budget ? undefined : c.kind === 'income' ? budget.unallocatedCents : c.kind === 'category' ? available.get(c.id) : undefined;

  useEffect(() => {
    if (!payees?.length) return;
    setKnown((prev) => {
      const ids = new Set(prev.map((p) => p.id));
      const fresh = payees.filter((p) => !ids.has(p.id));
      // The row's own payee was seeded without its remembered category; the search's copy replaces it.
      const updated = prev.map((p) => payees.find((q) => q.id === p.id) ?? p);
      return fresh.length || updated.some((p, i) => p !== prev[i]) ? [...updated, ...fresh] : prev;
    });
  }, [payees]);
  // Any edit to the row takes its refusal away.
  // While a save is on its way the row takes no change: what is typed then would be lost with the row once the save lands.
  const edit = (change: (prev: EntryForm) => EntryForm) => { if (saving.current) return; setProblem(null); setF(change); };
  const set = (k: 'date' | 'payee' | 'memo' | 'out' | 'in') => (v: string) => edit((prev) => ({ ...prev, [k]: v }));

  // Once, when the row opens: the box asked for, else the payee, which comes first (the date already says today, and a
  // date box swallows typing and Tab). Its text is selected, so typing replaces it. A box not drawn (a payment's or a
  // transfer's Category, which is words) falls back to Payee.
  // A split line's box asked for (a click on a line of an idle split) is that line's, found by its key.
  useEffect(() => {
    const boxes = { date: dateRef, account: accountRef, payee: payeeRef, category: categoryRef, memo: memoRef, out: amountRef, in: inRef };
    const want = openWith.current;
    const line = want !== null && typeof want === 'object' ? f.lines[want.line] : undefined;
    const box = (want === null ? null
      : typeof want === 'object' ? (line ? document.querySelector<HTMLInputElement>(lineBox(line.key, want.field)) : null)
        : boxes[want].current) ?? payeeRef.current;
    box?.focus();
    box?.select();
    // Once, when the row opens: the lines are read as they were then.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  useEffect(() => {
    if (focusTo === null) return;
    const boxes: Record<string, { current: HTMLInputElement | null }> = { date: dateRef, account: accountRef, payee: payeeRef, category: categoryRef, memo: memoRef, out: amountRef, in: inRef };
    const find = (to: string) => boxes[to]?.current ?? (to in boxes ? null : document.querySelector<HTMLElement>(to));
    const from = typeof focusTo === 'object' ? find(focusTo.after) : null;
    const el = typeof focusTo === 'object' ? (from ? nextBoxAfter(from) : null) : find(focusTo);
    el?.focus();
    if (el instanceof HTMLInputElement) el.select();
    setFocusTo(null);
  }, [focusTo]);

  function setCategory(value: string) {
    const match = findOption(options, value);
    if (match?.choice.kind === 'category') lastCategory.current = match.label;
    // Becoming a split opens two lines, the first with the row's category. Lines hidden by a change back are kept and come back.
    edit((prev) => ({
      ...prev, category: value,
      lines: match?.choice.kind === 'split' && !prev.lines.length ? [newLine(lastCategory.current), newLine()] : prev.lines,
    }));
  }

  // Choosing an answer in the Category list: an untouched fill chosen again stays untouched; anything else is the person's.
  // The focus moves on to Note, or to the first line's Category when it is Split (mockups/register.html).
  function chooseCategory(label: string) {
    takeCategory(label);
    setFocusTo(findOption(categoryOpts, label)?.choice.kind === 'split' ? '.reg tr.editing.split input[data-line]' : { after: 'category' });
  }

  // Taking an answer without moving on (Ctrl+Enter with the list open, which then saves).
  function takeCategory(label: string) {
    if (label !== autoFilled.current) autoFilled.current = null;
    setCategory(label);
  }

  // Choosing an answer in the Payee list fills in as typing it would, then moves on (owner, 1 December 2026): to Category,
  // its text selected and its list open on what was filled in; to Note for a payment or a transfer with no category, whose
  // Category cell has no box.
  function pickPayee(label: string) {
    choosePayee(label);
    const t = findOption(payeeOpts, label)?.transfer;
    setFocusTo(t && !choosesCategory(t) ? { after: 'payee' } : 'category');
  }

  function choosePayee(value: string) {
    set('payee')(value);
    fillFrom(value);
  }

  // The Category box's fill for Payee text the person typed or chose (SPEC 4.12). Text that has no fill yet may get one when
  // the payee search answers (a name typed whole or pasted before its search came back, or the row's own payee, seeded with
  // no suggestions), so it waits for the answer (`fillWaits`) while the box still holds that text.
  function fillFrom(value: string) {
    if (saving.current) return;
    fillWaits.current = null;
    // A category the person typed or chose stays, whatever Payee says.
    const auto = untouched(f);
    if (f.category.trim() && !auto) return;
    // The answer that made an untouched fill keeps it. Any other text replaces it: a saved payee fills in the category it
    // remembers; anything else (a transfer, or text that names no answer, such as a new payee) fills in nothing and takes
    // the untouched fill away, so the row is never filed under a payee's category unseen.
    const match = findOption(payeeOpts, value);
    if (auto && match && match.label === filledBy.current) return;
    // A saved payee fills in its top suggestion (SPEC 4.12).
    // A plain row on a loan takes no category (SPEC 4.22), so nothing is filled in there.
    const fill = !match || match.transfer || plainRowTakesNoCategory(accountGroup) ? '' : suggestedOptions(match.payee, offered)[0]?.label ?? '';
    if (match && fill) {
      setCategory(fill);
      autoFilled.current = fill;
      filledBy.current = match.label;
      return;
    }
    if (!match?.transfer && value.trim()) fillWaits.current = value;
    if (auto) {
      autoFilled.current = null;
      filledBy.current = null;
      setCategory('');
    }
  }

  // The search's answer gave the waiting text a fill: take it, by the same rule as when the text was typed. Moves no focus.
  useEffect(() => {
    const waiting = fillWaits.current;
    if (waiting === null || waiting !== f.payee) return;
    const match = findOption(payeeOpts, waiting);
    if (match?.payee && suggestedOptions(match.payee, offered).length) fillFrom(waiting);
    // Only a new answer (the payee list) or new categories can give the waiting text a fill.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [payeeOpts, offered]);

  const setLine = (i: number, k: LineField, v: string) =>
    edit((prev) => ({ ...prev, lines: prev.lines.map((l, j) => (j === i ? { ...l, [k]: v } : l)) }));
  // Choosing a line's category moves on to the box after it, that line's Note (or Out while notes are hidden).
  function chooseLine(i: number, v: string) {
    setLine(i, 'category', v);
    const line = f.lines[i];
    if (line) setFocusTo({ after: lineBox(line.key, 'category') });
  }
  function addLine() {
    if (saving.current) return;
    const line = newLine();
    edit((prev) => ({ ...prev, lines: [...prev.lines, line] }));
    setFocusTo(lineBox(line.key, 'category'));
  }
  function removeLine(i: number) {
    if (saving.current) return;
    // The focus goes to the line that takes its place, or to Add line after the last.
    const next = f.lines[i + 1];
    edit((prev) => ({ ...prev, lines: prev.lines.filter((_, j) => j !== i) }));
    setFocusTo(next ? `[data-line="${next.key}"]` : '[data-add-line]');
  }

  // Ctrl+Enter saves once the row is drawn again, so a list answer it took first (`onTake`) is in the form it saves.
  const [saveSoon, setSaveSoon] = useState(0);
  const saveRef = useRef<(unlock?: boolean) => Promise<void>>(async () => undefined);
  useEffect(() => { if (saveSoon) void saveRef.current(); }, [saveSoon]);

  // Save pressed while it must wait, so the note beside it says why.
  const [waited, setWaited] = useState(false);
  /**
   * "Move past allocations too?" beneath the row (owner, 5 December 2026; SPEC 4.4): Save on an edit that changes a category asks
   * the server what it would move of past months' allocations, and asks when that is anything. `body` is the PATCH it asked
   * about; Yes or No sends exactly that. Anything typed into the row takes the question away, so Save asks again.
   */
  const [moveAsk, setMoveAsk] = useState<{ moves: AllocationMoves; body: EditTransactionRequest } | null>(null);
  useEffect(() => { setMoveAsk(null); }, [f]);
  // Unlock and save asked in the bar above the list (`onLocked`) is about the form as it was when Save was pressed: an edit to the
  // form, or the row closing, takes the question away. Its yes reads the form as it is then (`saveRef`), never a copy.
  const lockedAsked = useRef(false);
  const goneRef = useRef(onLockedGone);
  goneRef.current = onLockedGone;
  useEffect(() => { if (lockedAsked.current) { lockedAsked.current = false; goneRef.current?.(); } }, [f]);
  useEffect(() => () => { if (lockedAsked.current) goneRef.current?.(); }, []);
  /** Asks Unlock and save in the bar above the list, in the server's words; its yes saves the form as it is when pressed. */
  function askUnlock(words: string) {
    if (!onLocked || !isOpen.current) return false;
    lockedAsked.current = true;
    onLocked(words, () => saveRef.current(true), () => amountRef.current?.focus());
    return true;
  }
  const isLocked = (e: unknown) => e instanceof ApiError && e.code === RECONCILED_LOCKED;
  /**
   * Save; `unlock`: Unlock and save's yes, the same change with `unlock: true` (owner, 8 December 2026); `another`: Save & Add,
   * which opens the next new row once this one is saved.
   */
  async function save(unlock = false, another = false) {
    if (inert) { setWaited(true); return; }
    // A fresh Save takes away an Unlock and save still asking, so its yes cannot be pressed while this Save is on its way.
    if (!unlock && lockedAsked.current) { lockedAsked.current = false; goneRef.current?.(); }
    if (saving.current) return;
    if (!accountId) return setProblem({ text: CHOOSE_TRANSFER_ACCOUNT, field: 'account' });
    // Everything needs a category, except what the server lets stand without one: a starting balance, and a plain row
    // on a loan. A transfer chosen in Payee follows its own rule (readEntry). A stored transfer keeps needing a payee,
    // so an emptied Payee box never turns it into a plain row.
    const entry = readEntry(f, options, !transaction || storedTransfer, existing,
      !transaction?.isStartingBalance && !plainRowTakesNoCategory(accountGroup), extras,
      { payees: payeeOpts, payeeMustExist: storedTransfer, today: today() });
    if ('error' in entry) return setProblem({ text: entry.error, field: entry.field, line: entry.line });
    setProblem(null);
    // The question this Save asks, if any, is its own: one still up from the last would hide a refusal.
    setMoveAsk(null);
    setSaving(true);
    const refused = (text: string) => setProblem({ text });
    // Save on a row waiting for approval also asks the server to approve it if it then has a category (it decides), and
    // its answer says whether this request approved it (`approvedNow`): a row approved elsewhere first is only saved.
    const waiting = !!transaction?.needsApproval;
    const edits = transaction ? editBody(transaction, entry) : null;
    const body = reconciledPayment?.paymentCategoryId ? { ...edits, categoryId: reconciledPayment.paymentCategoryId } : edits;
    if (transaction) {
      const edited: EditTransactionRequest & { unlock?: true } = { ...body, ...(waiting && { approveIfReady: true }), ...(unlock && { unlock: true as const }) };
      // Every edit asks the server first what it would move of past months' allocations: a category named in the request, and a
      // loan payment that a hand write gives its payment category with none named (it decides; the client sends no figure and
      // judges nothing). A refused preview is the edit's own refusal, in its words.
      let moves: AllocationMoves;
      try {
        moves = await actions.api.previewTransactionMoves(transaction.id, edited);
      } catch (e) {
        setSaving(false);
        if (!isOpen.current) return;
        // A change to a field the reconcile locks: asked in the bar above the list, in the server's words (owner, 8 December 2026).
        if (!unlock && isLocked(e) && askUnlock(errorText(e))) return;
        return refused(errorText(e));
      }
      // Cancelled while the server was judging it: nothing has been written, and nothing is.
      if (!isOpen.current) return;
      if (moves.months.length) {
        setSaving(false);
        setMoveAsk({ moves, body: edited });
        return;
      }
      // Nothing to ask. A preview that names left-out months sends No, so the answer names them; one that names nothing sends no choice.
      return sendEdit(edited, moves.leftOut.length ? false : undefined);
    }
    const saved = await actions.run(() => actions.api.createTransaction(createBody(accountId, entry, cleared)), () => 'Saved', refused,
      actions.stepNamed((t) => UNDO_TEXT.added(actions.about(t))));
    setSaving(false);
    if (saved) done(saved, another ? { date: entry.date, accountId } : undefined);
  }
  saveRef.current = save;

  /** Sends the edit with the person's answer (`moveAllocations`), and words its toast from what the answer says it applied. */
  async function sendEdit(edited: EditTransactionRequest & { unlock?: true }, move: boolean | undefined) {
    if (!transaction) return;
    setSaving(true);
    const approved = (t: TransactionBase) => t.approvedNow === true;
    const saved = await actions.run(() => actions.api.updateTransaction(transaction.id, { ...edited, ...(move !== undefined && { moveAllocations: move }) }),
      (t) => withWords(approved(t) ? 'Saved and approved' : 'Saved', ...appliedWords(t.allocationMoves, MOVE_ALLOCATIONS_TEXT.movedOne), ...ruleMadeWords(t.ruleMade), ...paymentLearnedWords(t.paymentLearned)),
      // The write itself refused as locked (a row reconciled since its preview): asked like the preview's refusal.
      (text, e) => { if (edited.unlock || !isLocked(e) || !askUnlock(text)) setProblem({ text }); },
      actions.stepNamed((t) => (approved(t) ? UNDO_TEXT.changedAndApproved : UNDO_TEXT.changed)(actions.about(t))));
    setSaving(false);
    if (saved) done(saved);
  }
  /** Yes or No to the question beneath the row: sends what was asked about; a press while a save is on its way does nothing. */
  function answerMoves(move: boolean) {
    const ask = moveAsk;
    if (!ask || saving.current || inert) return;
    setMoveAsk(null);
    void sendEdit(ask.body, move);
  }
  // A key still held from Save (a repeating Enter or Space) never presses Yes or No.
  const heldKey = (e: KeyboardEvent) => { if (e.repeat && (e.key === 'Enter' || e.key === ' ')) e.preventDefault(); };
  // The question beneath the row: the server's figures, Yes and No. Enter or Space on a button presses it; Escape cancels the row.
  const moveRow = moveAsk && (
    <tr className="editing problem cur">
      <td colSpan={2}></td>
      <td colSpan={all || showNote ? 8 : 7}>
        <span role="group" aria-labelledby={`${id}-moves`} aria-describedby={`${id}-moves-figures`}>
          <b id={`${id}-moves`}>{MOVE_ALLOCATIONS_TEXT.question}</b>{' '}<small id={`${id}-moves-figures`}>{movesWords(moveAsk.moves)}</small>{' '}
          {moveAsk.moves.leftOut.map((l) => <small key={l.month}>{l.words}{' '}</small>)}
          <button type="button" className="btn" autoFocus onKeyDown={heldKey} onClick={(e) => { if (e.detail <= 1) answerMoves(true); }}>{MOVE_ALLOCATIONS_TEXT.yes}</button>
          <button type="button" className="btn ghost" onKeyDown={heldKey} onClick={(e) => { if (e.detail <= 1) answerMoves(false); }}>{MOVE_ALLOCATIONS_TEXT.no}</button>
        </span>
      </td>
    </tr>
  );

  /**
   * The row's keys (owner, 1 December 2026): Enter moves to the next box, as Tab does; Enter in Out or In saves;
   * Ctrl+Enter saves from anywhere; Escape cancels. Enter or Space on a button presses it. A key a list box handled
   * (choosing, closing its list) is not the row's. In a split (owner, 2 December 2026) Enter on the row's amount moves to
   * the first line's Category, and Enter on a line's Out or In to the next line's Category; on the last line it saves
   * when the lines add up to the row's total (or the line is empty, and is left out, or an amount cannot be read, so the
   * refusal shows), and otherwise adds a line and moves into it; with no lines at all it adds the first. A held Enter
   * (a repeat) never saves or adds a line.
   */
  const keys = (e: KeyboardEvent) => {
    e.stopPropagation();
    if (e.defaultPrevented) return;
    if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) { e.preventDefault(); if (!e.repeat) setSaveSoon((n) => n + 1); return; }
    if (e.key === 'Escape') { e.preventDefault(); onDone(); return; }
    if (e.key !== 'Enter' || !(e.target instanceof HTMLInputElement)) return;
    e.preventDefault();
    const body = e.currentTarget.parentElement;
    const moveTo = (el: HTMLInputElement | null | undefined) => { if (el) { el.focus(); el.select(); } };
    const amount = e.target === amountRef.current || e.target === inRef.current;
    if (!isSplit && amount) { if (!e.repeat) void save(); return; }
    if (isSplit) {
      const lineKey = e.target.dataset.lineOut ?? e.target.dataset.lineIn;
      const first = f.lines[0];
      if (amount) {
        if (first) moveTo(body?.querySelector<HTMLInputElement>(lineBox(first.key, 'category')));
        else if (!e.repeat) addLine();
        return;
      }
      if (lineKey !== undefined) {
        const at = f.lines.findIndex((l) => String(l.key) === lineKey);
        const next = f.lines[at + 1];
        if (next) { moveTo(body?.querySelector<HTMLInputElement>(lineBox(next.key, 'category'))); return; }
        if (e.repeat) return;
        const line = f.lines[at];
        const left = leftToSplit(f, existing);
        if (left === 0 || left === null || !line || lineIsBlank(line)) void save();
        else addLine();
        return;
      }
    }
    const next = nextBoxAfter(e.target);
    if (next) moveTo(next);
    else body?.querySelector<HTMLButtonElement>('tr.editing .acts button')?.focus();
  };
  const label = transaction ? `${transaction.payeeName ?? 'transaction'}, ` : 'new transaction, ';

  // The Account box (All accounts' new row): every open account by group, as the side panel lists them.
  const openAccounts = accounts.filter((a) => !a.isClosed);
  const accountSections = (q: string | null): ListSection[] => (['cash', 'credit', 'loan', 'tracking'] as const).map((g) => ({
    head: ACCOUNT_GROUP_LABEL[g],
    items: openAccounts.filter((a) => a.group === g && matchesQuery(a.name, q)).map((a) => ({ kind: 'option' as const, label: a.name, text: a.name })),
  }));
  const accountNamed = (text: string) => findOption(openAccounts.map((a) => ({ label: a.name, id: a.id })), text)?.id ?? '';
  const typeAccount = (text: string) => {
    if (saving.current) return;
    setProblem(null);
    setAccountText(text);
    setChosenAccount(accountNamed(text));
  };
  // Choosing an account moves on to Payee; a payment or transfer the new account cannot make is no longer an answer, so
  // Payee is emptied.
  function chooseAccount(text: string) {
    typeAccount(text);
    const next = accountNamed(text);
    const still = findOption(payeeOptions(accounts, next, known, { offerTransfers: !!next }), f.payee);
    if (findOption(payeeOpts, f.payee)?.transfer && !still?.transfer) set('payee')('');
    setFocusTo('payee');
  }
  const accountCell = !all ? null : choosesAccount ? (
    <td>
      <EntryCombo ref={accountRef} placeholder="Account" aria-label={`Account, ${label}`} listLabel="Accounts" minWidth={200} readOnly={isSaving}
        value={accountText} onType={typeAccount} onChoose={chooseAccount} onTake={typeAccount} sections={accountSections}
        aria-invalid={problem?.field === 'account' ? true : undefined} aria-describedby={problem ? `${id}-problem` : undefined} />
    </td>
  ) : <td>{wordsOf(accounts.find((a) => a.id === accountId)?.name ?? '')}</td>;

  // The last cell: a stored row's state as a picture (it is ticked from the row itself); a new row's is pressed to save it cleared.
  const circle = transaction ? <StatePicture t={transaction} /> : (
    <button type="button" className={cleared ? 'st c' : 'st u'} aria-pressed={cleared} aria-label="Cleared, new transaction"
      title={cleared ? 'Cleared. Press to mark not cleared' : 'Not cleared. Press to mark cleared'} onKeyDown={holdRepeat} onClick={(e) => { if (e.detail <= 1 && !saving.current) setCleared((c) => !c); }}>{cleared && '✓'}</button>
  );
  const wide = all || showNote ? 8 : 7;
  // The buttons have a line of their own (owner, 1 January 2027), last, beneath a split's lines and any refusal, so they set the
  // entry apart from the rows below. A held key presses none of them twice, nor the second click of a double click Save & Add,
  // whose next row draws its buttons in the same place.
  const actionsRow = (
    <tr ref={actsRef} className="editing acting cur" onKeyDown={keys}>
      <td colSpan={wide + 2}>
        <span className="acts">
          {isSaving ? <small className="waitnote" role="status">Saving…</small> : inert && waited && inertNote && <small className="waitnote">{inertNote}</small>}
          <button type="button" className="btn" aria-disabled={inert || undefined} onKeyDown={holdRepeat} onClick={() => void save()}>Save</button>
          {!transaction && <button type="button" className="btn ghost" aria-disabled={inert || undefined} onKeyDown={holdRepeat} onClick={(e) => { if (e.detail <= 1) void save(false, true); }}>Save &amp; Add</button>}
          <button type="button" className="btn ghost" onClick={() => onDone()}>Cancel</button>
        </span>
      </td>
    </tr>
  );
  const problemRow = moveRow || (problem ? (
    <tr className="editing problem cur">
      <td colSpan={2}></td>
      <td colSpan={wide}><span id={`${id}-problem`} className="neg" role="alert">{problem.text}</span></td>
    </tr>
  ) : (fixedNote ?? loneNote) && (
    <tr className="editing problem cur">
      <td colSpan={2}></td>
      <td colSpan={wide}><small>{fixedNote ?? loneNote}</small></td>
    </tr>
  ));
  // Payments and transfers with no category show words in place of the Category box, cut short like an idle row's.
  const words = (text: string, small = false) => <span className="words" title={text}>{small ? <small>{text}</small> : text}</span>;
  const categoryBox = (
    <EntryCombo ref={categoryRef} placeholder="Category" aria-label={`Category, ${label}`} listLabel="Categories" minWidth={300} readOnly={isSaving}
      value={f.category} onType={(v) => { autoFilled.current = null; setCategory(v); }} onChoose={chooseCategory} onTake={takeCategory}
      sections={(q) => categorySections({ groups, options: categoryOpts, suggested, q, figure })}
      aria-invalid={problem?.field === 'category' && problem.line === undefined ? true : undefined} aria-describedby={problem ? `${id}-problem` : undefined} />
  );

  return (
    <>
      <tr className="editing cur" onKeyDown={keys}>
        <td></td><td className="mk"></td>
        <td><DateBox ref={dateRef} aria-label={`Date, ${label}`} placeholder="dd/mm/yyyy" readOnly={isSaving} value={f.date} today={today()} onType={set('date')} onPicked={() => setFocusTo('payee')}
          onUnreadable={() => setProblem({ text: DATE_ENTRY_HELP, field: 'date' })}
          aria-invalid={problem?.field === 'date' ? true : undefined} aria-describedby={problem ? `${id}-problem` : undefined} /></td>
        {accountCell}
        <td>
          <EntryCombo ref={payeeRef} placeholder="Payee or transfer" aria-label={`Payee, ${label}`} listLabel="Payees" readOnly={isSaving}
            value={f.payee} onType={choosePayee} onChoose={pickPayee} onTake={choosePayee}
            sections={(q) => payeeSections(payeeOpts, q, { mustExist: storedTransfer })}
            aria-invalid={problem?.field === 'payee' ? true : undefined} aria-describedby={problem ? `${id}-problem` : undefined} />
        </td>
        <td>
          {fixedCategory !== null ? words(fixedCategory) : !categoryShown ? words('Transfer', true) : categoryBox}
        </td>
        <td className="hide-s"><input ref={memoRef} type="text" className="ring" placeholder="Note" aria-label={`Note, ${label}`} readOnly={isSaving} value={f.memo} onChange={(e) => set('memo')(e.target.value)} /></td>
        <td><input ref={amountRef} type="text" className="ring" placeholder="0.00" aria-label={`Amount out, ${label}`} readOnly={isSaving} inputMode="decimal" value={f.out} onChange={(e) => set('out')(e.target.value)} /></td>
        <td><input ref={inRef} type="text" className="ring" placeholder="0.00" aria-label={`Amount in, ${label}`} readOnly={isSaving} inputMode="decimal" value={f.in} onChange={(e) => set('in')(e.target.value)} /></td>
        {!all && <td></td>}<td className="circle">{circle}</td>
      </tr>
      {isSplit && (
        <SplitLines layout={layout} lines={f.lines} sections={(q) => categorySections({ groups, options: [...lineOptions(options), ...extras], q, line: true, figure })} left={leftToSplit(f, existing)}
          invalidLine={problem?.line} problemId={`${id}-problem`}
          onLine={setLine} onChooseLine={chooseLine} onTakeLine={(i, v) => setLine(i, 'category', v)} onAdd={addLine} onRemove={removeLine} onKeyDown={keys} readOnly={isSaving} />
      )}
      {problemRow}
      {actionsRow}
    </>
  );
}
