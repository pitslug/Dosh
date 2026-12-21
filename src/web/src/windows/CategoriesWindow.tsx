import { useEffect, useLayoutEffect, useRef, useState, type FormEvent, type KeyboardEvent, type MouseEvent as ReactMouseEvent, type PointerEvent as ReactPointerEvent } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, ApiError, errorText } from '../api';
import type { BudgetMonth, Category, CategoryGroup, CategoryItem, MergeView } from '../api/types';
import { beginHide, endHide, isHideSending, useHidesSending } from '../budget/hideSending';
import { findCategory, hideAsk, hideReturnedWords, hideWords, type HideAsk } from '../budget/logic';
import { droppedOrder, movedOrder } from '../budget/reorder';
import { today } from '../clock';
import { toIsoMonth } from '../dates';
import { GROUP_TEXT, HIDE_TEXT, L, MERGE_TEXT } from '../labels';
import { keys, useBudget, useCategories, useInvalidateMerge, useInvalidatePlan } from '../queries';
import { useHide } from '../pages/budget/useHide';
import { ContextMenu, type MenuEntry } from '../ui/ContextMenu';
import { InfoTip } from '../ui/InfoTip';
import { useToast } from '../ui/Toast';
import { useSaveOnBlur, WAITING_TEXT } from './useSaveOnBlur';
import { MoveToBox } from './MoveToBox';
import { MergeToBox } from './MergeToBox';
import type { MergeTarget } from './mergeInto';
import { mayEnter, moveRequest, type Destination } from './moveTo';

/** A refusal shown under the row or box it is about: a group or category id, or an add box's key. */
interface Refusal { at: string; text: string }
/**
 * An open rename: what is typed, and `name`, what the server has (the name last saved from this box). `edited`: typed in since
 * the box opened or since its last save was sent, so a save's yes keeps it open only for a name typed after that save.
 */
interface Rename { id: string; draft: string; group: boolean; name: string; edited: boolean }
/**
 * Name what is there (SPEC 4.9): asked in place of a refusal with the code `category_has_history`. `at` is where it shows
 * (the add box's key, or the moved row's id), `parentId` the category with the history (its name is read from the data on
 * screen), `send` the same request again with the name, `back` where Escape or Cancel puts the focus.
 */
interface Ask {
  at: string; parentId: string; draft: string; back: string; done: string;
  /** The request again with the name; with none (the history went meanwhile), the request as first sent. */
  send: (hold: string | undefined) => Promise<{ parentId: string | null }>;
  /** Runs as soon as the server says yes; returns where the focus goes once the categories have been read again. */
  saved: (answer: { parentId: string | null }) => string;
}
const HAS_HISTORY = 'category_has_history';
const NO_HISTORY = 'category_has_no_history';
const withHold = (hold: string | undefined) => (hold === undefined ? {} : { holdExistingAs: hold });
const ASK_ERR = 'cw-ask';
/**
 * Hide's question in a row: only which category, a refusal of its hide in the server's words (`error`), and
 * `n`, which names the press that opened it. What it asks is never held: it is judged on every render from the newest read
 * of this month (`hideAsk`), as the budget page judges its box, so no copy of a read can disagree with the server's figures.
 */
interface Hiding { id: string; error: string; n: number }
/**
 * Merge into…'s question in a row (owner, 4 December 2026): which category, the one chosen, the server's preview it asks about
 * (its counts only), and a refusal of the merge in the server's words (`error`), which lives only in the question.
 */
interface Merging { id: string; into: MergeTarget; view: MergeView; error: string }
const MERGE_CHANGED = 'merge_changed';

/**
 * The row menu (owner, 21 December 2026; mockups/assets/windows.js): which row, a group's or a category's, at the pointer for a
 * right-click (`x`, `y`) or under its ⋯ (`under`, from the Menu key, Shift+F10 or ⋯ itself).
 */
interface RowMenu { id: string; group: boolean; x: number; y: number; under?: DOMRect }
type Go = 'rename' | 'additem' | 'hide' | 'moveto' | 'mergeinto' | 'delete';

/**
 * Drag to reorder (owner, 21 December 2026), by the mouse or a finger only: a row keeps its level, a group among the groups
 * (`grp`), a category among any group's categories (`cat`), a line item among the line items of any category that has some
 * (`item`). A place it can land: `k` in the list `key` (0 to its length), `mine` in its own list (an order write), otherwise the
 * end of another list (the move, which puts it last there); `here` where it already is. `y`, `x1` and `x2` place the line.
 */
type Level = 'grp' | 'cat' | 'item';
interface Spot {
  key: string; k: number; mine: boolean; here: boolean;
  ownerId: string; ownerName: string; groupId: string; box: Element | null;
  y: number; x1: number; x2: number; label: string;
}
interface Drag {
  id: string; level: Level; name: string; sx: number; sy: number; px: number; py: number;
  started: boolean; spot: Spot | null; scroller: number | null; stop: () => void;
  /** The pointer that pressed the grip: every other pointer is ignored. */
  pointerId: number | undefined;
}
/** What a drag draws: the row dimmed where it is, the name beside the pointer, and a line where it will land (none: here). */
interface DragShown { id: string; name: string; px: number; py: number; line: { left: number; top: number; width: number; words: string } | null }
/** How far the pointer moves before a press on a grip becomes a drag. */
const DRAG_START = 4;
const GRIP = (
  <svg viewBox="0 0 10 16" width="10" height="16" aria-hidden="true"><g fill="currentColor">
    <circle cx="3" cy="3" r="1.3" /><circle cx="7" cy="3" r="1.3" /><circle cx="3" cy="8" r="1.3" />
    <circle cx="7" cy="8" r="1.3" /><circle cx="3" cy="13" r="1.3" /><circle cx="7" cy="13" r="1.3" />
  </g></svg>
);

const addKey = { group: 'grp-add', category: (groupId: string) => `add:${groupId}`, item: (categoryId: string) => `additem:${categoryId}` };
const sel = (w: string, id: string) => `[data-w="${w}"][data-id="${id}"]`;
/** Where the focus goes after a row's choice: its Show on a hidden row, otherwise its ⋯ (whichever comes first). */
const rowFocus = (id: string) => `${sel('cat-hide', id)}, ${sel('menu', id)}`;
const tidy = (s: string) => s.trim().split(/\s+/).filter(Boolean).join(' ');
/** Whether the focus is in the window's row `id` (or on nothing), so closing its question may move it to the row's Hide. */
function focusInRow(id: string) {
  const now = document.activeElement;
  return !now || now === document.body || !!document.getElementById(`cw-row-${id}`)?.contains(now);
}

/**
 * The Categories window (mockups/assets/windows.js): add, rename, reorder, hide, delete and move groups, categories and
 * line items. Every change is saved as it is made: a rename on Enter or on leaving its box (Escape puts the old name back),
 * Hide at once; Delete asks first. A refusal shows the server's words under its row or box, which keeps what was typed;
 * the client judges nothing first. `budgetId` is the budget on screen (from the server's list), which every change goes
 * to; each change refreshes everything of that budget that shows categories. `at` is a category to scroll to and mark,
 * from the budget page's Edit categories.
 */
export function CategoriesWindow({ budgetId, at }: { budgetId: string; at: string | null }) {
  const { data: groups, error: loadError } = useCategories(budgetId);
  const b = api.forBudget(budgetId);
  const invalidate = useInvalidatePlan();
  const hide = useHide();
  const qc = useQueryClient();
  const toast = useToast();
  // The window this is drawn in: its controls are found there by their data attributes.
  const root = { get current() { return document.querySelector<HTMLElement>('.win'); } };
  const [err, setErr] = useState<Refusal | null>(null);
  const [renaming, setRenaming] = useState<Rename | null>(null);
  const renamingRef = useRef<Rename | null>(null);
  renamingRef.current = renaming;
  // A box moved off (another row's Rename) while its save was on its way: a leave queued behind that save sends what it held.
  const parked = useRef(new Map<string, Rename>());
  const [confirm, setConfirm] = useState<string | null>(null);
  const [addingTo, setAddingTo] = useState<string | null>(null);
  const [adds, setAdds] = useState<Record<string, string>>({});
  const [found, setFound] = useState<string | null>(at);
  const [moving, setMoving] = useState<string | null>(null);
  // Merge into…: the row whose picker is open, the question asked in a row, and the empty group whose Delete is asking.
  const [mergePick, setMergePick] = useState<string | null>(null);
  const [merging, setMergingState] = useState<Merging | null>(null);
  const mergingRef = useRef<Merging | null>(null);
  const setMerging = (m: Merging | null) => { mergingRef.current = m; setMergingState(m); };
  const mergeSending = useRef(false);
  const invalidateMerge = useInvalidateMerge();
  const [groupConfirm, setGroupConfirm] = useState<string | null>(null);
  const [ask, setAsk] = useState<Ask | null>(null);
  const askRef = useRef<Ask | null>(null);
  askRef.current = ask;
  const askSending = useRef(false);
  // Hide's question in a row (`Hiding`). Its refusal's words live only in it: Cancel, Escape, another Hide or anything
  // else that drops the question drops them with it.
  const [hiding, setHidingState] = useState<Hiding | null>(null);
  const hidingRef = useRef<Hiding | null>(null);
  const setHiding = (h: Hiding | null) => { hidingRef.current = h; setHidingState(h); };
  // The newest press of Hide: a read for an earlier press that lands later opens nothing.
  const asked = useRef(0);
  // Rows whose hide is on its way, kept for the whole budget (`hideSending`, shared with the budget page and with this
  // window opened again): the question's button reads busy and Hide does nothing. Escape and Cancel close the question,
  // saying the hide is still on its way.
  const sendingIds = useHidesSending(budgetId);
  const sending = (id: string) => isHideSending(budgetId, id);
  // Whether the window is still open: an answer that lands after it closed only ever toasts.
  const mounted = useRef(true);
  // The row menu open, and a drag under way (`Drag`, in a ref: the pointer's moves are read outside React).
  const [menu, setMenuState] = useState<RowMenu | null>(null);
  const menuRef = useRef<RowMenu | null>(null);
  const setMenu = (m: RowMenu | null) => { menuRef.current = m; setMenuState(m); };
  // ⋯ pressed while its own menu was open: the press closes the menu, and its click opens nothing.
  const pressedOpen = useRef<string | null>(null);
  const groupsRef = useRef(groups);
  groupsRef.current = groups;
  const dragRef = useRef<Drag | null>(null);
  const [dragShown, setDragShown] = useState<DragShown | null>(null);
  // A row moved by a drop into another list, scrolled into view once it is drawn there.
  const scrollTo = useRef<string | null>(null);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
      hidingRef.current = null;
      // A window closed mid-drag leaves nothing behind.
      dragRef.current?.stop();
      dragRef.current = null;
      document.body.classList.remove('cw-dragging');
    };
  }, []);
  // Draws again after a refresh, so a focus asked for then is placed on what the refresh drew.
  const [, redraw] = useState(0);

  // Where the focus goes once the next render has drawn it: set by the person's own actions only.
  const focusNext = useRef<{ q: string; select?: boolean } | null>(null);
  useLayoutEffect(() => {
    const moved = scrollTo.current && document.getElementById(`cw-row-${scrollTo.current}`);
    if (moved) { scrollTo.current = null; moved.scrollIntoView?.({ block: 'nearest' }); }
    const want = focusNext.current;
    if (!want) return;
    const el = root.current?.querySelector<HTMLElement>(want.q);
    if (!el) return;
    focusNext.current = null;
    el.focus();
    if (want.select && el instanceof HTMLInputElement) el.select();
  });
  const focusLater = (q: string, select = false) => { focusNext.current = { q, select }; };

  // A refusal in view under its row or box, which may sit below the window's fold.
  const errAt = err?.at ?? null, errText = err?.text ?? null;
  useEffect(() => {
    if (errAt) document.getElementById('cw-err')?.scrollIntoView?.({ block: 'nearest' });
  }, [errAt, errText]);

  // Reached from a row's Edit categories: that row in view, marked and focused, once the categories have arrived.
  const loaded = groups !== undefined;
  useEffect(() => {
    if (!loaded || !at) return;
    const row = document.getElementById(`cw-row-${at}`);
    row?.scrollIntoView?.({ block: 'center' });
    row?.focus();
  }, [loaded, at]);

  // An order on its way (SPEC 4.32), or a drop's move: every up, down and grip does nothing until the categories are read
  // again, because the next order is worked out from the list on screen and would otherwise undo this one.
  const [ordering, setOrdering] = useState(false);
  const orderingNow = useRef(false);
  /** Runs `work` once no other order or drop is on its way, holding every up, down and grip until it has finished. */
  async function holding(work: () => Promise<unknown>) {
    if (orderingNow.current) return;
    orderingNow.current = true;
    setOrdering(true);
    try {
      await work();
    } finally {
      orderingNow.current = false;
      if (mounted.current) setOrdering(false);
    }
  }
  /**
   * Saves a list's new order (`ids`, null when it cannot move), with `from`, the list as shown before the move, so the server
   * refuses an order worked out from a stale list; once no other order is on its way.
   */
  async function sendOrder(list: readonly { id: string }[], ids: string[] | null, write: (ids: string[], from: string[]) => Promise<unknown>, done: string, where: string) {
    if (!ids) return;
    const from = list.map((x) => x.id);
    await holding(() => run(() => write(ids, from), done, where));
  }

  // ---------- drag to reorder (owner, 21 December 2026) ----------
  /**
   * A press on a grip, by the mouse or a finger (the grip takes no key: the keyboard keeps ↑, ↓ and Move to…). Moving
   * `DRAG_START` px starts the drag; from then until it ends, every key is the drag's and only Escape acts (it puts the row
   * back). A press while an order is on its way does nothing; one while a menu or list is open closes it and starts nothing.
   */
  function gripDown(e: ReactPointerEvent<HTMLElement>, id: string, level: Level, name: string) {
    if (e.button > 0 || dragRef.current) return;
    e.preventDefault();
    if (orderingNow.current) return;
    if (menuRef.current || moving || mergePick) { setMenu(null); setMoving(null); setMergePick(null); return; }
    const grip = e.currentTarget, pointerId = e.pointerId as number | undefined;
    try { grip.setPointerCapture?.(e.pointerId); } catch { /* a pointer the browser no longer tracks */ }
    // A drag ends on its own pointer's release or cancel, a lost capture, the window losing the focus, a move with no button
    // held (a release the window never saw), Escape, or the window closing; it follows only the pointer that pressed it.
    const mine = (ev: Event) => (ev as PointerEvent).pointerId === pointerId;
    const move = (ev: MouseEvent) => {
      if (!mine(ev)) return;
      if (ev.buttons === 0) { endDrag(); return; }
      dragMove(ev.clientX, ev.clientY);
    };
    const up = (ev: Event) => { if (!mine(ev)) return; if (dragRef.current?.started) dropDrag(); else endDrag(); };
    const cancel = (ev: Event) => { if (mine(ev)) endDrag(); };
    const lost = () => endDrag();
    const key = (ev: globalThis.KeyboardEvent) => {
      if (!dragRef.current?.started) return;
      ev.preventDefault();
      ev.stopImmediatePropagation();
      if (ev.key === 'Escape') endDrag();
    };
    const d: Drag = {
      id, level, name, sx: e.clientX, sy: e.clientY, px: e.clientX, py: e.clientY, started: false, spot: null, scroller: null, pointerId,
      stop: () => {
        window.removeEventListener('pointermove', move);
        window.removeEventListener('pointerup', up);
        window.removeEventListener('pointercancel', cancel);
        window.removeEventListener('keydown', key, true);
        window.removeEventListener('blur', lost);
        grip.removeEventListener('lostpointercapture', lost);
        if (d.scroller !== null) window.clearInterval(d.scroller);
      },
    };
    window.addEventListener('pointermove', move);
    window.addEventListener('pointerup', up);
    window.addEventListener('pointercancel', cancel);
    window.addEventListener('keydown', key, true);
    window.addEventListener('blur', lost);
    grip.addEventListener('lostpointercapture', lost);
    dragRef.current = d;
  }
  function dragMove(x: number, y: number) {
    const d = dragRef.current;
    if (!d) return;
    d.px = x;
    d.py = y;
    if (!d.started) {
      if (Math.hypot(x - d.sx, y - d.sy) < DRAG_START) return;
      d.started = true;
      document.body.classList.add('cw-dragging');
      // The list scrolls while the pointer is near the window's top or bottom edge.
      d.scroller = window.setInterval(() => {
        const body = root.current?.querySelector('.winbody'), now = dragRef.current;
        if (!body || now !== d) return;
        const r = body.getBoundingClientRect();
        const v = d.py < r.top + 40 ? -12 : d.py > r.bottom - 40 ? 12 : 0;
        if (v) { body.scrollTop += v; dragMove(d.px, d.py); }
      }, 30);
    }
    d.spot = spotAt(dragSpots(root.current, groupsRef.current ?? [], d), y);
    const s = d.spot;
    setDragShown({
      id: d.id, name: d.name, px: x, py: y,
      line: !s || s.here ? null : { left: s.x1, top: s.y - 1, width: Math.max(40, s.x2 - s.x1), words: s.mine ? '' : s.label },
    });
  }
  /** Ends a drag, sending nothing; the drag it ended, if any. */
  function endDrag(): Drag | null {
    const d = dragRef.current;
    if (!d) return null;
    dragRef.current = null;
    d.stop();
    document.body.classList.remove('cw-dragging');
    setDragShown(null);
    return d;
  }
  /**
   * The drop: within its own list, ONE order write with `from` (SPEC 4.32); into another list, the move (`PATCH
   * /categories/{id}` with its new group, and its new parent for a line item), which puts it last there (SPEC 4.9). Either
   * holds every up, down and grip until the categories are read again; a refusal shows under the row in the server's words.
   */
  function dropDrag() {
    const d = endDrag(), s = d?.spot, gs = groupsRef.current;
    if (!d || !s || s.here || !gs) return;
    if (d.level === 'grp') {
      const i = gs.findIndex((g) => g.id === d.id);
      void sendOrder(gs, droppedOrder(gs, i, s.k), (ids, from) => b.orderCategoryGroups(ids, from), `${gs[i]?.name ?? d.name} moved`, d.id);
      return;
    }
    const parentId = d.level === 'cat' ? null : s.ownerId;
    if (!s.mine) {
      // The row is drawn again in its new list: a focus that was in it goes to its ⋯ there, as after Move to.
      const hadFocus = focusInRow(d.id);
      void holding(async () => {
        if (await run(() => b.updateCategory(d.id, { groupId: s.groupId, parentId }), `${d.name} moved to ${s.ownerName}`, d.id)) {
          setFound(d.id);
          scrollTo.current = d.id;
          if (hadFocus || focusInRow(d.id)) { focusLater(sel('menu', d.id)); redraw((n) => n + 1); }
        }
      });
      return;
    }
    const list = d.level === 'cat' ? gs.find((g) => g.id === s.groupId)?.categories : gs.flatMap((g) => g.categories).find((c) => c.id === s.ownerId)?.items;
    if (!list) return;
    void sendOrder(list, droppedOrder(list, list.findIndex((x) => x.id === d.id), s.k),
      (ids, from) => b.orderCategories({ groupId: s.groupId, parentId, ids, from }), `${d.name} moved`, d.id);
  }
  /** A row's grip: for the mouse and touch only, so no control at all: it never takes the focus and screen readers skip it. */
  function grip(id: string, level: Level, name: string) {
    return (
      <span className={'grip' + (dragShown?.id === id ? ' held' : '')} role="presentation" aria-hidden="true" data-drag={level} data-id={id}
        aria-disabled={ordering || undefined} onPointerDown={(e) => gripDown(e, id, level, name)}>{GRIP}</span>
    );
  }

  // ---------- the row menu (owner, 21 December 2026) ----------
  /** Opens row `id`'s menu at the pointer (`at`), or under its ⋯; any Move to or Merge into list closes. */
  function openMenu(id: string, group: boolean, at?: { x: number; y: number }) {
    const button = root.current?.querySelector<HTMLElement>(sel('menu', id));
    if (!at && !button) return;
    setMoving(null);
    setMergePick(null);
    setMenu({ id, group, x: at?.x ?? 0, y: at?.y ?? 0, under: at ? undefined : button?.getBoundingClientRect() });
  }
  /** A right-click on a row opens its menu at the pointer (in a box being typed in, the browser's own); the Menu key or Shift+F10 on any of its controls, under its ⋯. */
  const menuKeys = (id: string, group: boolean) => ({
    onContextMenu: (e: ReactMouseEvent<HTMLElement>) => {
      // Already handled: the contextmenu the Menu key sends after its menu opened.
      if (e.defaultPrevented || e.target instanceof HTMLInputElement || dragRef.current) return;
      e.preventDefault();
      openMenu(id, group, { x: e.clientX, y: e.clientY });
    },
    onKeyDown: (e: KeyboardEvent<HTMLElement>) => {
      if (e.target instanceof HTMLInputElement) return;
      if (e.key !== 'ContextMenu' && !(e.key === 'F10' && e.shiftKey && !e.ctrlKey && !e.metaKey && !e.altKey)) return;
      e.preventDefault();
      if (!e.repeat) openMenu(id, group);
    },
  });
  function moreButton(id: string, group: boolean, label: string) {
    return (
      <button type="button" className="btn ghost sm more" aria-label={`More for ${label}`} title="More" aria-haspopup="menu" aria-expanded={menu?.id === id}
        data-w="menu" data-id={id}
        onPointerDown={() => {
          pressedOpen.current = menuRef.current?.id === id ? id : null;
          // Kept only for the click this press makes: once the release's click has run (or none came), it is forgotten.
          const forget = () => {
            window.removeEventListener('pointerup', forget, true);
            window.removeEventListener('pointercancel', forget, true);
            window.setTimeout(() => { pressedOpen.current = null; }, 0);
          };
          window.addEventListener('pointerup', forget, true);
          window.addEventListener('pointercancel', forget, true);
        }}
        onClick={(e) => {
          // A click from the keyboard (no press) always opens.
          const again = e.detail > 0 && pressedOpen.current === id;
          pressedOpen.current = null;
          if (!again) openMenu(id, group);
        }}>⋯</button>
    );
  }
  /** The menu's choices: what each row could do before (owner, 21 December 2026), by the mock-up's letters. */
  function menuOf(m: RowMenu): { label: string; items: MenuEntry<Go>[] } | null {
    if (!groups) return null;
    const del: MenuEntry<Go> = { go: 'delete', label: 'Delete…', key: 'D', off: '', separatorBefore: true };
    const rename: MenuEntry<Go> = { go: 'rename', label: 'Rename', key: 'R', off: '' };
    if (m.group) {
      const g = groups.find((x) => x.id === m.id);
      // Delete only while the group holds no category at all, and never on the card and loan payment group (owner, 4 December 2026).
      return g ? { label: `Actions for group ${g.name}`, items: [rename, ...(g.categories.length === 0 && g.systemKind === null ? [del] : [])] } : null;
    }
    const item = findItem(groups, m.id);
    if (!item) return null;
    const payment = item.kind !== 'normal', child = isLineItem(groups, item.id);
    // An ordinary category stored in a payment group from before takes no line item there (payment_group_payments_only).
    const inPaymentGroup = groups.some((g) => g.systemKind !== null && g.categories.some((c) => c.id === item.id));
    const holdsItems = groups.some((g) => g.categories.some((c) => c.id === item.id && c.items.length > 0));
    return {
      label: `Actions for ${item.name}`,
      items: [
        rename,
        ...(!child && !payment && !inPaymentGroup ? [{ go: 'additem' as const, label: 'Add a line item', key: 'L', off: '' }] : []),
        { go: 'hide', label: item.isHidden ? 'Show' : 'Hide', key: item.isHidden ? 'S' : 'H', off: '' },
        { go: 'moveto', label: 'Move to…', key: 'M', off: '' },
        ...(!payment && !holdsItems ? [{ go: 'mergeinto' as const, label: MERGE_TEXT.button, key: 'I', off: '' }] : []),
        del,
      ],
    };
  }
  /** A choice: what its button did; the focus then goes to the row's ⋯ (or Show) unless the choice puts it somewhere itself. */
  function menuAct(m: RowMenu, go: Go) {
    setMenu(null);
    if (!groups) return;
    focusLater(rowFocus(m.id));
    if (m.group) {
      const g = groups.find((x) => x.id === m.id);
      if (!g) return;
      if (go === 'rename') startRename(g.id, g.name, true);
      else if (go === 'delete') { setGroupConfirm(g.id); setErr(null); focusLater(sel('grp-keep', g.id)); }
      return;
    }
    const item = findItem(groups, m.id);
    if (!item) return;
    switch (go) {
      case 'rename': startRename(item.id, item.name, false); break;
      case 'additem': setAddingTo(item.id); setAsk(null); setErr(null); focusLater(`[data-cw-add="${addKey.item(item.id)}"]`); break;
      case 'hide':
        // Show goes once the row is shown: the focus goes to the row's ⋯, which stays.
        if (item.isHidden) { focusLater(sel('menu', item.id)); void run(() => b.updateCategory(item.id, { isHidden: false }), `${item.name} shown`, item.id); }
        else void startHide(item);
        break;
      case 'moveto': setErr(null); setAsk(null); setMergePick(null); setMoving(item.id); break;
      case 'mergeinto': setErr(null); setAsk(null); setMoving(null); setMerging(null); setMergePick(item.id); break;
      case 'delete': setConfirm(item.id); setErr(null); focusLater(sel('cat-keep', item.id)); break;
    }
  }

  /**
   * Sends one change; true when it was saved. `saved` runs as soon as the server answers yes (a box closes or empties
   * then, so nothing typed while the views refresh is lost). A refusal shows under `where`, and `failed` runs as soon as
   * it is known, before the refresh. Either way the budget's views refresh.
   */
  async function run(work: () => Promise<unknown>, done: string, where: string, saved?: () => void, history?: () => void, failed?: () => void): Promise<boolean> {
    setErr(null);
    setFound(null);
    try {
      await work();
      saved?.();
      toast(done);
      return true;
    } catch (e) {
      // A line item under a category with history: ask for a name for what is there instead of showing the refusal.
      if (history && e instanceof ApiError && e.code === HAS_HISTORY) history();
      else setErr({ at: where, text: errorText(e) });
      failed?.();
      return false;
    } finally {
      await invalidate(budgetId);
    }
  }

  // ---------- rename ----------
  /** The box for row `id`: the one open, or one moved off while its save was on its way. */
  const boxFor = (id: string): Rename | null => (renamingRef.current?.id === id ? renamingRef.current : parked.current.get(id) ?? null);
  /**
   * Closes row `id`'s box (open or moved off). The focus goes to its Rename button with `focus` (Enter), or whenever the box
   * being closed has it, so it is never left on nothing.
   */
  const closeBox = (id: string, focus: boolean) => {
    parked.current.delete(id);
    if (renamingRef.current?.id !== id) return;
    const hadFocus = document.activeElement?.id === 'cw-rename';
    renamingRef.current = null;
    setRenaming(null);
    if (focus || hadFocus) focusLater(sel('rename', id));
  };
  /** Changes row `id`'s box, open or moved off, in the ref at once and on screen. */
  const changeBox = (id: string, change: (r: Rename) => Rename) => {
    const moved = parked.current.get(id);
    if (moved) parked.current.set(id, change(moved));
    if (renamingRef.current?.id === id) {
      renamingRef.current = change(renamingRef.current);
      setRenaming((cur) => (cur?.id === id ? change(cur) : cur));
    }
  };
  /**
   * Renames save on Enter or on leaving the box (`useSaveOnBlur`): nothing is sent when the name is unchanged (the box closes),
   * nor when the box is left still holding the name the server last refused (Enter sends it again). A leave while the rename is
   * on its way is sent once it is answered, with what the box then holds. The box closes as soon as the server says yes, before
   * the categories are read again, unless a newer name was typed in it after the save was sent: then it stays, holding that
   * name. A box opened again before the answer (from data that still shows the old name) and not typed in takes the saved
   * name, so leaving it never sends the old name back. A refusal shows under the row as soon as it is known; a box moved off
   * keeps a newer name typed in it, which its queued leave then sends. Either way the budget's views refresh.
   */
  const renames = useSaveOnBlur<string>({
    pending: (id) => {
      const r = boxFor(id);
      const name = r ? tidy(r.draft) : '';
      return r && name && name !== r.name ? name : null;
    },
    write: (id, name) => {
      const r = boxFor(id) as Rename;
      // Typing from here on is a newer name than the one sent.
      changeBox(id, (x) => ({ ...x, edited: false }));
      setErr(null);
      setFound(null);
      return r.group ? b.updateCategoryGroup(id, { name }) : b.updateCategory(id, { name });
    },
    saved: (id, name, _answer, left) => {
      const r = boxFor(id);
      if (!r || tidy(r.draft) === name) closeBox(id, !left);
      else if (r.edited) changeBox(id, (x) => ({ ...x, name }));
      else if (parked.current.get(id) === r) parked.current.delete(id);
      // Opened again before this answer, from data that still showed the old name: it now shows the saved one.
      else changeBox(id, (x) => ({ ...x, name, draft: name }));
      toast(`Renamed to ${name}`);
      void invalidate(budgetId);
    },
    refused: (id, name, e) => {
      // A box moved off still holding the refused name has nothing more to send; one holding a newer name keeps it for its
      // queued leave. Either way the refusal shows under its row.
      const moved = parked.current.get(id);
      if (moved && tidy(moved.draft) === name) parked.current.delete(id);
      setErr({ at: id, text: errorText(e) });
      void invalidate(budgetId);
    },
    nothing: (id, left) => {
      if (boxFor(id)) setErr(null);
      closeBox(id, !left);
    },
  });
  function startRename(id: string, name: string, group: boolean) {
    const was = renamingRef.current;
    if (was && was.id !== id) {
      // Its save is on its way: the box is kept aside, so a leave queued behind it still sends what it holds.
      if (renames.sending(was.id)) parked.current.set(was.id, was);
      void renames.leave(was.id);
    }
    renames.forget(id);
    // The same row's box moved off while its save is on its way opens again as it was, its queued leave still its own;
    // otherwise the box opens afresh and takes no press queued by a box that has gone (closed by Escape).
    const moved = parked.current.get(id);
    if (moved) parked.current.delete(id); else renames.dropQueued(id);
    const next = moved ?? { id, draft: name, group, name, edited: false };
    renamingRef.current = next;
    setRenaming(next);
    setErr(null);
    setConfirm(null);
    focusLater('#cw-rename', true);
  }
  function renameKeys(e: KeyboardEvent<HTMLInputElement>) {
    const r = renamingRef.current;
    if (!r) return;
    if (e.key === 'Enter') {
      e.preventDefault();
      if (e.repeat) return;
      void renames.enter(r.id);
    } else if (e.key === 'Escape') {
      e.preventDefault();
      setRenaming(null);
      setErr(null);
      focusLater(sel('rename', r.id));
    }
  }
  function nameBox(label: string) {
    const r = renaming as Rename;
    const bad = err?.at === r.id;
    return (
      <span className="mname">
        <input id="cw-rename" aria-label={label} value={r.draft} autoComplete="off" aria-invalid={bad || undefined} aria-describedby={bad ? 'cw-err' : undefined}
          onChange={(e) => { const draft = e.target.value; setRenaming((cur) => (cur ? { ...cur, draft, edited: true } : cur)); if (bad) setErr(null); }}
          onKeyDown={renameKeys}
          // Leaving the box saves it, as Enter does; a box already saved or put back has gone.
          // A window closing by Escape saves nothing (`useSaveOnBlur` asks `useWindowClosing`).
          onBlur={() => { if (renamingRef.current?.id === r.id) void renames.leave(r.id); }} />
        {renames.waiting(r.id) && <small role="status">{WAITING_TEXT}</small>}
      </span>
    );
  }
  const errLine = (where: string) => (err?.at === where ? <p className="err" role="alert" id="cw-err">{err.text}</p> : null);

  // ---------- add ----------
  async function submitAdd(e: FormEvent, key: string, create: (name: string) => Promise<unknown>, done: (name: string) => string, after?: () => void, history?: (name: string) => void) {
    e.preventDefault();
    const name = tidy(adds[key] ?? '');
    if (!name) return;
    // The focus stays in the box, saved or refused, as the mock-up has it.
    focusLater(`[data-cw-add="${key}"]`);
    // The box empties as soon as the server says yes, before the categories are read again.
    await run(() => create(name), done(name), key, () => { setAdds((a) => ({ ...a, [key]: '' })); after?.(); }, history && (() => history(name)));
  }
  function addLine(key: string, label: string, create: (name: string) => Promise<unknown>, done: (name: string) => string,
    opts: { cancel?: () => void; autoFocus?: boolean; after?: () => void; history?: (name: string) => void } = {}) {
    const bad = err?.at === key;
    return (
      <form className="addline" onSubmit={(e) => void submitAdd(e, key, create, done, opts.after, opts.history)}>
        <input aria-label={label} placeholder={label} data-cw-add={key} value={adds[key] ?? ''} autoComplete="off" autoFocus={opts.autoFocus}
          aria-invalid={bad || undefined} aria-describedby={bad ? 'cw-err' : undefined}
          onChange={(e) => { const v = e.target.value; setAdds((a) => ({ ...a, [key]: v })); if (bad) setErr(null); }}
          onKeyDown={(e) => {
            // Escape empties the box, or closes a line item's box; with nothing to undo it closes the window.
            if (e.key !== 'Escape' || !(adds[key] || opts.cancel)) return;
            e.preventDefault();
            setAdds((a) => ({ ...a, [key]: '' }));
            if (bad) setErr(null);
            opts.cancel?.();
          }} />
        <button type="submit" className="btn ghost">Add</button>
        {opts.cancel && <button type="button" className="btn ghost" onClick={opts.cancel}>Cancel</button>}
        {errLine(key)}
      </form>
    );
  }

  // ---------- name what is there ----------
  /** Opens the ask in place of the refusal, its box empty and focused. */
  function askFor(a: Omit<Ask, 'draft'>) {
    setErr(null);
    setAsk({ ...a, draft: '' });
    focusLater('#cw-hold');
  }
  function closeAsk() {
    const a = askRef.current;
    if (!a) return;
    askRef.current = null;
    setAsk(null);
    setErr(null);
    focusLater(a.back);
  }
  /**
   * Sends the refused request again with the name, once: a second press while it is on its way sends nothing. A refusal
   * of the name shows in the same place and keeps the box. Saved, the ask closes as soon as the server says yes, and the
   * focus goes where `saved` says once the categories have been read again (the row it was on may have been redrawn).
   */
  async function submitAsk(e: FormEvent) {
    e.preventDefault();
    const a = askRef.current;
    if (!a || askSending.current) return;
    askSending.current = true;
    setErr(null);
    setFound(null);
    let answer: { parentId: string | null };
    try {
      try {
        answer = await a.send(tidy(a.draft));
      } catch (first) {
        // The history went between the ask and the send: there is nothing to name, so the request goes as first sent.
        if (!(first instanceof ApiError && first.code === NO_HISTORY)) throw first;
        answer = await a.send(undefined);
      }
    } catch (failure) {
      askSending.current = false;
      setErr({ at: ASK_ERR, text: errorText(failure) });
      focusLater('#cw-hold');
      await invalidate(budgetId);
      return;
    }
    askSending.current = false;
    if (askRef.current === a) { askRef.current = null; setAsk(null); }
    const target = a.saved(answer);
    toast(a.done);
    await invalidate(budgetId);
    focusLater(target);
    redraw((n) => n + 1);
  }
  function askLine(a: Ask) {
    const parent = groups ? findItem(groups, a.parentId) : undefined;
    if (!parent) return null;
    const bad = err?.at === ASK_ERR;
    return (
      <form className="addline" onSubmit={(e) => void submitAsk(e)}>
        <p className="ask" id="cw-ask-q">{parent.name} already has transactions, allocations or a need. Name a line item to hold them.</p>
        <input id="cw-hold" aria-label={`Name for what is in ${parent.name}`} aria-describedby={bad ? 'cw-ask-q cw-err' : 'cw-ask-q'} value={a.draft} autoComplete="off"
          aria-invalid={bad || undefined}
          onChange={(e) => { const draft = e.target.value; setAsk((cur) => (cur ? { ...cur, draft } : cur)); if (bad) setErr(null); }}
          onKeyDown={(e) => {
            // Escape puts back what was there (the add box with its text, or the focus on Move to); a held Enter sends nothing.
            if (e.key === 'Escape') { e.preventDefault(); closeAsk(); } else if (e.key === 'Enter' && e.repeat) e.preventDefault();
          }} />
        <button type="submit" className="btn ghost">Name it</button>
        <button type="button" className="btn ghost" onClick={closeAsk}>Cancel</button>
        {errLine(ASK_ERR)}
      </form>
    );
  }

  // ---------- hide (owner, 3 December 2026) ----------
  // This month's budget at the month scale, Now: what Hide judges by. It is the budget page's own key, so every write's
  // refresh (`refreshAfterWrite`) reads it again, and the open question follows the newest read.
  const hideMonth = toIsoMonth(today());
  const monthQuery = useBudget(budgetId, hideMonth, 'month', 'now');
  const monthRead = monthQuery.isPlaceholderData ? undefined : monthQuery.data;
  const askIn = (read: BudgetMonth, id: string): HideAsk => {
    const c = findCategory(read.groups, id);
    return c ? hideAsk(c, read.buffer?.categoryId === c.id) : { kind: 'now' };
  };
  const hidingAsk = hiding && monthRead ? askIn(monthRead, hiding.id) : null;
  const hidingLive = hiding && hidingAsk && hidingAsk.kind !== 'now' ? { ...hiding, ask: hidingAsk } : null;

  // A question with nothing left to ask (the newest read says Available is now zero, or the row has gone) goes by itself:
  // its refusal, if any, becomes a toast, and the focus goes to the row's Hide if it was in the question. Nothing is hidden.
  const hidingGone = hiding !== null && !hidingLive;
  const goneError = hidingGone ? hiding.error : '';
  const goneId = hidingGone ? hiding.id : null;
  useEffect(() => {
    if (!goneId) return;
    if (goneError) toast(goneError);
    if (focusInRow(goneId)) focusNext.current = { q: rowFocus(goneId) };
    hidingRef.current = null;
    setHidingState(null);
  }, [goneId, goneError, toast]);
  // A question that changes kind on a newer read (its button gone, or come) keeps the focus in it: when the
  // focus was in its row or lost with a removed button, it goes to the question's first button.
  const liveId = hidingLive?.id ?? null, liveKind = hidingLive?.ask.kind ?? null;
  useEffect(() => {
    if (!liveId || !focusInRow(liveId)) return;
    const row = document.getElementById(`cw-row-${liveId}`);
    if (row?.querySelector('.acts')?.contains(document.activeElement)) return;
    row?.querySelector<HTMLElement>(`${sel('cat-return', liveId)}, ${sel('cat-cancel', liveId)}`)?.focus();
  }, [liveId, liveKind]);

  /**
   * This month read now, from the server: a read begun after the press (any read still running is cancelled first), so
   * Hide never judges by a figure older than the press.
   */
  async function readMonthNow(n: number): Promise<BudgetMonth | null> {
    const key = keys.budget(budgetId, hideMonth, 'month', 'now');
    for (let tries = 0; tries < 3; tries++) {
      // A newer press reads for itself; this one stops rather than cancel that read.
      if (asked.current !== n) return null;
      const before = qc.getQueryState(key);
      const data = before?.dataUpdateCount ?? 0, errors = before?.errorUpdateCount ?? 0;
      await qc.refetchQueries({ queryKey: key, exact: true });
      const after = qc.getQueryState(key);
      if (after && after.dataUpdateCount > data && after.data) return after.data as BudgetMonth;
      if (after && after.errorUpdateCount > errors) throw after.error;
    }
    throw new Error(HIDE_TEXT.notRead);
  }

  /**
   * Hide on a category that is shown. The window shows no figures and no month, so it reads this month's budget when Hide
   * is pressed and judges by that (`hideAsk`): nothing held and nothing allocated later hides at once; money held, or
   * allocated later, opens the row's question; anything else (overspent, line items holding money) is explained under the
   * row. A payment category and the monthly buffer are sent straight on; the server answers as before. Does nothing while
   * this row's hide is on its way, and a read for an earlier press opens nothing once Hide was pressed again.
   */
  async function startHide(item: CategoryItem) {
    // Nothing while this row's hide is on its way, and a toast says so.
    if (sending(item.id)) { toast(HIDE_TEXT.stillOnWay(item.name)); return; }
    setErr(null);
    setFound(null);
    setConfirm(null);
    const n = ++asked.current;
    let read: BudgetMonth | null;
    try {
      read = await readMonthNow(n);
    } catch (e) {
      if (mounted.current && asked.current === n) setErr({ at: item.id, text: errorText(e) });
      return;
    }
    if (!read || !mounted.current || asked.current !== n || sending(item.id)) return;
    const ask = askIn(read, item.id);
    if (ask.kind === 'now') { await sendHide(item, null); return; }
    // As the mock-up has it: on the press an explanation (overspent, line items) is the row's words, and only money to
    // return opens a question. A newer read can still turn an open question into one that explains.
    if (ask.kind !== 'return') { setErr({ at: item.id, text: hideWords(item.name, ask).main }); return; }
    setHiding({ id: item.id, error: '', n });
    focusLater(sel('cat-return', item.id));
  }
  /**
   * Closes question `n` only, with the focus on its row's Hide (or Show) button. Its words go with it. Closed while its
   * hide is on its way, a toast says so; the hide completes and its outcome is a toast.
   */
  function closeHide(n: number) {
    const h = hidingRef.current;
    if (h?.n !== n) return;
    if (sending(h.id)) toast(HIDE_TEXT.stillOnWay(groups ? findItem(groups, h.id)?.name ?? '' : ''));
    setHiding(null);
    focusLater(rowFocus(h.id));
  }
  /** Closes any question on row `id`, whichever press opened it; the focus moves only if it was in that row. */
  function closeRow(id: string) {
    const h = hidingRef.current;
    if (h?.id !== id) return;
    const inRow = focusInRow(id);
    setHiding(null);
    if (inRow) focusLater(rowFocus(id));
  }
  function hideKeys(e: KeyboardEvent<HTMLElement>) {
    // Escape puts the row back with the focus on Hide; the window closes on the next one. A held Enter sends nothing.
    if (e.key === 'Escape') {
      e.preventDefault();
      const h = hidingRef.current;
      if (h) closeHide(h.n);
    } else if (e.key === 'Enter' && e.repeat) e.preventDefault();
  }
  /**
   * The hide (SPEC 4.6, "Hide"): one write that clears the category out from this month on (this month's Available and
   * every later month's allocation back to Unallocated, one undo step on the budget page's history) and hides it; its answer
   * goes in through the money refresh with the categories (`useInvalidateHidden`). Once sent it completes: Escape and Cancel
   * wait. A hide that lands closes any question on that row, whichever press opened it. A refusal goes into the question
   * that sent it while it is open, otherwise it is a toast; a hide at once (`n` null) shows it under its row, or as a toast
   * once the window has closed. The month is then read again and every open question follows the new read.
   */
  async function sendHide(item: CategoryItem, n: number | null) {
    if (!beginHide(budgetId, item.id)) return;
    setErr(null);
    setFound(null);
    let done;
    try {
      done = await hide({ budgetId, month: hideMonth, scale: 'month', mode: 'now' }, item);
    } catch (e) {
      endHide(budgetId, item.id);
      const text = errorText(e);
      const h = mounted.current ? hidingRef.current : null;
      // A hide at once shows its refusal under its row; a question's goes into it while it is open, otherwise a toast.
      if (n === null && mounted.current) setErr({ at: item.id, text });
      else if (n !== null && h?.n === n) setHiding({ ...h, error: text });
      else toast(text);
      return;
    }
    endHide(budgetId, item.id);
    if (mounted.current) closeRow(item.id);
    toast(`${hideReturnedWords(done.answer.returnedCents, done.answer.laterCents)}${item.name} hidden`);
    await done.refreshed;
    // Drawn hidden now, the row has Show: the focus goes there if it is still in the row.
    if (mounted.current && focusInRow(item.id) && !hidingRef.current) { focusLater(rowFocus(item.id)); redraw((n) => n + 1); }
  }

  // ---------- move ----------
  async function moveTo(item: CategoryItem, d: Destination) {
    setMoving(null);
    focusLater(sel('menu', item.id));
    const where = d.kind === 'group' ? `${item.name} is now a category in ${d.label}` : `${item.name} is now a line item under ${d.label}`;
    const history = d.categoryId === null ? undefined : () => askFor({
      at: item.id, parentId: d.categoryId as string, back: sel('menu', item.id), done: where,
      send: (hold) => b.updateCategory(item.id, { ...moveRequest(d), ...withHold(hold) }),
      saved: () => { setFound(item.id); return sel('menu', item.id); },
    });
    if (await run(() => b.updateCategory(item.id, moveRequest(d)), where, item.id, undefined, history)) setFound(item.id);
  }

  // ---------- merge into (owner, 4 December 2026) ----------
  /**
   * A category chosen in Merge into…: the server's preview (the merge's own rules, nothing saved) gives the counts the question
   * asks about; a refusal shows under the row, in the server's words.
   */
  async function chooseMerge(item: CategoryItem, into: MergeTarget) {
    setMergePick(null);
    setErr(null);
    setFound(null);
    setConfirm(null);
    try {
      const view = await b.previewMergeCategory(item.id, into.id);
      if (!mounted.current) return;
      setMerging({ id: item.id, into, view, error: '' });
      focusLater(sel('cat-merge', item.id));
    } catch (e) {
      if (!mounted.current) return;
      setErr({ at: item.id, text: errorText(e) });
      focusLater(sel('menu', item.id));
    }
  }
  function closeMerge() {
    const m = mergingRef.current;
    if (!m) return;
    setMerging(null);
    focusLater(sel('menu', m.id));
  }
  /**
   * The merge (SPEC 4.9, "Merging a category"): one write sending the counts the person was asked about, so a row added
   * meanwhile is refused (`merge_changed`) and the question asks again with the new counts. Once sent it completes; a second
   * press does nothing. Not an undo step.
   */
  async function sendMerge(item: CategoryItem) {
    const m = mergingRef.current;
    if (!m || m.id !== item.id || mergeSending.current) return;
    mergeSending.current = true;
    setFound(null);
    try {
      await b.mergeCategory(item.id, { intoId: m.into.id, expectedTransactions: m.view.transactionCount, expectedReconciled: m.view.reconciledCount });
      setMerging(null);
      toast(MERGE_TEXT.done(item.name, m.into.label));
      setFound(m.into.id);
      focusLater(`#cw-row-${m.into.id}`);
    } catch (e) {
      const text = errorText(e);
      if (e instanceof ApiError && e.code === MERGE_CHANGED) {
        try {
          const view = await b.previewMergeCategory(item.id, m.into.id);
          if (mergingRef.current?.id === item.id) setMerging({ ...m, view, error: text });
        } catch (again) {
          setMerging(null);
          setErr({ at: item.id, text: errorText(again) });
        }
      } else if (mergingRef.current?.id === item.id) setMerging({ ...m, error: text });
      else toast(text);
    } finally {
      mergeSending.current = false;
      await invalidateMerge(budgetId);
      redraw((n) => n + 1);
    }
  }
  function mergeKeys(e: KeyboardEvent<HTMLElement>) {
    // Escape puts the row back with the focus on Merge into…; the window closes on the next one. A held Enter sends nothing.
    if (e.key === 'Escape') { e.preventDefault(); closeMerge(); }
    else if (e.key === 'Enter' && e.repeat) e.preventDefault();
  }
  const mergeWords = (item: CategoryItem, m: Merging) =>
    MERGE_TEXT.ask(item.name, m.into.label, MERGE_TEXT.moves(item.name, m.into.label, m.view.transactionCount, m.view.allocationMonths), m.view.reconciledCount, m.view.need);

  // ---------- rows ----------
  function line(item: CategoryItem | Category, siblings: readonly (CategoryItem | Category)[], index: number, child: boolean, groupId: string, parentId: string | null) {
    const payment = item.kind !== 'normal';
    // One write with the whole list in its new order (SPEC 4.32): the group's top-level categories, or the line items beside this one.
    const reorder = (dir: -1 | 1) => sendOrder(siblings, movedOrder(siblings, index, dir), (ids, from) => b.orderCategories({ groupId, parentId, ids, from }), `${item.name} moved`, item.id);
    const cls = ['mrow', child && 'child', item.isHidden && 'hidden', found === item.id && 'found', dragShown?.id === item.id && 'dragsrc'].filter(Boolean).join(' ');
    const askingMerge = merging?.id === item.id ? merging : null;
    return (
      <li key={item.id} className={cls} id={`cw-row-${item.id}`} tabIndex={-1} {...menuKeys(item.id, false)}>
        {grip(item.id, child ? 'item' : 'cat', item.name)}
        {renaming?.id === item.id ? nameBox(`New name for ${item.name}`) : (
          // The name is the Rename button (owner, 21 December 2026).
          <button type="button" className="mname" aria-label={`Rename ${item.name}`} title="Rename" data-w="rename" data-id={item.id}
            onClick={() => startRename(item.id, item.name, false)}>{item.name}</button>
        )}
        {item.isHidden && <small>hidden</small>}
        {payment && <small>payment category</small>}
        <span className="acts" onKeyDown={hidingLive?.id === item.id ? hideKeys : askingMerge ? mergeKeys : undefined}>
          {askingMerge ? (
            <>
              <span role="alert">{mergeWords(item, askingMerge)}</span>
              <button type="button" className="btn sm" data-w="cat-merge" data-id={item.id}
                onClick={(e) => { if (e.detail > 1) return; void sendMerge(item); }}>{MERGE_TEXT.go}</button>
              <button type="button" className="btn ghost sm" data-w="cat-mergekeep" data-id={item.id} onClick={closeMerge}>{MERGE_TEXT.keep}</button>
            </>
          ) : hidingLive?.id === item.id ? (
            <>
              <span role="alert">{(() => { const w = hideWords(item.name, hidingLive.ask); return w.later ? `${w.main} ${w.later}` : w.main; })()}</span>
              {hidingLive.ask.kind === 'return' && (() => {
                const n = hidingLive.n;
                return (
                  <button type="button" className="btn sm" data-w="cat-return" data-id={item.id} aria-disabled={sendingIds.has(item.id) || undefined}
                    onClick={(e) => { if (e.detail > 1 || sending(item.id)) return; void sendHide(item, n); }}>{HIDE_TEXT.go}</button>
                );
              })()}
              <button type="button" className="btn ghost sm" data-w="cat-cancel" data-id={item.id}
                onClick={() => closeHide(hidingLive.n)}>Cancel</button>
            </>
          ) : confirm === item.id ? (
            <>
              <span role="alert">Delete {item.name}?</span>
              <button type="button" className="btn sm" onClick={() => {
                setConfirm(null);
                focusLater('#win-title');
                void run(() => b.deleteCategory(item.id), `${item.name} deleted`, item.id).then((ok) => { if (!ok) focusLater(sel('menu', item.id)); });
              }}>Yes, delete</button>
              <button type="button" className="btn ghost sm" data-w="cat-keep" data-id={item.id} onClick={() => { setConfirm(null); focusLater(sel('menu', item.id)); }}>Cancel</button>
            </>
          ) : (
            <>
              {/* A hidden row keeps Show; everything else is in the row menu (owner, 21 December 2026). */}
              {item.isHidden && (
                <button type="button" className="btn ghost sm" aria-label={`Show ${item.name}`} data-w="cat-hide" data-id={item.id}
                  onClick={() => { focusLater(sel('menu', item.id)); void run(() => b.updateCategory(item.id, { isHidden: false }), `${item.name} shown`, item.id); }}>Show</button>
              )}
              <button type="button" className="btn ghost sm" aria-label={`Move ${item.name} up`} aria-disabled={ordering || index === 0 || undefined} onClick={() => void reorder(-1)}>↑</button>
              <button type="button" className="btn ghost sm" aria-label={`Move ${item.name} down`} aria-disabled={ordering || index === siblings.length - 1 || undefined} onClick={() => void reorder(1)}>↓</button>
              {moreButton(item.id, false, item.name)}
            </>
          )}
        </span>
        {/* A refusal of the question's hide is part of the question: it shows while the question does. */}
        {askingMerge?.error ? <p className="err" role="alert">{askingMerge.error}</p>
          : hidingLive?.id === item.id && hidingLive.error ? <p className="err" role="alert">{hidingLive.error}</p> : errLine(item.id)}
        {ask?.at === item.id && askLine(ask)}
      </li>
    );
  }

  function groupBlock(g: CategoryGroup, gi: number, all: CategoryGroup[]) {
    // One write with every group in its new order (SPEC 4.32).
    const reorder = (dir: -1 | 1) => sendOrder(all, movedOrder(all, gi, dir), (ids, from) => b.orderCategoryGroups(ids, from), `${g.name} moved`, g.id);
    return (
      // A group of controls, not a landmark.
      <div key={g.id} className={'mgroup' + (dragShown?.id === g.id ? ' dragsrc' : '')} role="group" aria-label={`${L.group} ${g.name}`} id={`cw-grp-${g.id}`}>
        <div className="mrow head" {...menuKeys(g.id, true)}>
          {grip(g.id, 'grp', `${L.group} ${g.name}`)}
          {renaming?.id === g.id ? nameBox(`New name for ${g.name}`) : (
            <button type="button" className="mname" aria-label={`Rename group ${g.name}`} title="Rename" data-w="rename" data-id={g.id}
              onClick={() => startRename(g.id, g.name, true)}>{g.name}</button>
          )}
          <span className="acts">
            {/* Delete is offered only while the group holds no category at all, and never on the card and loan payment group (owner, 4 December 2026). */}
            {groupConfirm === g.id && g.categories.length === 0 && g.systemKind === null ? (
              <>
                <span role="alert">{GROUP_TEXT.deleteAsk(g.name)}</span>
                <button type="button" className="btn sm" onClick={() => {
                  setGroupConfirm(null);
                  focusLater('#win-title');
                  void run(() => b.deleteCategoryGroup(g.id), GROUP_TEXT.deleted(g.name), g.id).then((ok) => { if (!ok) focusLater(sel('menu', g.id)); });
                }}>Yes, delete</button>
                <button type="button" className="btn ghost sm" data-w="grp-keep" data-id={g.id} onClick={() => { setGroupConfirm(null); focusLater(sel('menu', g.id)); }}>Cancel</button>
              </>
            ) : (
              <>
                <button type="button" className="btn ghost sm" aria-label={`Move group ${g.name} up`} aria-disabled={ordering || gi === 0 || undefined} onClick={() => void reorder(-1)}>↑</button>
                <button type="button" className="btn ghost sm" aria-label={`Move group ${g.name} down`} aria-disabled={ordering || gi === all.length - 1 || undefined} onClick={() => void reorder(1)}>↓</button>
                {moreButton(g.id, true, `group ${g.name}`)}
              </>
            )}
          </span>
          {errLine(g.id)}
        </div>
        <ul>
          {g.categories.map((c, ci) => (
            <li key={c.id} className="mcat" data-id={c.id}>
              <ul>
                {line(c, g.categories, ci, false, g.id, null)}
                {c.items.map((it, ii) => line(it, c.items, ii, true, g.id, c.id))}
              </ul>
              {ask?.at === addKey.item(c.id) ? askLine(ask) : addingTo === c.id && addLine(addKey.item(c.id), `New line item in ${c.name}`,
                (name) => b.createCategory({ groupId: g.id, parentId: c.id, name }), (name) => `${name} added to ${c.name}`,
                {
                  autoFocus: true,
                  cancel: () => { setAddingTo(null); setErr(null); focusLater(sel('menu', c.id)); },
                  after: () => { setAddingTo(null); focusLater(sel('menu', c.id)); },
                  history: (name) => askFor({
                    at: addKey.item(c.id), parentId: c.id, back: `[data-cw-add="${addKey.item(c.id)}"]`, done: `${name} added to ${c.name}`,
                    send: (hold) => b.createCategory({ groupId: g.id, parentId: c.id, name, ...withHold(hold) }),
                    // The new category holding both takes the old name and place; its own ⋯ takes the focus.
                    saved: (answer) => {
                      setAdds((x) => ({ ...x, [addKey.item(c.id)]: '' }));
                      setAddingTo(null);
                      return answer.parentId ? sel('menu', answer.parentId) : '#win-title';
                    },
                  }),
                })}
            </li>
          ))}
        </ul>
        {/* A payment group takes no new category (the server's payment_group_payments_only). */}
        {g.systemKind === null && addLine(addKey.category(g.id), `New category in ${g.name}`, (name) => b.createCategory({ groupId: g.id, name }), (name) => `${name} added`)}
      </div>
    );
  }

  const movingItem = moving && groups ? findItem(groups, moving) : undefined;
  const mergeItem = mergePick && groups ? findItem(groups, mergePick) : undefined;
  return (
    <>
      <p className="note">
        Money goes to a category, or to its line items if it has any.
        <InfoTip label="About hiding categories">
          <span>Hidden categories leave the budget page and its totals.</span>
          <span>Show brings one back, as does Hidden under the budget table.</span>
        </InfoTip>
        <InfoTip label="About the order">
          <span>Drag a row by its grip, or use ↑ and ↓.</span>
          <span>A drop in another group puts it last there.</span>
          <span>To make a category a line item, or a line item a category, use Move to… in ⋯.</span>
        </InfoTip>
      </p>
      {loadError && <p className="err" role="alert">{loadError.message}</p>}
      {!groups && !loadError && <p aria-busy="true">Loading</p>}
      {groups?.map((g, gi) => groupBlock(g, gi, groups))}
      {addLine(addKey.group, 'New group, such as Bills or Living', (name) => b.createCategoryGroup({ name }), (name) => `${name} added`)}
      {movingItem && groups && (
        <MoveToBox key={movingItem.id} groups={groups} item={movingItem}
          anchor={() => root.current?.querySelector<HTMLElement>(sel('menu', movingItem.id)) ?? null}
          onChoose={(d) => void moveTo(movingItem, d)}
          onClose={(refocus) => { setMoving(null); if (refocus) root.current?.querySelector<HTMLElement>(sel('menu', movingItem.id))?.focus(); }} />
      )}
      {mergeItem && groups && (
        <MergeToBox key={mergeItem.id} groups={groups} item={mergeItem}
          anchor={() => root.current?.querySelector<HTMLElement>(sel('menu', mergeItem.id)) ?? null}
          onChoose={(d) => void chooseMerge(mergeItem, d)}
          onClose={(refocus) => { setMergePick(null); if (refocus) root.current?.querySelector<HTMLElement>(sel('menu', mergeItem.id))?.focus(); }} />
      )}
      {menu && (() => {
        const shown = menuOf(menu);
        if (!shown) return null;
        return (
          // Drawn inside the window, so the window keeps its keys (a menu at the end of the page would be outside it).
          <ContextMenu items={shown.items} label={shown.label} x={menu.x} y={menu.y} under={menu.under} inPlace
            onAction={(go) => menuAct(menu, go)} onRefused={(why) => toast(why)}
            onClose={(refocus) => { setMenu(null); if (refocus) root.current?.querySelector<HTMLElement>(sel('menu', menu.id))?.focus(); }} />
        );
      })()}
      {dragShown && (
        <>
          {dragShown.line && (
            <div className="cw-dropline" aria-hidden="true" style={{ left: dragShown.line.left, top: dragShown.line.top, width: dragShown.line.width }}>
              <span hidden={!dragShown.line.words}>{dragShown.line.words}</span>
            </div>
          )}
          <div className="cw-dragghost" aria-hidden="true" style={{ left: dragShown.px + 14, top: dragShown.py + 10 }}>{dragShown.name}</div>
        </>
      )}
    </>
  );
}

/** Whether `id` is a line item (under a category). */
function isLineItem(groups: CategoryGroup[], id: string): boolean {
  return groups.some((g) => g.categories.some((c) => c.items.some((i) => i.id === id)));
}

/**
 * Every place a dragged row could land, worked out from the rows as drawn now (so after any scroll), inside the window `root`:
 * every place in its own list, and the end of every other list of its level (a line item's: only categories that have some)
 * in a group it may enter (`mayEnter`: no payment group for an ordinary row, none but its own for a payment category).
 */
function dragSpots(root: Element | null, groups: CategoryGroup[], d: { id: string; level: Level }): Spot[] {
  const out: Spot[] = [];
  if (!root) return out;
  const rect = (el: Element) => el.getBoundingClientRect();
  const byId = (id: string) => root.querySelector(`[id="${id}"]`);
  if (d.level === 'grp') {
    const els = groups.map((g) => byId(`cw-grp-${g.id}`));
    const i = groups.findIndex((g) => g.id === d.id);
    els.forEach((el, k) => {
      if (!el) return;
      const r = rect(el);
      out.push({ key: 'groups', k, mine: true, here: k === i || k === i + 1, ownerId: '', ownerName: '', groupId: '', box: null, y: r.top - 6, x1: r.left, x2: r.right, label: '' });
      if (k === els.length - 1) {
        out.push({ key: 'groups', k: k + 1, mine: true, here: k + 1 === i + 1, ownerId: '', ownerName: '', groupId: '', box: null, y: r.bottom + 6, x1: r.left, x2: r.right, label: '' });
      }
    });
    return out;
  }
  const kind = findItem(groups, d.id)?.kind ?? 'normal';
  const homeId = groups.find((g) => g.categories.some((c) => c.id === d.id || c.items.some((i) => i.id === d.id)))?.id;
  const enterable = groups.filter((g) => g.id === homeId || mayEnter(kind, g));
  const lists = d.level === 'cat'
    ? enterable.map((g) => {
      const box = byId(`cw-grp-${g.id}`);
      return { owner: g, groupId: g.id, key: `g:${g.id}`, items: g.categories as readonly { id: string }[], box, inset: 0, where: `in ${g.name}`,
        els: box ? [...box.querySelectorAll(':scope > ul > li.mcat')] : [], head: box?.querySelector(':scope > .mrow.head') ?? null };
    })
    : enterable.flatMap((g) => g.categories.filter((c) => c.items.length > 0).map((c) => {
      const box = root.querySelector(`li.mcat[data-id="${c.id}"]`);
      return { owner: c, groupId: g.id, key: `p:${c.id}`, items: c.items as readonly { id: string }[], box, inset: 24, where: `under ${c.name}`,
        els: box ? [...box.querySelectorAll(':scope > ul > li.mrow.child')] : [], head: byId(`cw-row-${c.id}`) };
    }));
  for (const list of lists) {
    const i = list.items.findIndex((x) => x.id === d.id), mine = i >= 0, n = list.els.length;
    const first = n ? list.els[0] : list.head, last = n ? list.els[n - 1] : list.head;
    if (!first || !last) continue;
    const span = rect(first), end = rect(last).bottom;
    for (const k of mine ? Array.from({ length: n + 1 }, (_, j) => j) : [n]) {
      const at = list.els[k];
      out.push({
        key: list.key, k, mine, here: mine && (k === i || k === i + 1), ownerId: list.owner.id, ownerName: list.owner.name, groupId: list.groupId,
        box: list.box, y: at ? rect(at).top : end, x1: span.left + list.inset, x2: span.right, label: `Last ${list.where}`,
      });
    }
  }
  return out;
}

/** The pointer chooses: over a list's box, that list's nearest place (another list offers only its end); elsewhere the nearest of all. */
function spotAt(spots: Spot[], y: number): Spot | null {
  const over = spots.find((s) => s.box && ((r) => y >= r.top && y <= r.bottom)(s.box.getBoundingClientRect()));
  const pool = over ? spots.filter((s) => s.key === over.key) : spots;
  return pool.reduce<Spot | null>((best, s) => (!best || Math.abs(s.y - y) < Math.abs(best.y - y) ? s : best), null);
}

function findItem(groups: CategoryGroup[], id: string): CategoryItem | undefined {
  for (const g of groups) for (const c of g.categories) {
    if (c.id === id) return c;
    const it = c.items.find((i) => i.id === id);
    if (it) return it;
  }
  return undefined;
}
