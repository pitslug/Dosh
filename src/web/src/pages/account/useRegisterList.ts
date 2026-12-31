import { useEffect, useRef, useState, type MouseEvent as ReactMouseEvent, type RefObject } from 'react';
import { errorText } from '../../api';
import type { AllocationMoves, TransactionBase } from '../../api/types';
import { RECONCILED_TEXT, UNDO_TEXT } from '../../labels';
import { rangeBetween, type EntryFocus } from '../../register/logic';
import type { UndoPage } from '../../register/undo';
import { useUndoControls } from '../../shell/useUndoControls';
import { useMayEdit } from '../../budgets/access';
import type { NextEntry } from './EntryRow';
import type { MenuAction } from './RowMenu';
import { bulkTarget, categoryBody, type useRegisterActions } from './useRegisterActions';

/** What a change of category answers when its question was answered Keep (or closed unanswered): nothing was sent. */
export const KEPT = 'kept';

const isTyping = (el: EventTarget | null) => el instanceof HTMLElement && (el.matches('input, select, textarea') || el.isContentEditable);

/**
 * What both registers share (the account register and All accounts): the current row, the ticks, the row menu, Delete's
 * question, the edit and add rows, the unlock question, undo and redo, and the keys. `rows` are the rows on screen, in
 * order; nothing here reaches a row that is not on screen. `pageKey` lets a page add its own keys (R on an account, G on
 * All accounts): it is asked about any key the list leaves alone, whatever Shift or an open row, with `rowKey` saying
 * whether a row key may act now (no Shift, no row open), and returns true when it handled the key. `moveKey` is the same for keys that
 * only move (End on an account). `onEscape` clears what the page adds to Escape (its search).
 *
 * Someone who may not change the budget (SPEC 4.39) has the current row, the keys that move and search, and nothing else: the rows are
 * held as borrowed ones are, so no action here runs whatever calls it, and `mayEdit` tells the page what to draw.
 */
export function useRegisterList<T extends TransactionBase>({ rows, inert = false, actions, undoPage, scrollRef, searchRef, pageKey, moveKey, onEscape, onUndone, heldMany = null, asking = null }: {
  rows: T[];
  /**
   * The rows are borrowed from the last read while a new one loads (placeholder data): nothing may act on them (no tick,
   * edit, unlock, menu, delete, duplicate or row key) until the real rows land. Selecting a current row still moves.
   */
  inert?: boolean;
  actions: ReturnType<typeof useRegisterActions>; undoPage: UndoPage;
  scrollRef: RefObject<HTMLDivElement>; searchRef: RefObject<HTMLInputElement>;
  pageKey?: (e: KeyboardEvent, current: T | undefined, targets: () => T[], rowKey: boolean) => boolean;
  moveKey?: (e: KeyboardEvent) => boolean;
  onEscape?: () => void; onUndone?: () => void;
  /**
   * While set (All accounts with everything matching selected), the keys and the row menu that act on the ticked rows (A, C,
   * Delete) do nothing but say this: the selection stands for rows not loaded, which only Change category reaches.
   */
  heldMany?: string | null;
  /**
   * A question the page asks in the bar above the list (All accounts' change of everything matching): while set, it is
   * treated exactly as Delete's question is, wherever the focus is: only Enter (yes), Escape (keep) and Tab act.
   */
  asking?: { onYes: () => void; onKeep: () => void } | null;
}) {
  const mayEdit = useMayEdit();
  const [adding, setAdding] = useState(false);
  // Where the open new row starts when Save & Add opened it (owner, 1 January 2027), and how many have been opened that way
  // since Add, which is its key: each is a new row, not the last one emptied. Closing the row forgets both.
  const [next, setNext] = useState<(NextEntry & { n: number }) | null>(null);
  useEffect(() => { if (!adding) setNext(null); }, [adding]);
  const [editing, setEditing] = useState<string | null>(null);
  // The box the edit row opens with ready to type in: the clicked cell's (a split's line's included), or Payee (null) from
  // the keyboard or the Edit control.
  const [editField, setEditField] = useState<EntryFocus | null>(null);
  // The edit row opens already turned into a split (the row menu's Split).
  const [editSplit, setEditSplit] = useState(false);
  /**
   * A question about unlocking a reconciled row, in the bar above the list (owner, 8 December 2026; SPEC 4.4): "Unlock and save?"
   * (the edit row's Save was refused with `reconciled_locked`; `edit`), "Unlock and delete?" or "Unlock and mark not cleared?".
   * `words` are the server's; `send` does the action with the unlock, reading what is current when pressed (the edit row's form
   * through its ref, never a copy taken when it asked); `ids` the row it names (it closes when that row leaves the list).
   */
  const [unlockAsk, setUnlockAsk] = useState<{ ids: string[]; title: string; yes: string; words: string; send: () => Promise<unknown>; onKeep?: () => void; edit?: boolean } | null>(null);
  /**
   * "Move past allocations too?" (owner, 5 December 2026; SPEC 4.4), asked in the bar above the list after any reconciled question
   * when the server's preview of the change moves something: `moves` is that preview, `send` the change with or without the moves,
   * `ids` the rows it names (it closes when one leaves the list), `resolve` answers the caller (`KEPT` on Cancel).
   */
  const [moveAsk, setMoveAsk] = useState<{ ids: string[]; moves: AllocationMoves; send: (move: boolean | undefined) => Promise<unknown>; resolve: (r: unknown) => void } | null>(null);
  // A preview on its way: nothing else asks until it answers.
  const previewing = useRef(false);
  /**
   * Whether a question is asked in the bar above the list (Delete's, the page's, Unlock and save, the allocations question), or
   * a preview for one is on its way: nothing opens an edit or add row, a duplicate or another question under it
   * (review, 4 December 2026).
   */
  function askingNow() { return deleting !== null || asking !== null || unlockAsk !== null || moveAsk !== null || previewing.current; }
  const [cur, setCur] = useState<string | null>(null);
  const [picked, setPicked] = useState<Set<string>>(new Set());
  const [lastPick, setLastPick] = useState<string | null>(null);
  // The row menu (owner, 1 December 2026): the rows it acts on, where it opened, and where the focus was.
  // `only`: the link icon's own menu, which offers Unmatch alone (SPEC 4.19).
  const [menu, setMenu] = useState<{ list: T[]; x: number; y: number; back: HTMLElement | null; only?: 'unmatch' } | null>(null);
  // Delete's one question, in the bar above the list: the rows to delete and how many reconciled ones were left alone.
  const [deleting, setDeleting] = useState<{ list: T[]; skipped: number } | null>(null);
  // The row Duplicate copies into the add row, while it is open.
  const [template, setTemplate] = useState<T | null>(null);

  const inertRef = useRef(true);
  inertRef.current = inert || !mayEdit;
  const heldRef = useRef(heldMany);
  heldRef.current = heldMany;
  const order = rows.map((t) => t.id);
  // Only rows the user can see are acted on: a selection never reaches rows hidden by the search or filter.
  const pickedRows = rows.filter((t) => picked.has(t.id));
  const allPicked = rows.length > 0 && rows.every((t) => picked.has(t.id));
  const byId = (id: string | null): T | undefined => (id ? rows.find((t) => t.id === id) : undefined);

  function pick(id: string, shift: boolean) {
    if (inertRef.current) return;
    setPicked((prev) => {
      const next = new Set(prev);
      if (shift && lastPick) rangeBetween(rows.map((t) => t.id), lastPick, id).forEach((x) => next.add(x));
      else if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });
    setLastPick(id);
  }
  const pickAll = () => { if (!inertRef.current) setPicked(allPicked ? new Set() : new Set(rows.map((t) => t.id))); };
  const clearPicks = () => { setPicked(new Set()); setLastPick(null); };

  /**
   * Opens the edit row on a row, with `field`'s box (or Payee) ready to type in; `split`: already a split (the row menu's
   * Split, which a reconciled row does not offer). A reconciled row opens at once too (owner, 8 December 2026): only Save asks,
   * when the server refuses a change to a locked field (`askUnlockSave`).
   */
  function edit(t: T, field: EntryFocus | null = null, split = false) {
    if (inertRef.current || askingNow()) return;
    setAdding(false);
    setEditField(field);
    setEditSplit(split);
    setEditing(t.id);
  }
  /**
   * A change of category on `list` (the quick category pick on one row, or Change category on ticked rows): sent at once, a
   * reconciled row included (owner, 8 December 2026: a category change never asks because a row is reconciled), after the
   * allocations question when the server's preview moves something (`askMoves`). Resolves to the write's answer (undefined if
   * refused), or `KEPT` when the question was answered Cancel or closed unanswered, or another question was already open.
   */
  function changeCategoryOf(list: T[], send: (move: boolean | undefined) => Promise<unknown>, { current, preview }:
    { current?: string; preview: () => Promise<AllocationMoves> }): Promise<unknown> {
    if (inertRef.current || askingNow()) return Promise.resolve(KEPT);
    if (current) select(current);
    return askMoves(list.map((t) => t.id), preview, send);
  }
  /**
   * The allocations question (SPEC 4.4): asks the server what the change would move of past months' allocations and, when that
   * is anything, asks "Move past allocations too?" in the bar above the list; otherwise sends the change as it is. A refused
   * preview (the change itself would be refused) shows the server's words and sends nothing. Resolves to the write's answer,
   * or `KEPT` when Cancel was the answer or the question closed unanswered.
   */
  async function askMoves(ids: string[], preview: () => Promise<AllocationMoves>, send: (move: boolean | undefined) => Promise<unknown>, onRefused?: () => void): Promise<unknown> {
    if (inertRef.current || moveAsk || previewing.current) return KEPT;
    previewing.current = true;
    let moves: AllocationMoves;
    try {
      moves = await preview();
    } catch (e) {
      actions.toast(errorText(e));
      onRefused?.();
      return undefined;
    } finally {
      previewing.current = false;
    }
    // Nothing to ask. A preview naming left-out months sends No (`moveAllocations: false`), so the write's answer names the months
    // its own plan left out; one naming nothing sends no choice.
    if (!moves.months.length) return send(moves.leftOut.length ? false : undefined);
    return new Promise((resolve) => setMoveAsk({ ids, moves, send, resolve }));
  }
  /**
   * The quick category pick on an idle row (a category id, or `UNALLOCATED_OPTION` for income). It makes the row current first,
   * so the focus comes back to it when a question closes.
   */
  function pickCategory(t: T, value: string, label: string) {
    void changeCategoryOf([t], async (move) => actions.setCategory(t, value, label, move), {
      current: t.id, preview: () => actions.api.previewTransactionMoves(t.id, categoryBody(value)),
    });
  }
  /** Change category on ticked rows, by the selection bar: a category id, or `UNALLOCATED_OPTION` for income. */
  function setCategoryOf(list: T[], categoryId: string, label: string) {
    const ids = list.map((t) => t.id);
    void label;
    return changeCategoryOf(list, (move) => actions.bulk(ids, 'setCategory', categoryId, [], move), {
      preview: () => actions.api.previewBulkMoves({ ids, action: 'setCategory', ...bulkTarget(categoryId) }),
    });
  }
  /** Answers the allocations question: Yes (`true`) sends the change with the moves, No (`false`) without. */
  function answerMoves(move: boolean) {
    const ask = moveAsk;
    if (!ask || inertRef.current) return;
    setMoveAsk(null);
    setBackToRow((n) => n + 1);
    void ask.send(move).then(ask.resolve, () => ask.resolve(undefined));
  }
  /** Closes the allocations question unanswered (Cancel, or its rows gone): nothing is sent. */
  function closeMoves(focusBack: boolean) {
    const ask = moveAsk;
    if (!ask) return;
    setMoveAsk(null);
    ask.resolve(KEPT);
    if (focusBack) setBackToRow((n) => n + 1);
  }
  function cancelMoves() { closeMoves(true); }
  /**
   * Asks "Unlock and save?" in the bar above the list (owner, 8 December 2026): the edit row's Save was refused because it changes a
   * field the reconcile locks. `send` saves the same change with `unlock: true`; `onKeep` hands the focus back to the edit row,
   * which stays open with what was typed.
   */
  function askUnlockSave(id: string, words: string, send: () => Promise<unknown>, onKeep: () => void) {
    if (inertRef.current) return;
    // A fresh Save replaces whatever the bar was asking: its own earlier question, the allocations question or Delete's.
    closeMoves(false);
    setDeleting(null);
    setUnlockAsk({ ids: [id], title: RECONCILED_TEXT.saveTitle, yes: RECONCILED_TEXT.saveYes, words, send, onKeep, edit: true });
  }
  /** The edit row's form changed, or the row closed: its Unlock and save is no longer about what it shows, so it goes. */
  function dropUnlockSave(id: string) {
    setUnlockAsk((ask) => (ask?.edit && ask.ids[0] === id ? null : ask));
  }
  /** The tick on a row: a reconciled one asks "Unlock and mark not cleared?" first (owner, 8 December 2026). */
  function tick(t: T) {
    if (inertRef.current) return;
    if (t.state !== 'reconciled') return actions.toggle(t);
    if (askingNow()) return;
    select(t.id);
    setUnlockAsk({ ids: [t.id], title: RECONCILED_TEXT.unclearTitle, yes: RECONCILED_TEXT.unclearYes, words: RECONCILED_TEXT.unclear(t.payeeName),
      send: () => actions.unlockAndUnclear(t) });
  }
  /** Closes Unlock and save unanswered (Cancel, or its row gone): nothing is sent and the edit row stays open. */
  function closeUnlock(handBack: boolean) {
    const ask = unlockAsk;
    if (!ask) return;
    setUnlockAsk(null);
    if (handBack && ask.onKeep) ask.onKeep();
    else if (handBack) setBackToRow((n) => n + 1);
  }
  function keepUnlock() { closeUnlock(true); }
  function confirmUnlock() {
    const ask = unlockAsk;
    if (!ask || inertRef.current) return;
    setUnlockAsk(null);
    void ask.send();
  }
  /**
   * Closes any question in the bar above the list unanswered (Delete's and the category question): a page calls it when its
   * filters or search change, so a question never outlives the list it was asked about.
   */
  function dropQuestions() {
    setDeleting(null);
    closeUnlock(false);
    closeMoves(false);
  }
  // The current row as of the last click, read by the next click before React has drawn the first (a double click's
  // second click arrives before the re-render in some browsers and in tests). Kept in step with cur on every render.
  const clickedCur = useRef<string | null>(null);
  clickedCur.current = cur;
  function select(id: string) { clickedCur.current = id; setCur(id); }
  /**
   * A click on a row: the first makes it current, a click on the current row opens it, as E does, with the box under
   * the clicked cell ready to type in (owner, 1 December 2026).
   */
  function rowClick(t: T, field: EntryFocus | null) {
    if (clickedCur.current === t.id) edit(t, field ?? (t.state === 'reconciled' ? 'payee' : null));
    else select(t.id);
  }
  /**
   * The one rule for what the row menu and the A, C and Delete keys act on (owner review, 2 December 2026): the ticked rows
   * when the row is one of them, otherwise that row alone.
   */
  const targetsFor = (t: T): T[] => (picked.has(t.id) ? pickedRows : [t]);
  /** Delete asks first, in the bar above the list; reconciled rows are left alone. */
  function askDelete(list: T[]) {
    if (inertRef.current) return;
    const open = list.filter((t) => t.state !== 'reconciled');
    const only = list.length === 1 ? list[0] : undefined;
    // One reconciled row asks to unlock and delete it (owner, 8 December 2026); several are left to be unlocked one at a time.
    if (!open.length && only) {
      setUnlockAsk({ ids: [only.id], title: RECONCILED_TEXT.deleteTitle, yes: RECONCILED_TEXT.deleteYes, words: RECONCILED_TEXT.delete(only.payeeName),
        send: () => removeRows([only], true) });
      return;
    }
    if (!open.length) return actions.toast(RECONCILED_TEXT.severalLocked);
    setDeleting({ list: open, skipped: list.length - open.length });
  }
  // When the Delete bar closes, the focus goes back to the current row's tick box, where Space ticks the row (as it does
  // anywhere in the list) and the register's keys act; never its keyboard-only Edit control, where Space would open it.
  const [backToRow, setBackToRow] = useState(0);
  useEffect(() => {
    if (backToRow) scrollRef.current?.querySelector<HTMLElement>('tr.cur input[type=checkbox]')?.focus();
  }, [backToRow, scrollRef]);
  // An arrow pressed on a tick box: the focus follows the current row onto its own tick box, once it is drawn.
  const [tickToCur, setTickToCur] = useState(0);
  useEffect(() => {
    if (tickToCur) scrollRef.current?.querySelector<HTMLElement>('tr.cur input[type=checkbox]')?.focus();
  }, [tickToCur, scrollRef]);
  function keepDelete() {
    setDeleting(null);
    setBackToRow((n) => n + 1);
  }
  async function confirmDelete() {
    if (!deleting || inertRef.current) return;
    const { list } = deleting;
    setDeleting(null);
    await removeRows(list, false);
  }
  /** Deletes `list` (one row with `unlock`: Unlock and delete), moving the current row on to the next one still listed. */
  async function removeRows(list: T[], unlock: boolean) {
    setBackToRow((n) => n + 1);
    // The current row moves to the next row still listed.
    const gone = new Set(list.map((t) => t.id));
    const at = cur ? order.indexOf(cur) : -1;
    const next = order.slice(Math.max(0, at)).find((id) => !gone.has(id)) ?? order.slice(0, Math.max(0, at)).reverse().find((id) => !gone.has(id)) ?? null;
    const one = list.length === 1 ? list[0] : undefined;
    const done = one
      ? await actions.run(() => (unlock ? actions.api.deleteTransaction(one.id, true) : actions.api.deleteTransaction(one.id)), () => (unlock ? 'Unlocked and deleted' : 'Deleted'), undefined,
        actions.stepNamed(() => UNDO_TEXT.deleted(actions.about(one))))
      : await actions.bulk(list.map((t) => t.id), 'delete', undefined, list);
    if (!done) return;
    setPicked((prev) => new Set([...prev].filter((id) => !gone.has(id))));
    if (cur && gone.has(cur)) setCur(next);
    setBackToRow((n) => n + 1);
  }
  /** C on the rows `targetsFor` gives: one row's tick, or several marked cleared (not cleared when none is left to clear). */
  function toggleRows(list: T[]) {
    if (inertRef.current) return;
    const one = list.length === 1 ? list[0] : undefined;
    if (one) return tick(one);
    if (!list.length) return;
    const toClear = list.some((t) => actions.shown(t).state === 'uncleared');
    void actions.bulk(list.map((t) => t.id), toClear ? 'clear' : 'unclear', undefined, list);
  }
  /** Duplicate opens an unsaved copy of the row in the add row, on its Date with the calendar open. */
  function duplicate(t: T) {
    if (adding || editing || inertRef.current || askingNow()) return;
    setTemplate(t);
    setAdding(true);
  }
  /** A new row is finished with: saved, cancelled, or saved with another to follow (`after`, Save & Add), which opens empty. */
  function added(saved?: TransactionBase, after?: NextEntry) {
    setTemplate(null);
    if (after) return setNext((was) => ({ ...after, n: (was?.n ?? 0) + 1 }));
    setAdding(false);
    if (saved) setCur(saved.id);
  }
  function startAdding() { if (!mayEdit || askingNow()) return; setEditing(null); setTemplate(null); setAdding(true); }
  /** Opens the row menu for a row at a point; a row that is not one of several ticked becomes the current row. */
  function openMenu(t: T, x: number, y: number) {
    if (inertRef.current) return;
    if (heldRef.current && picked.has(t.id)) { actions.toast(heldRef.current); return; }
    const list = targetsFor(t);
    if (list.length === 1) select(t.id);
    setMenu({ list, x, y, back: document.activeElement instanceof HTMLElement ? document.activeElement : null });
  }
  /** The link icon of a proposed match (SPEC 4.19): a menu beneath it offering Unmatch, for that row alone. */
  function matchMenu(t: T, e: ReactMouseEvent<HTMLElement>) {
    if (adding || editing || askingNow() || inertRef.current) return;
    const r = e.currentTarget.getBoundingClientRect();
    select(t.id);
    setMenu({ list: [t], x: r.left, y: r.bottom, back: e.currentTarget, only: 'unmatch' });
  }
  function rowMenu(t: T, e: ReactMouseEvent) {
    // No menu while a row is being edited or a question is asked in the bar above the list: the browser's own menu.
    if (adding || editing || deleting || asking || unlockAsk || moveAsk || inertRef.current) return;
    e.preventDefault();
    openMenu(t, e.clientX, e.clientY);
  }
  /** The menu's choices; Change category (`category`) goes to `onCategory`, the page's. */
  function menuAction(go: MenuAction, onCategory?: (list: T[]) => void) {
    const list = menu?.list ?? [];
    setMenu(null);
    const one = list[0];
    if (!one || inertRef.current) return;
    if (go === 'edit') edit(one);
    else if (go === 'category') onCategory?.(list);
    else if (go === 'split') edit(one, null, true);
    else if (go === 'approve') actions.approve(list);
    else if (go === 'clear' || go === 'unclear') {
      // The choice says the state it wants, whatever a tick on its way shows.
      if (one.state === 'reconciled' && list.length === 1) tick(one);
      else if (list.length === 1) actions.mark(one, go === 'clear' ? 'cleared' : 'uncleared');
      else void actions.bulk(list.map((t) => t.id), go, undefined, list);
    } else if (go === 'duplicate') duplicate(one);
    else if (go === 'merge') void actions.merge(list);
    else if (go === 'unmatch') void actions.unmatch(one);
    else askDelete(list);
  }
  function closeMenu(refocus: boolean) {
    const back = menu?.back;
    setMenu(null);
    if (refocus && back?.isConnected) back.focus();
  }

  // A row being edited that has left the list (another filter or range) is closed, so the list's keys, its menu and Undo act
  // again; anything typed in that row is lost. Judged on live rows only: borrowed rows are not the list.
  const rowIds = order.join(' ');
  useEffect(() => {
    if (inert) return;
    const shown = new Set(rowIds.split(' '));
    if (editing && !shown.has(editing)) setEditing(null);
  }, [rowIds, inert, editing]);
  // Unlock and save is about the row being edited: another row opened, or none, takes it away.
  useEffect(() => { setUnlockAsk((ask) => (ask?.edit && ask.ids[0] !== editing ? null : ask)); }, [editing]);
  // A question in the bar above the list is about rows on screen: it closes unanswered when one of them leaves the list or
  // the rows become borrowed (a new read loading), so Yes never reaches rows the person no longer sees (review, 4 December 2026).
  const closeUnlockRef = useRef(closeUnlock);
  closeUnlockRef.current = closeUnlock;
  const closeMovesRef = useRef(closeMoves);
  closeMovesRef.current = closeMoves;
  useEffect(() => {
    const shown = new Set(rowIds.split(' '));
    const gone = (ids: string[]) => inert || ids.some((id) => !shown.has(id));
    if (deleting && gone(deleting.list.map((t) => t.id))) setDeleting(null);
    if (unlockAsk && gone(unlockAsk.ids)) closeUnlockRef.current(false);
    if (moveAsk && gone(moveAsk.ids)) closeMovesRef.current(false);
  }, [rowIds, inert, deleting, unlockAsk, moveAsk]);

  // Undo and redo (SPEC 4.14). After one, the first of its rows on screen becomes the current row once the list has been
  // read again; the selection clears. Focus is left where it was.
  const [currentAfterUndo, setCurrentAfterUndo] = useState<string[] | null>(null);
  // Counts those placings, so the row is drawn and scrolled to though it was the current row already.
  const [placed, setPlaced] = useState(0);
  // While Delete or the page asks in the bar above the list, undo and redo wait (buttons and keys) for the answer.
  const undo = useUndoControls(undoPage, adding || editing !== null ? UNDO_TEXT.rowOpen : deleting || asking || unlockAsk || moveAsk ? UNDO_TEXT.answerFirst : null, (r) => {
    setPicked(new Set());
    onUndone?.();
    setCurrentAfterUndo(r.transactionIds);
  });
  useEffect(() => {
    if (!currentAfterUndo) return;
    const shown = new Set(rowIds.split(' '));
    const first = currentAfterUndo.find((id) => shown.has(id));
    if (first) { setCur(first); setPlaced((n) => n + 1); }
    setCurrentAfterUndo(null);
  }, [currentAfterUndo, rowIds]);

  // Keyboard shortcuts from the mock-up. Keys typed into a box are left alone.
  // The page's question (All accounts' change of everything matching), Unlock and save or the allocations question, under one rule.
  const question = asking ?? (unlockAsk ? { onYes: confirmUnlock, onKeep: keepUnlock } : moveAsk ? { onYes: () => answerMoves(true), onKeep: cancelMoves } : null);
  const latest = useRef({ order, cur, byId, pick, edit, targetsFor, askDelete, keepDelete, confirmDelete, toggleRows, duplicate, openMenu, menu, deleting, asking: question, adding, editing, pageKey, moveKey, onEscape, mayEdit });
  latest.current = { order, cur, byId, pick, edit, targetsFor, askDelete, keepDelete, confirmDelete, toggleRows, duplicate, openMenu, menu, deleting, asking: question, adding, editing, pageKey, moveKey, onEscape, mayEdit };
  useEffect(() => {
    const isRowTick = (el: EventTarget | null) =>
      el instanceof HTMLInputElement && el.type === 'checkbox' && !!el.closest('tbody') && !!scrollRef.current?.contains(el);
    function onKey(e: KeyboardEvent) {
      const s = latest.current;
      // The row menu has its own keys.
      if (s.menu) return;
      // While Delete asks, only Enter (yes), Escape (keep) and Tab act; Enter or Space on one of its buttons presses it.
      // The page's own question in the bar above the list (All accounts), under the same rule as Delete's.
      if (s.asking) {
        // A key a control already handled (an open list's Enter, a box's Escape) never answers it.
        if (e.defaultPrevented) return;
        if (e.repeat && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); return; }
        if (e.key === 'Escape') { e.preventDefault(); s.asking.onKeep(); }
        else if (e.key === 'Enter' && !(e.target instanceof HTMLButtonElement) && !e.ctrlKey && !e.metaKey && !e.altKey && !e.shiftKey) { e.preventDefault(); s.asking.onYes(); }
        return;
      }
      if (s.deleting) {
        if (e.defaultPrevented) return;
        // A key still held from whatever opened the question must not answer it: a repeating Enter or Space does nothing.
        if (e.repeat && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); return; }
        if (e.key === 'Escape') { e.preventDefault(); s.keepDelete(); }
        else if (e.key === 'Enter' && !(e.target instanceof HTMLButtonElement) && !e.ctrlKey && !e.metaKey && !e.altKey && !e.shiftKey) { e.preventDefault(); void s.confirmDelete(); }
        return;
      }
      // A row's tick box is not a box typed in: the register's keys act from it (the focus goes there after Delete asks),
      // except Space, which the browser turns into a click on it that ticks the row. Only while no row is being added or
      // edited: Tab from an open row reaches the next row's box, and no key there may act on the list or the open row.
      const tick = isRowTick(e.target) && !s.adding && !s.editing;
      if (e.key === 'Escape') {
        if (e.defaultPrevented) return;
        if (isTyping(e.target) && !tick && e.target !== searchRef.current) return;
        setAdding(false); setEditing(null); s.onEscape?.(); setPicked(new Set());
        return;
      }
      if ((isTyping(e.target) && !tick) || document.querySelector('.veil')) return;
      // View only: the keys that move and search act as below; every other is the browser's own.
      if (!s.mayEdit) {
        if (e.ctrlKey || e.metaKey || e.altKey) return;
        if (s.moveKey?.(e)) { e.preventDefault(); return; }
        if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp' && e.key !== '/') return;
      }
      if (tick && e.key === ' ') return;
      if (e.target instanceof HTMLButtonElement && (e.key === 'Enter' || e.key === ' ')) return;
      // The Menu key or Shift+F10 opens the row menu on the current row, under its date.
      if ((e.key === 'ContextMenu' || (e.key === 'F10' && e.shiftKey && !e.ctrlKey && !e.metaKey && !e.altKey)) && !s.adding && !s.editing && !s.deleting) {
        const t = s.byId(s.cur);
        const row = t ? scrollRef.current?.querySelector('tr.cur') : null;
        if (!t || !row) return;
        e.preventDefault();
        const r = row.getBoundingClientRect();
        s.openMenu(t, r.left + 48, r.bottom);
        return;
      }
      // Ctrl+Z and Ctrl+Y belong to useUndoControls, which has its own rule for where focus may be.
      if (e.ctrlKey || e.metaKey || e.altKey) return;
      const at = s.cur ? s.order.indexOf(s.cur) : -1;
      const k = e.key.toLowerCase();
      // A, C, D, G and Delete act on rows: never with Shift, and never while a row is open. A, C, G and Delete act on what
      // `targetsFor` gives for the current row.
      const rowKey = !e.shiftKey && !s.adding && !s.editing;
      const targets = () => { const t = s.byId(s.cur); return t ? s.targetsFor(t) : []; };
      // The ticked rows stand for more than is loaded: only Change category (the page's G) reaches them.
      if (rowKey && heldRef.current && (k === 'a' || k === 'c' || e.key === 'Delete')) {
        if (!e.repeat) actions.toast(heldRef.current);
        e.preventDefault();
        return;
      }
      // From a tick box the focus moves with the current row, onto its box, so Space ticks the row that is highlighted.
      // Focusing a box makes its row current (TransactionRow), so every key here, the arrows included, acts on that row.
      if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
        setCur(s.order[e.key === 'ArrowDown' ? Math.min(s.order.length - 1, at + 1) : Math.max(0, at - 1)] ?? null);
        if (tick) setTickToCur((n) => n + 1);
      }
      else if (e.key === ' ') { const t = s.byId(s.cur); if (t) s.pick(t.id, e.shiftKey); }
      else if (k === 'a' && rowKey) { if (e.repeat || inertRef.current) return; actions.approve(targets()); }
      else if (k === 'c' && rowKey) { if (e.repeat) return; s.toggleRows(targets()); }
      else if (k === 'd' && rowKey) { const t = s.byId(s.cur); if (t && !e.repeat) s.duplicate(t); else return; }
      else if (e.key === 'Delete' && rowKey) { const list = targets(); if (list.length && !e.repeat) s.askDelete(list); else return; }
      else if (k === 'e' || e.key === 'Enter') { const t = s.byId(s.cur); if (t) s.edit(t); else return; }
      else if (k === 'n') { setEditing(null); setTemplate(null); setAdding(true); }
      else if (e.key === '/') searchRef.current?.focus();
      else if (!s.moveKey?.(e) && !s.pageKey?.(e, s.byId(s.cur), targets, rowKey && !inertRef.current)) return;
      e.preventDefault();
    }
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [actions, scrollRef, searchRef]);

  // Keep the current row in view as the arrows move it.
  useEffect(() => {
    scrollRef.current?.querySelector('tr.cur')?.scrollIntoView?.({ block: 'nearest' });
  }, [cur, placed, scrollRef]);
  useEffect(() => { if (adding && scrollRef.current) scrollRef.current.scrollTop = 0; }, [adding, next, scrollRef]);

  return {
    mayEdit, adding, setAdding, added, next, editing, setEditing, editField, editSplit, cur, setCur, select, picked, setPicked, pickedRows, allPicked,
    unlockAsk, askUnlockSave, dropUnlockSave, tick, keepUnlock, confirmUnlock, pickCategory, setCategoryOf, dropQuestions,
    moveAsk, askMoves, answerMoves, cancelMoves,
    pick, pickAll, clearPicks, edit, rowClick, targetsFor, askDelete, keepDelete, confirmDelete, deleting, toggleRows, duplicate, template, setTemplate,
    startAdding, placed, shown: actions.shown, menu, openMenu, rowMenu, matchMenu, menuAction, closeMenu, undo,
  };
}
