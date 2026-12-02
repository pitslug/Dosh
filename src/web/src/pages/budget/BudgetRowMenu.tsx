import { useEffect, useRef, useState, type KeyboardEvent, type MouseEvent, type ReactNode } from 'react';
import { api, errorText } from '../../api';
import type { BudgetCategory, BudgetMonth } from '../../api/types';
import { findCategory } from '../../budget/logic';
import { BUFFER_TEXT } from '../../labels';
import { useInvalidatePlan } from '../../queries';
import { ContextMenu, type MenuEntry } from '../../ui/ContextMenu';
import { useToast } from '../../ui/Toast';
import { useOpenWindow } from '../../windows/BudgetWindows';
import type { Mover } from './useMove';
import { RenameBox, type Renaming } from './RenameBox';

type Go = 'needs' | 'move' | 'rename' | 'hide' | 'cats';

/**
 * What the menu offers for a category (mockups/budget.html, rmenuItems). A choice that cannot act says why, in the
 * server's words: Set Needs and Move money on a category holding line items (judged from the budget as sent, hidden line
 * items included), Set Needs on a card's payment category and on the monthly buffer while it is in effect. There is no Delete: that stays in the Categories window.
 */
function menuItems(c: BudgetCategory, holdsItems: boolean, isBuffer: boolean): MenuEntry<Go>[] {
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
    { go: 'hide', label: 'Hide', key: 'H', off: '' },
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
 * (Cover overspending when overspent) the move box, Rename puts a box in place of the name, Hide hides it at once, and
 * Edit categories opens the Categories window at it. It is the register's row menu in look and keys (`ContextMenu`).
 * `data` is the budget on screen (shown categories), whose budget every write goes to; `mayAllocate` judges from the
 * budget as sent whether a category holds line items.
 */
export function useBudgetRowMenu({ data, mayAllocate, mover, onSelect, onNeed, layout }: {
  data: BudgetMonth | undefined; mayAllocate: (c: BudgetCategory) => boolean; mover: Mover;
  onSelect: (id: string) => void; onNeed: (id: string) => void; layout: 'list' | 'runway' | 'board';
}): { hooks: RowMenuHooks; menu: ReactNode } {
  const [open, setOpen] = useState<Open | null>(null);
  const [renaming, setRenaming] = useState<Renaming | null>(null);
  const renamingRef = useRef(renaming);
  renamingRef.current = renaming;
  const saving = useRef(false);
  const toast = useToast();
  const invalidate = useInvalidatePlan();
  const openWindow = useOpenWindow();
  const category = (id: string) => (data ? findCategory(data.groups, id) : undefined);
  const rowOf = (id: string) => document.querySelector<HTMLElement>(`[data-cat="${id}"]`);
  // The row to give the focus back to once Rename's box has gone: a Board tile is a button again only then.
  const [refocus, setRefocus] = useState<string | null>(null);
  const renamingId = renaming?.id ?? null;
  // Only when no Rename box is open and the focus has not gone to something the person chose meanwhile.
  useEffect(() => {
    if (!refocus) return;
    setRefocus(null);
    if (renamingId) return;
    const now = document.activeElement;
    if (now && now !== document.body) return;
    rowOf(refocus)?.focus();
  }, [refocus, renamingId]);

  function show(c: BudgetCategory, el: HTMLElement, x?: number, y?: number) {
    if (mover.open) mover.close(true);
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

  async function hide(c: BudgetCategory) {
    if (!data) return;
    const budgetId = data.budgetId;
    try {
      await api.forBudget(budgetId).updateCategory(c.id, { isHidden: true });
      toast(`${c.name} hidden. Show it again in Categories.`);
    } catch (e) {
      toast(errorText(e));
    } finally {
      await invalidate(budgetId);
    }
  }

  function act(go: Go) {
    const o = open;
    const c = o && category(o.id);
    if (!o || !c) return close(false);
    close(go === 'needs' || go === 'hide');
    if (go === 'needs') onNeed(c.id);
    else if (go === 'move') {
      // The List opens the box at the row's own figure; the other layouts at the explain panel's, which shows this
      // category now it is selected.
      const anchor = (layout === 'list' ? o.back.querySelector<HTMLElement>('td:last-child button') : null)
        ?? document.querySelector<HTMLElement>('.detail button.move') ?? o.back;
      mover.toggle(c, anchor);
    } else if (go === 'rename') setRenaming({ id: c.id, draft: c.name, err: '', select: true });
    else if (go === 'hide') void hide(c);
    else openWindow({ kind: 'categories', at: c.id, back: o.back });
  }

  // ---------- Rename ----------
  /** Saves Rename's box; after Enter the focus goes back to the row, after leaving the box it stays where it went. */
  async function save(refocusRow: boolean) {
    const r = renamingRef.current;
    const c = r && category(r.id);
    if (!r || !c || !data || saving.current) return;
    const name = r.draft.trim().split(/\s+/).filter(Boolean).join(' ');
    if (!name || name === c.name) { renamingRef.current = null; setRenaming(null); if (refocusRow) setRefocus(r.id); return; }
    saving.current = true;
    const budgetId = data.budgetId;
    try {
      await api.forBudget(budgetId).updateCategory(c.id, { name });
      if (renamingRef.current?.id === r.id) renamingRef.current = null;
      setRenaming((cur) => (cur?.id === r.id ? null : cur));
      toast(`Renamed to ${name}`);
      if (refocusRow) setRefocus(r.id);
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
    if (r) setRefocus(r.id);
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
      : c.name),
    renaming: (c) => renaming?.id === c.id,
  };

  const shown = open && category(open.id);
  const menu = shown && open ? (
    <ContextMenu items={menuItems(shown, !mayAllocate(shown), !!data?.buffer?.inEffect && data.buffer.categoryId === shown.id)} label={`Actions for ${shown.name}`} x={open.x} y={open.y}
      onAction={act} onRefused={(why) => toast(why)} onClose={close} />
  ) : null;
  return { hooks, menu };
}
