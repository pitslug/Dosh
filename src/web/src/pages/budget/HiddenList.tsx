import { useEffect, useId, useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react';
import { createPortal } from 'react-dom';
import { api, errorText } from '../../api';
import type { BudgetGroup } from '../../api/types';
import { hiddenEntries, hiddenList, type HiddenEntry } from '../../budget/logic';
import { HIDE_TEXT, L } from '../../labels';
import { formatMoney } from '../../money';
import { useInvalidatePlan } from '../../queries';
import { useMayEdit } from '../../budgets/access';
import { useToast } from '../../ui/Toast';

/**
 * Hidden ({n}) under the last group, and its list (owner, 4 December 2026; mockups/hidden.html). Hidden categories have no
 * rows on the budget page; this lists them under the group each came from (a shown category's hidden line items under its
 * name), each entry a button that shows it at once (`PATCH /categories/{id}` with `isHidden: false`, not an undo step) with
 * a toast. The list stays open on the next entry and closes when none are left; Escape, Tab or a click elsewhere closes it;
 * the arrow keys, Home and End move. An entry shows its Available, the server's figure, only when it is not zero.
 * Someone who may not change the budget reads the same list: its entries are not buttons, and the box itself takes the focus (SPEC 4.39).
 * `groups` is the budget as the server sent it (hidden ones included); `budgetId` the budget whose figures are on screen.
 */
export function HiddenList({ groups, budgetId }: { groups: BudgetGroup[]; budgetId: string }) {
  const id = useId();
  const [open, setOpen] = useState(false);
  const control = useRef<HTMLButtonElement>(null);
  const box = useRef<HTMLDivElement>(null);
  // The table the control sits under, kept while the list is open (the control goes when the last entry is shown).
  const tableRef = useRef<HTMLElement | null>(null);
  const toast = useToast();
  const invalidate = useInvalidatePlan();
  const mayEdit = useMayEdit();
  // Entries being shown: a second press on one sends nothing.
  const showing = useRef(new Set<string>());
  // The entry to focus once the list is drawn again without the one shown: its index, and how many entries there were.
  const [focusAt, setFocusAt] = useState<{ index: number; from: number } | null>(null);
  const list = hiddenList(groups);
  const entries = hiddenEntries(groups);
  const count = entries.length;

  function close(refocus: boolean) {
    setOpen(false);
    setFocusAt(null);
    if (refocus) control.current?.focus();
  }

  // Under the control, kept on screen; placed before it is shown, then its first entry takes the focus.
  useLayoutEffect(() => {
    const el = box.current, at = control.current;
    if (!open || !el || !at) return;
    tableRef.current = at.closest<HTMLElement>('section');
    const r = at.getBoundingClientRect(), b = el.getBoundingClientRect();
    el.style.top = `${r.bottom + 6 + b.height > window.innerHeight ? Math.max(8, r.top - 6 - b.height) : r.bottom + 6}px`;
    el.style.left = `${Math.max(8, Math.min(r.left, window.innerWidth - b.width - 8))}px`;
    el.style.visibility = 'visible';
    if (!el.contains(document.activeElement)) (el.querySelector<HTMLElement>('button.hopt') ?? el).focus();
  }, [open]);

  // After a show the list is drawn from the newest read: once the shown entry has gone, the focus goes to the entry now at
  // its place.
  useEffect(() => {
    if (!focusAt || !open || count === focusAt.from) return;
    const opts = Array.from(box.current?.querySelectorAll<HTMLElement>('.hopt') ?? []);
    if (!opts.length) return;
    opts[Math.min(focusAt.index, opts.length - 1)]?.focus();
    setFocusAt(null);
  }, [focusAt, open, count]);

  // Nothing left to show: the list closes and the focus goes to the table.
  useEffect(() => {
    if (open && count === 0) {
      setOpen(false);
      // The control has gone with the last entry; the table it sat under takes the focus.
      const table = tableRef.current;
      if (table?.isConnected) { table.tabIndex = -1; table.focus(); }
    }
  }, [open, count]);

  useEffect(() => {
    if (!open) return;
    const down = (e: MouseEvent) => {
      const t = e.target as Node;
      if (box.current?.contains(t) || control.current?.contains(t)) return;
      setOpen(false);
      setFocusAt(null);
    };
    document.addEventListener('mousedown', down);
    return () => document.removeEventListener('mousedown', down);
  }, [open]);

  async function show(entry: HiddenEntry, index: number) {
    if (showing.current.has(entry.id)) return;
    showing.current.add(entry.id);
    const group = groups.find((g) => g.categories.some((c) => c.id === entry.id || c.items.some((i) => i.id === entry.id)))?.name ?? '';
    try {
      await api.forBudget(budgetId).updateCategory(entry.id, { isHidden: false });
      toast(HIDE_TEXT.shown(entry.name, group));
      setFocusAt({ index, from: count });
    } catch (e) {
      toast(errorText(e));
    } finally {
      showing.current.delete(entry.id);
      await invalidate(budgetId);
    }
  }

  function onKeyDown(e: KeyboardEvent<HTMLDivElement>) {
    e.stopPropagation();
    const opts = Array.from(box.current?.querySelectorAll<HTMLElement>('.hopt') ?? []);
    const i = opts.indexOf(document.activeElement as HTMLElement);
    if (e.key === 'Escape' || e.key === 'Tab') { e.preventDefault(); close(true); return; }
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      opts[Math.min(opts.length - 1, Math.max(0, i + (e.key === 'ArrowDown' ? 1 : -1)))]?.focus();
      return;
    }
    if (e.key === 'Home' || e.key === 'End') { e.preventDefault(); opts[e.key === 'Home' ? 0 : opts.length - 1]?.focus(); return; }
    if ((e.key === 'Enter' || e.key === ' ') && e.repeat) e.preventDefault();
  }

  if (!count) return null;
  let index = -1;
  const entryButton = (entry: HiddenEntry, item: boolean) => {
    const at = ++index;
    const a = entry.availableCents;
    if (!mayEdit) {
      return (
        <li key={entry.id} className={item ? 'item' : undefined}>
          <span className="hopt plain"><span>{entry.name}</span>{a ? <b className={a < 0 ? 'neg' : undefined}>{formatMoney(a)}</b> : null}</span>
        </li>
      );
    }
    return (
      <li key={entry.id} className={item ? 'item' : undefined}>
        <button type="button" className="hopt" aria-label={`Show ${entry.name}${a ? `, ${formatMoney(a)} ${L.available.toLowerCase()}` : ''}`}
          onClick={(e) => { if (e.detail > 1) return; void show(entry, at); }}>
          <span>{entry.name}</span>{a ? <b className={a < 0 ? 'neg' : undefined}>{formatMoney(a)}</b> : null}
        </button>
      </li>
    );
  };
  return (
    <div className="hidbar">
      <button ref={control} type="button" aria-haspopup="dialog" aria-expanded={open} onClick={() => (open ? close(true) : setOpen(true))}>{HIDE_TEXT.list(count)}</button>
      {open && createPortal(
        <div ref={box} tabIndex={-1} className="move-box hid-list" role="dialog" aria-modal="true" aria-labelledby={`${id}-t`} onKeyDown={onKeyDown} style={{ visibility: 'hidden' }}>
          <h2 id={`${id}-t`}>{mayEdit ? HIDE_TEXT.listTitle : HIDE_TEXT.listTitleView}</h2>
          <ul className="move-list">
            {list.map((g) => [
              <li key={`g-${g.id}`} className="mhead" role="presentation">{g.name}</li>,
              ...g.rows.flatMap((r) => (r.kind === 'entry' ? [entryButton(r.entry, false)]
                : [<li key={`p-${r.id}`} className="mhead parent" role="presentation">{r.name}</li>, ...r.items.map((it) => entryButton(it, true))])),
            ])}
          </ul>
        </div>,
        document.body,
      )}
    </div>
  );
}
