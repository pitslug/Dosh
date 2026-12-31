import { useCallback, useEffect, useRef, useState, type KeyboardEvent, type MouseEvent, type ReactNode } from 'react';
import { api, errorText } from '../../api';
import type { BudgetCategory, BudgetMonth } from '../../api/types';
import { beginHide, endHide, isHideSending, useHidesSending } from '../../budget/hideSending';
import { findCategory, hiddenEntries, hideAsk, hideReturnedWords, isSnoozed, maySnooze } from '../../budget/logic';
import { monthName } from '../../dates';
import { BUFFER_TEXT, HIDE_TEXT, SNOOZE_TEXT } from '../../labels';
import { useInvalidatePlan } from '../../queries';
import { useMayEdit } from '../../budgets/access';
import { ContextMenu, type MenuEntry } from '../../ui/ContextMenu';
import { useToast } from '../../ui/Toast';
import { useOpenWindow } from '../../windows/BudgetWindows';
import type { Mover } from './useMove';
import { RenameBox, type Renaming } from './RenameBox';
import { HideBox } from './HideBox';
import { NamePanel, type NamePanelState } from './NamePanel';
import { useHide } from './useHide';
import { useSnooze } from './useSnooze';

/** The rows of someone who may not change the budget (SPEC 4.39): no menu, no Rename and no name panel. */
const VIEW_ONLY: RowMenuHooks = {
  props: (c) => ({ 'data-cat': c.id, onContextMenu: () => undefined, onKeyDown: () => undefined }), name: (c) => c.name, renaming: () => false,
};

type Go = 'needs' | 'move' | 'snooze' | 'rename' | 'hide' | 'cats';

/**
 * What the menu offers for a category (mockups/budget.html, rmenuItems). A choice that cannot act says why, in the
 * server's words: Set Needs and Move money on a category holding line items (judged from the budget as sent, hidden line
 * items included), Set Needs on a card's payment category and on the monthly buffer while it is in effect. There is no
 * Delete: that stays in the Categories window. The page shows no hidden category, so there is no Show (owner, 4 December
 * 2026: Hidden, under the table, shows one again).
 */
function menuItems(c: BudgetCategory, holdsItems: boolean, isBuffer: boolean, data: BudgetMonth): MenuEntry<Go>[] {
  const card = c.kind === 'cardPayment';
  return [
    {
      go: 'needs', label: 'Set Needs', key: 'N',
      off: holdsItems ? `${c.name} holds line items. Set Needed amounts on its line items instead.`
        : card ? `${c.name} fills itself from card spending, so it takes no Needed amount.`
        // The server's words for a Needed amount on the buffer in effect (SPEC 4.9, buffer_takes_no_need).
        : isBuffer ? BUFFER_TEXT.takesNoNeed(c.name) : '',
    },
    { go: 'move', label: c.figures.availableCents < 0 ? 'Cover overspending' : 'Move money', key: 'M', off: holdsItems ? `${c.name} holds line items. Move money from one of its line items.` : '' },
    // Only where there is something to snooze, or a snooze to end (SPEC 4.47).
    ...(!holdsItems && maySnooze(data, c) ? [{ go: 'snooze' as const, label: isSnoozed(c) ? SNOOZE_TEXT.unsnooze : SNOOZE_TEXT.menu(monthName(data.month)), key: 'S', off: '' }] : []),
    { go: 'rename', label: 'Rename', key: 'R', off: '' },
    { go: 'hide', label: 'Hide', key: 'H', off: '' },
    { go: 'cats', label: 'Edit categories', key: 'E', off: '', separatorBefore: true },
  ];
}

interface Open { id: string; x: number; y: number; back: HTMLElement }

/** What a List or Runway row, or a Board tile, needs from the row menu: its handlers and its name (or Rename's box). */
export interface RowMenuHooks {
  /** The row's or tile's right-click and keys (the Menu key, Shift+F10). */
  props: (c: BudgetCategory) => { 'data-cat': string; onContextMenu: (e: MouseEvent<HTMLElement>) => void; onKeyDown: (e: KeyboardEvent<HTMLElement>) => void };
  /**
   * The category's name, or the box Rename puts in its place. On the selected row of a table (`selected`; a List or Runway
   * row, never a Board tile, which is a button itself) the name is a button that opens the name panel.
   */
  name: (c: BudgetCategory, selected?: boolean) => ReactNode;
  /** Whether Rename's box is in this category's row (a Board tile is then not a button). */
  renaming: (c: BudgetCategory) => boolean;
}

/** The name button of a category's row, if it is drawn. */
const nameButtonOf = (id: string) => document.querySelector<HTMLElement>(`[data-cat="${id}"] button.nm`);

/**
 * The budget page's row menu (owner, 2 December 2026; mockups/budget.html) and the name panel (owner, 4 December 2026;
 * mockups/hidden.html). Right-click a category or line item (a List or Runway row, or a Board tile), or press the Menu key
 * or Shift+F10 on it: Set Needs opens the need window, Move money (Cover overspending when overspent) the move box, Rename
 * puts a box in place of the name, Hide hides it (asking first, `HideBox`, when it holds money, has anything allocated
 * later or is overspent), and Edit categories opens the Categories window at it. The selected row's name opens the name
 * panel: rename, Hide (the same question and write) or Edit categories…. Hiding is one write (`POST /budget/{month}/hide`)
 * that clears the category out from the month on screen; the row then leaves the page for the Hidden list.
 * `data` is the budget on screen (shown categories), whose budget every write goes to; `mayAllocate` judges from the
 * budget as sent whether a category holds line items. Someone who may not change the budget gets the names alone, and the browser's
 * own menu (SPEC 4.39).
 */
export function useBudgetRowMenu({ data, mayAllocate, mover, onSelect, onNeed, layout }: {
  data: BudgetMonth | undefined; mayAllocate: (c: BudgetCategory) => boolean; mover: Mover;
  onSelect: (id: string) => void; onNeed: (id: string) => void; layout: 'list' | 'runway' | 'board';
}): { hooks: RowMenuHooks; menu: ReactNode; asking: boolean } {
  const mayEdit = useMayEdit();
  const [open, setOpen] = useState<Open | null>(null);
  const [renaming, setRenaming] = useState<Renaming | null>(null);
  const renamingRef = useRef(renaming);
  renamingRef.current = renaming;
  const saving = useRef(false);
  const toast = useToast();
  const invalidate = useInvalidatePlan();
  const hide = useHide();
  const snooze = useSnooze(mover.target);
  const openWindow = useOpenWindow();
  // The newest budget on screen, read when an answer lands (a rename's refresh), never the one a handler was made with.
  const dataRef = useRef(data);
  dataRef.current = data;
  const category = (id: string) => (dataRef.current ? findCategory(dataRef.current.groups, id) : undefined);
  const rowOf = (id: string) => document.querySelector<HTMLElement>(`[data-cat="${id}"]`);
  // Where the focus goes back once a box has gone: a row (a Board tile is a button again only once Rename's box has gone),
  // a row's name button (the name panel closed), or the Hidden control (a hide took the row off the page; failing that, the
  // row's group's fold button, then the first row). Only when no Rename box is open and the focus is on nothing.
  const [refocus, setRefocus] = useState<{ id: string; name?: boolean; hidden?: boolean; group?: string } | null>(null);
  const renamingId = renaming?.id ?? null;
  useEffect(() => {
    if (!refocus) return;
    setRefocus(null);
    if (renamingId) return;
    const now = document.activeElement;
    if (now && now !== document.body) return;
    const target = (refocus.name ? nameButtonOf(refocus.id) : null) ?? rowOf(refocus.id);
    if (target) { target.focus(); return; }
    const control = refocus.hidden ? document.querySelector<HTMLElement>('.hidbar button') : null;
    if (control) { control.focus(); return; }
    if (!refocus.group) return;
    const heading = Array.from(document.querySelectorAll<HTMLElement>('button.twist[aria-label]'))
      .find((b) => b.getAttribute('aria-label') === `Hide categories in ${refocus.group}` || b.getAttribute('aria-label') === `Show categories in ${refocus.group}`);
    (heading ?? document.querySelector<HTMLElement>('[data-cat]'))?.focus();
  }, [refocus, renamingId]);

  function show(c: BudgetCategory, el: HTMLElement, x?: number, y?: number) {
    if (mover.open) mover.close(true);
    setHiding(null);
    setPanel(null);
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

  // ---------- Hide's question (owner, 3 and 4 December 2026) ----------
  /**
   * The open question: which category and its row, the write target it was asked on, whether it came from the name panel
   * (Cancel then goes back there), and a refusal of its hide in the server's words (`error`). The words live only in the
   * question, so whatever drops the question (Cancel, Escape, a click elsewhere, Cover overspending, opening the row menu or
   * the name panel) drops them with it, and they never show under another question. `n` tells this question from a later
   * one on the same row. What is asked is read from the data on screen each render, so the figures named are the server's.
   */
  const [hiding, setHiding] = useState<{ id: string; back: HTMLElement; key: string | null; error: string; n: number; fromPanel: boolean } | null>(null);
  const asked = useRef(0);
  /**
   * Rows whose hide is on its way, kept for the whole budget (`hideSending`, shared with the Categories window). Once sent a
   * hide completes: its button reads busy, a click elsewhere leaves its box open, and Hide on that row does nothing. Escape
   * and Cancel close the box, saying the hide is still on its way; its outcome is then a toast.
   */
  const sendingIds = useHidesSending(data?.budgetId);
  const targetKey = mover.target ? `${mover.target.budgetId}|${mover.target.month}|${mover.target.mode}` : null;
  const hidingCat = hiding ? category(hiding.id) : undefined;
  const hidingAsk = hidingCat && data ? hideAsk(hidingCat, data.buffer?.categoryId === hidingCat.id) : null;
  // Gone for good when the month, mode or budget on screen changes, the category leaves the page, or there is nothing
  // left to ask (it holds nothing now).
  const hidingLive = hiding && hidingAsk && hidingAsk.kind !== 'now' && hiding.key === targetKey ? { ...hiding, ask: hidingAsk } : null;
  /** A question that goes by itself hands its refusal to a toast, so a refusal is never lost; nothing is hidden. */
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
    const sending = !!(h && data && isHideSending(data.budgetId, h.id));
    if (sending && h) toast(HIDE_TEXT.stillOnWay(category(h.id)?.name ?? ''));
    setHiding(null);
    // From the name panel, Cancel (or Escape) goes back to it with Hide in focus, unless the hide is already on its way.
    if (h?.fromPanel && !sending && !keepFocus) {
      const c = category(h.id);
      if (c) { setPanel({ id: c.id, draft: c.name, err: '', focusHide: true }); return; }
    }
    if (h && !keepFocus && h.back.isConnected) h.back.focus();
  }

  /**
   * The hide (SPEC 4.6, "Hide"): one write that clears the category out from the month on screen (that month's Available
   * and every later month's allocation back to Unallocated, one undo step on the budget page's history) and hides it. Its
   * answer goes in through the money refresh, so a read begun before it never lands as current. A refusal goes into the
   * question that sent it while it is open (`n`), otherwise it is a toast; nothing is hidden then.
   */
  async function sendHide(c: BudgetCategory, n: number | null): Promise<string | null> {
    const t = mover.target;
    if (!t) return 'Wait for the month to load, then try again.';
    const budgetId = t.budgetId;
    if (!beginHide(budgetId, c.id)) return null;
    setHiding((cur) => (n !== null && cur?.n === n ? { ...cur, error: '' } : cur));
    const group = data?.groups.find((g) => g.categories.some((x) => x.id === c.id || x.items.some((i) => i.id === c.id)))?.name;
    let done;
    try {
      done = await hide(t, c);
    } catch (e) {
      endHide(budgetId, c.id);
      const text = errorText(e);
      // Something changed since the month was read: the question (refreshed by the hide) follows the newest read.
      if (n !== null && hidingNow.current?.n === n) setHiding((cur) => (cur?.n === n ? { ...cur, error: text } : cur));
      else toast(text);
      return text;
    }
    endHide(budgetId, c.id);
    // A hide that lands closes any question on its row, whichever press opened it.
    setHiding((cur) => (cur?.id === c.id ? null : cur));
    const { answer } = done;
    toast(hideReturnedWords(answer.returnedCents, answer.laterCents) + HIDE_TEXT.hidden(c.name, hiddenEntries(answer.month.groups).length));
    await done.refreshed;
    setRefocus({ id: c.id, hidden: true, group });
    return null;
  }

  /** Hide pressed (the row menu or the name panel): at once, or the question. Nothing while this row's hide is on its way. */
  function startHide(c: BudgetCategory, back: HTMLElement, fromPanel: boolean) {
    if (!data) return;
    if (isHideSending(data.budgetId, c.id)) { toast(HIDE_TEXT.stillOnWay(c.name)); return; }
    const ask = hideAsk(c, data.buffer?.categoryId === c.id);
    if (ask.kind === 'now') void sendHide(c, null);
    else setHiding({ id: c.id, back, key: targetKey, error: '', n: ++asked.current, fromPanel });
  }

  /** Where the move box opens for a row: the List's own figure, otherwise the explain panel's (the row is selected). */
  const moveAnchor = (back: HTMLElement) => (layout === 'list' ? back.querySelector<HTMLElement>('td:last-child button') : null)
    ?? document.querySelector<HTMLElement>('.detail button.move') ?? back;

  function act(go: Go) {
    const o = open;
    const c = o && category(o.id);
    if (!o || !c || !data) return close(false);
    const ask = go === 'hide' ? hideAsk(c, data.buffer?.categoryId === c.id) : null;
    close(go === 'needs' || go === 'snooze' || (ask?.kind === 'now'));
    if (go === 'needs') onNeed(c.id);
    else if (go === 'snooze') snooze(c);
    else if (go === 'move') mover.toggle(c, moveAnchor(o.back));
    else if (go === 'rename') setRenaming({ id: c.id, draft: c.name, err: '', select: true });
    else if (go === 'hide') startHide(c, o.back, false);
    else openWindow({ kind: 'categories', at: c.id, back: o.back });
  }

  // ---------- Rename (the row menu's box in place of the name) ----------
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

  // ---------- The name panel (owner, 4 December 2026) ----------
  const [panel, setPanelState] = useState<NamePanelState | null>(null);
  const panelRef = useRef<NamePanelState | null>(null);
  const setPanel = (p: NamePanelState | null) => { panelRef.current = p; setPanelState(p); };
  const panelCat = panel ? category(panel.id) : undefined;
  // A panel whose row left the page (another month, a hide) is gone.
  const panelGone = panel !== null && !panelCat;
  useEffect(() => { if (panelGone) setPanel(null); }, [panelGone]);
  const panelSaving = useRef(false);
  function closePanel(keepFocus?: boolean) {
    const p = panelRef.current;
    setPanel(null);
    if (p && !keepFocus) setRefocus({ id: p.id, name: true });
  }
  /** Saves a typed name; the name it now has when there was nothing to save or it saved, null on a refusal (which stays under the box). */
  async function savePanelName(): Promise<string | null> {
    const p = panelRef.current;
    const c = p && category(p.id);
    if (!p || !c || !data || panelSaving.current) return null;
    const name = p.draft.trim().split(/\s+/).filter(Boolean).join(' ');
    if (!name || name === c.name) return c.name;
    panelSaving.current = true;
    const budgetId = data.budgetId;
    try {
      await api.forBudget(budgetId).updateCategory(c.id, { name });
      toast(`Renamed to ${name}`);
      return name;
    } catch (e) {
      const err = errorText(e);
      if (panelRef.current?.id === p.id) setPanel({ ...panelRef.current, err });
      return null;
    } finally {
      panelSaving.current = false;
      await invalidate(budgetId);
    }
  }
  function togglePanel(c: BudgetCategory) {
    if (panelRef.current?.id === c.id) { closePanel(); return; }
    setOpen(null);
    setHiding(null);
    if (mover.open) mover.close(true);
    setPanel({ id: c.id, draft: c.name, err: '', focusHide: false });
  }
  const nameButton = useCallback(() => (panelRef.current ? nameButtonOf(panelRef.current.id) : null), []);

  const hooks: RowMenuHooks = !mayEdit ? VIEW_ONLY : {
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
    name: (c, selected) => (renaming?.id === c.id
      ? <RenameBox key={c.id} c={c} r={renaming} onDraft={(draft) => setRenaming((cur) => (cur ? { ...cur, draft, err: '' } : cur))} onSave={(byEnter) => void save(byEnter)} onCancel={cancel} />
      : selected
        ? <button type="button" className="nm" aria-haspopup="dialog" aria-expanded={panel?.id === c.id} title={HIDE_TEXT.nameButton}
            onClick={(e) => { e.stopPropagation(); togglePanel(c); }}>{c.name}</button>
        : c.name),
    renaming: (c) => renaming?.id === c.id,
  };

  const shown = open && category(open.id);
  const panelRow = panel ? rowOf(panel.id) : null;
  const menu = mayEdit && (
    <>
      {shown && open && data && (
        <ContextMenu items={menuItems(shown, !mayAllocate(shown), !!data.buffer?.inEffect && data.buffer.categoryId === shown.id, data)} label={`Actions for ${shown.name}`} x={open.x} y={open.y}
          onAction={act} onRefused={(why) => toast(why)} onClose={close} />
      )}
      {panel && panelCat && panelRow && (
        <NamePanel key={`${panel.id}|${panel.focusHide}`} name={panelCat.name} state={panel} anchor={panelRow} nameButton={nameButton}
          onDraft={(draft) => panelRef.current && setPanel({ ...panelRef.current, draft, err: '' })}
          onOk={() => void savePanelName().then((saved) => { if (saved !== null && panelRef.current?.id === panel.id) closePanel(); })}
          onCancel={closePanel}
          onHide={() => void savePanelName().then((saved) => {
            const p = panelRef.current;
            if (saved === null || p?.id !== panel.id) return;
            // The newest figures, under the name just saved (the read on screen may not have caught up with the rename).
            const c = category(p.id);
            setPanel(null);
            if (c) startHide({ ...c, name: saved }, rowOf(c.id) ?? panelRow, true);
          })}
          onEditCategories={() => {
            const back = nameButtonOf(panel.id) ?? panelRow;
            setPanel(null);
            openWindow({ kind: 'categories', at: panel.id, back });
          }} />
      )}
      {hidingLive && hidingCat && (
        <HideBox key={hidingLive.n} name={hidingCat.name} ask={hidingLive.ask} error={hidingLive.error} sending={sendingIds.has(hidingLive.id)} anchor={hidingLive.back} onClose={closeHiding}
          onReturn={() => (hidingLive.ask.kind === 'return' ? sendHide(hidingCat, hidingLive.n) : Promise.resolve(null))}
          onCover={() => { setHiding(null); mover.toggle(hidingCat, moveAnchor(hidingLive.back)); }} />
      )}
    </>
  );
  // While Hide's question is open, Undo and Redo wait, as they do for the move box.
  return { hooks, menu, asking: hidingLive !== null };
}
