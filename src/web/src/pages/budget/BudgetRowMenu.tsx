import { useEffect, useRef, useState, type KeyboardEvent, type MouseEvent, type ReactNode } from 'react';
import { api, errorText } from '../../api';
import type { BudgetCategory, BudgetMonth } from '../../api/types';
import { beginReturn, endReturn, isReturnSending, useReturnsSending } from '../../budget/hideSending';
import { findCategory, hideAsk, isHiddenIn } from '../../budget/logic';
import { BUFFER_TEXT, HIDE_TEXT } from '../../labels';
import { useInvalidatePlan } from '../../queries';
import { ContextMenu, type MenuEntry } from '../../ui/ContextMenu';
import { useToast } from '../../ui/Toast';
import { useOpenWindow } from '../../windows/BudgetWindows';
import { UNALLOCATED_SIDE, type Mover } from './useMove';
import { RenameBox, type Renaming } from './RenameBox';
import { HideBox } from './HideBox';

type Go = 'needs' | 'move' | 'rename' | 'hide' | 'show' | 'cats';

/**
 * What the menu offers for a category (mockups/budget.html, rmenuItems). A choice that cannot act says why, in the
 * server's words: Set Needs and Move money on a category holding line items (judged from the budget as sent, hidden line
 * items included), Set Needs on a card's payment category and on the monthly buffer while it is in effect. There is no Delete: that stays in the Categories window.
 */
function menuItems(c: BudgetCategory, holdsItems: boolean, isBuffer: boolean, hiddenParent: BudgetCategory | null): MenuEntry<Go>[] {
  const card = c.kind === 'cardPayment';
  return [
    {
      go: 'needs', label: 'Set Needs', key: 'N',
      off: holdsItems ? `${c.name} holds line items. Set Needed amounts on its line items instead.`
        : card ? `${c.name} is a card's payment category; it fills itself as you spend on the card, so it takes no Needed amount.`
        // The server's words for a Needed amount on the buffer in effect (SPEC 4.9, buffer_takes_no_need).
        : isBuffer ? BUFFER_TEXT.takesNoNeed(c.name) : '',
    },
    { go: 'move', label: c.figures.availableCents < 0 ? 'Cover overspending' : 'Move money', key: 'M', off: holdsItems ? `${c.name} holds line items. Move money from one of its line items.` : '' },
    { go: 'rename', label: 'Rename', key: 'R', off: '' },
    // A hidden category or line item the page still shows (its month is not zero, `visibleGroups`) offers Show in Hide's
    // place. A line item hidden only through its parent names the parent: showing the line item alone would change nothing.
    c.isHidden ? { go: 'show', label: 'Show', key: 'S', off: '' }
      : hiddenParent ? { go: 'show', label: `Show ${hiddenParent.name}`, key: 'S', off: '' }
        : { go: 'hide', label: 'Hide', key: 'H', off: '' },
    { go: 'cats', label: 'Edit categories', key: 'E', off: '', separatorBefore: true },
  ];
}

interface Open { id: string; x: number; y: number; back: HTMLElement }


/** What a List or Runway row, or a Board tile, needs from the row menu: its handlers and its name (or Rename's box). */
export interface RowMenuHooks {
  /** The row's or tile's right-click and keys (the Menu key, Shift+F10). */
  props: (c: BudgetCategory) => { 'data-cat': string; onContextMenu: (e: MouseEvent<HTMLElement>) => void; onKeyDown: (e: KeyboardEvent<HTMLElement>) => void };
  /** The category's name, or the box Rename puts in its place. */
  name: (c: BudgetCategory) => ReactNode;
  /** Whether Rename's box is in this category's row (a Board tile is then not a button). */
  renaming: (c: BudgetCategory) => boolean;
}

/**
 * The budget page's row menu (owner, 2 December 2026; mockups/budget.html): right-click a category or line item (a List
 * or Runway row, or a Board tile), or press the Menu key or Shift+F10 on it. Set Needs opens the need window, Move money
 * (Cover overspending when overspent) the move box, Rename puts a box in place of the name, Hide hides it (asking first,
 * `HideBox`, when it holds money or is overspent; owner, 3 December 2026), Show (in Hide's place on a hidden category the
 * page still shows) shows it again, and Edit categories opens the Categories window at it. It is the register's row menu in look and keys (`ContextMenu`).
 * `data` is the budget on screen (shown categories), whose budget every write goes to; `mayAllocate` judges from the
 * budget as sent whether a category holds line items.
 */
export function useBudgetRowMenu({ data, mayAllocate, mover, onSelect, onNeed, layout }: {
  data: BudgetMonth | undefined; mayAllocate: (c: BudgetCategory) => boolean; mover: Mover;
  onSelect: (id: string) => void; onNeed: (id: string) => void; layout: 'list' | 'runway' | 'board';
}): { hooks: RowMenuHooks; menu: ReactNode; asking: boolean } {
  const [open, setOpen] = useState<Open | null>(null);
  const [renaming, setRenaming] = useState<Renaming | null>(null);
  const renamingRef = useRef(renaming);
  renamingRef.current = renaming;
  const saving = useRef(false);
  const toast = useToast();
  const invalidate = useInvalidatePlan();
  const openWindow = useOpenWindow();
  const category = (id: string) => (data ? findCategory(data.groups, id) : undefined);
  /** The category a line item sits under, while that category is hidden (the line item is then hidden through it). */
  const hiddenParentOf = (id: string): BudgetCategory | null =>
    data?.groups.flatMap((g) => g.categories).find((x) => x.isHidden && x.items.some((i) => i.id === id)) ?? null;
  const rowOf = (id: string) => document.querySelector<HTMLElement>(`[data-cat="${id}"]`);
  // The row to give the focus back to once Rename's box has gone (a Board tile is a button again only then), or once a
  // hide or show has landed. `group` names the row's group: when a hide took the row off the page, the focus goes to that
  // group's fold button on its heading, or failing that to the first row on the page, never left on nothing.
  const [refocus, setRefocus] = useState<{ id: string; group?: string } | null>(null);
  const renamingId = renaming?.id ?? null;
  // Only when no Rename box is open and the focus has not gone to something the person chose meanwhile.
  useEffect(() => {
    if (!refocus) return;
    setRefocus(null);
    if (renamingId) return;
    const now = document.activeElement;
    if (now && now !== document.body) return;
    const row = rowOf(refocus.id);
    if (row) { row.focus(); return; }
    if (!refocus.group) return;
    const heading = Array.from(document.querySelectorAll<HTMLElement>('button.twist[aria-label]'))
      .find((b) => b.getAttribute('aria-label') === `Hide categories in ${refocus.group}` || b.getAttribute('aria-label') === `Show categories in ${refocus.group}`);
    (heading ?? document.querySelector<HTMLElement>('[data-cat]'))?.focus();
  }, [refocus, renamingId]);

  function show(c: BudgetCategory, el: HTMLElement, x?: number, y?: number) {
    if (mover.open) mover.close(true);
    setHiding(null);
    onSelect(c.id);
    if (x === undefined || y === undefined) {
      // From the keyboard: under the row's name.
      const b = (el.querySelector('td.name, :scope > span') ?? el).getBoundingClientRect();
      x = b.left + 24;
      y = b.bottom;
    }
    setOpen({ id: c.id, x, y, back: el });
  }
  function close(refocus: boolean) {
    const back = open?.back;
    setOpen(null);
    if (refocus && back?.isConnected) back.focus();
  }

  /** Hides or shows a category; the row gets the focus back if it is still on the page. Never an undo step (SPEC 4.14). */
  async function setHidden(c: BudgetCategory, isHidden: boolean, budgetId: string) {
    try {
      await api.forBudget(budgetId).updateCategory(c.id, { isHidden });
      toast(isHidden ? HIDE_TEXT.hidden(c.name) : HIDE_TEXT.shown(c.name));
    } catch (e) {
      toast(errorText(e));
    } finally {
      const group = data?.groups.find((g) => g.categories.some((x) => x.id === c.id || x.items.some((i) => i.id === c.id)))?.name;
      await invalidate(budgetId);
      setRefocus({ id: c.id, group });
    }
  }

  // ---------- Hide's question (owner, 3 December 2026) ----------
  /**
   * The open question: which category and its row, the write target it was asked on, and a refusal of its Return and hide
   * in the server's words (`error`). The words live only in the question, so whatever drops the question (Cancel, Escape,
   * a click elsewhere, Cover overspending, opening the row menu for Show or another Hide) drops them with it, and they never
   * show under another question. `n` tells this question from a later one on the same row. The category and what is
   * asked are read from the data on screen each render, so the figure asked about and sent is always the server's current one.
   */
  const [hiding, setHiding] = useState<{ id: string; back: HTMLElement; key: string | null; error: string; n: number } | null>(null);
  const asked = useRef(0);
  /**
   * Rows whose Return and hide is on its way, kept for the whole budget (`hideSending`, shared with the Categories window).
   * Once sent a Return completes: its Return button reads busy, a click elsewhere leaves its box open, and Hide on that row
   * does nothing. Escape and Cancel close the box, saying the Return is still on its way; its outcome is then a toast.
   */
  const sendingIds = useReturnsSending(data?.budgetId);
  const targetKey = mover.target ? `${mover.target.budgetId}|${mover.target.month}|${mover.target.mode}` : null;
  const hidingCat = hiding ? category(hiding.id) : undefined;
  const hidingAsk = hidingCat && data ? hideAsk(hidingCat, data.buffer?.categoryId === hidingCat.id) : null;
  // Gone for good when the month, mode or budget on screen changes, the category leaves the page, or there is nothing
  // left to ask (its Available became zero meanwhile).
  const hidingLive = hiding && hidingAsk && hidingAsk.kind !== 'now' && hiding.key === targetKey ? { ...hiding, ask: hidingAsk } : null;
  /**
   * A question that goes by itself (a refresh after `return_changed` leaves nothing to return, or the month or the category
   * left the screen) hands its refusal to a toast, so a refusal is never lost; nothing is hidden either way. A refusal that
   * arrives after its question was closed is a toast too (`returnAndHide`).
   */
  const hidingGone = hiding !== null && !hidingLive;
  const goneError = hidingGone ? hiding.error : '';
  const goneBack = hidingGone ? hiding.back : null;
  useEffect(() => {
    if (!hidingGone) return;
    if (goneError) toast(goneError);
    setHiding(null);
    // The box's controls went with it: the focus goes back to the row unless the person put it somewhere.
    const now = document.activeElement;
    if ((!now || now === document.body) && goneBack?.isConnected) goneBack.focus();
  }, [hidingGone, goneError, goneBack, toast]);
  const hidingNow = useRef(hiding);
  hidingNow.current = hidingLive;
  function closeHiding(keepFocus?: boolean) {
    const h = hiding;
    if (h && data && isReturnSending(data.budgetId, h.id)) toast(HIDE_TEXT.stillOnWay);
    setHiding(null);
    if (h && !keepFocus && h.back.isConnected) h.back.focus();
  }

  /**
   * Return and hide: an ordinary move of exactly the server's returnable figure (`funding.returnableCents`, what can come out
   * without overspending a later month) from the category to Unallocated in the month on screen (one undo step), then the hide. Two requests: a refused move hides nothing (its words show in the box); if the
   * move lands and the hide is then refused, the money stays returned (undo puts it back) and the refusal is shown.
   */
  async function returnAndHide(c: BudgetCategory, cents: number, n: number): Promise<string | null> {
    const budgetId = mover.target?.budgetId;
    if (!budgetId) return 'Wait for the month to load, then try again.';
    if (!beginReturn(budgetId, c.id)) return null;
    // The server checks the figure again in its transaction: changed since it was read, nothing moves (return_changed).
    setHiding((cur) => (cur?.n === n ? { ...cur, error: '' } : cur));
    let refused: string | null;
    try {
      refused = await mover.moveOnly({ id: c.id, name: c.name }, UNALLOCATED_SIDE, cents, cents);
    } finally {
      endReturn(budgetId, c.id);
    }
    if (refused) {
      // Into the question that sent it, while it is still open; otherwise the words are a toast.
      if (hidingNow.current?.n === n) setHiding((cur) => (cur?.n === n ? { ...cur, error: refused } : cur));
      else toast(refused);
      return refused;
    }
    // A move that lands closes any question on its row, whichever press opened it.
    setHiding((cur) => (cur?.id === c.id ? null : cur));
    await setHidden(c, true, budgetId);
    return null;
  }

  /** Where the move box opens for a row: the List's own figure, otherwise the explain panel's (the row is selected). */
  const moveAnchor = (back: HTMLElement) => (layout === 'list' ? back.querySelector<HTMLElement>('td:last-child button') : null)
    ?? document.querySelector<HTMLElement>('.detail button.move') ?? back;

  function act(go: Go) {
    const o = open;
    const c = o && category(o.id);
    if (!o || !c || !data) return close(false);
    const ask = go === 'hide' ? hideAsk(c, data.buffer?.categoryId === c.id) : null;
    close(go === 'needs' || go === 'show' || (ask?.kind === 'now'));
    if (go === 'needs') onNeed(c.id);
    else if (go === 'move') mover.toggle(c, moveAnchor(o.back));
    else if (go === 'rename') setRenaming({ id: c.id, draft: c.name, err: '', select: true });
    else if (go === 'show') void setHidden(c.isHidden ? c : hiddenParentOf(c.id) ?? c, false, data.budgetId);
    else if (ask) {
      // Nothing while this row's Return and hide is on its way, and a toast says so: it completes first.
      if (isReturnSending(data.budgetId, c.id)) { toast(HIDE_TEXT.stillOnWay); return; }
      if (ask.kind === 'now') void setHidden(c, true, data.budgetId);
      else setHiding({ id: c.id, back: o.back, key: targetKey, error: '', n: ++asked.current });
    } else openWindow({ kind: 'categories', at: c.id, back: o.back });
  }

  // ---------- Rename ----------
  /** Saves Rename's box; after Enter the focus goes back to the row, after leaving the box it stays where it went. */
  async function save(refocusRow: boolean) {
    const r = renamingRef.current;
    const c = r && category(r.id);
    if (!r || !c || !data || saving.current) return;
    const name = r.draft.trim().split(/\s+/).filter(Boolean).join(' ');
    if (!name || name === c.name) { renamingRef.current = null; setRenaming(null); if (refocusRow) setRefocus({ id: r.id }); return; }
    saving.current = true;
    const budgetId = data.budgetId;
    try {
      await api.forBudget(budgetId).updateCategory(c.id, { name });
      if (renamingRef.current?.id === r.id) renamingRef.current = null;
      setRenaming((cur) => (cur?.id === r.id ? null : cur));
      toast(`Renamed to ${name}`);
      if (refocusRow) setRefocus({ id: r.id });
    } catch (e) {
      const err = errorText(e);
      setRenaming((cur) => (cur?.id === r.id ? { ...cur, err } : cur));
    } finally {
      saving.current = false;
      await invalidate(budgetId);
    }
  }
  function cancel() {
    const r = renamingRef.current;
    // Gone before the focus moves, so leaving the box does not save it.
    renamingRef.current = null;
    setRenaming(null);
    if (r) setRefocus({ id: r.id });
  }

  const hooks: RowMenuHooks = {
    props: (c) => ({
      'data-cat': c.id,
      onContextMenu: (e) => {
        // In Rename's box, the browser's own menu.
        if (e.target instanceof HTMLInputElement) return;
        e.preventDefault();
        show(c, e.currentTarget, e.clientX, e.clientY);
      },
      onKeyDown: (e) => {
        if (e.target !== e.currentTarget) return;
        if (e.key === 'ContextMenu' || (e.key === 'F10' && e.shiftKey && !e.ctrlKey && !e.metaKey && !e.altKey)) {
          e.preventDefault();
          if (!e.repeat) show(c, e.currentTarget);
        }
      },
    }),
    name: (c) => (renaming?.id === c.id
      ? <RenameBox key={c.id} c={c} r={renaming} onDraft={(draft) => setRenaming((cur) => (cur ? { ...cur, draft, err: '' } : cur))} onSave={(byEnter) => void save(byEnter)} onCancel={cancel} />
      // A hidden category or line item the page still shows (its month is not zero) is marked so (owner, 3 December 2026),
      // a line item under a hidden category included.
      : data && isHiddenIn(data.groups, c.id) ? <><span>{c.name}</span><span className="tag hid">{HIDE_TEXT.mark}</span></> : c.name),
    renaming: (c) => renaming?.id === c.id,
  };

  const shown = open && category(open.id);
  const menu = (
    <>
      {shown && open && (
        <ContextMenu items={menuItems(shown, !mayAllocate(shown), !!data?.buffer?.inEffect && data.buffer.categoryId === shown.id, hiddenParentOf(shown.id))} label={`Actions for ${shown.name}`} x={open.x} y={open.y}
          onAction={act} onRefused={(why) => toast(why)} onClose={close} />
      )}
      {hidingLive && hidingCat && (
        <HideBox key={hidingLive.n} name={hidingCat.name} ask={hidingLive.ask} error={hidingLive.error} sending={sendingIds.has(hidingLive.id)} anchor={hidingLive.back} onClose={closeHiding}
          onReturn={() => {
            const ask = hidingLive.ask;
            return ask.kind === 'return' ? returnAndHide(hidingCat, ask.cents, hidingLive.n) : Promise.resolve(null);
          }}
          onCover={() => { setHiding(null); mover.toggle(hidingCat, moveAnchor(hidingLive.back)); }} />
      )}
    </>
  );
  // While Hide's question is open, Undo and Redo wait, as they do for the move box.
  return { hooks, menu, asking: hidingLive !== null };
}
