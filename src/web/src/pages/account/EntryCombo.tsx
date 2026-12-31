import {
  forwardRef, useId, useImperativeHandle, useLayoutEffect, useRef, useState,
  type ChangeEvent, type InputHTMLAttributes, type KeyboardEvent, type MouseEvent,
} from 'react';
import { createPortal } from 'react-dom';
import { placeUnder, useCloseOnScroll } from '../../ui/floating';
import { formatMoney } from '../../money';
import { defaultHighlight, optionsOf, type ListOption, type ListSection } from '../../register/lists';

const lower = (s: string) => s.toLowerCase();

export interface EntryComboProps extends Omit<InputHTMLAttributes<HTMLInputElement>, 'value' | 'onChange' | 'role' | 'list'> {
  value: string;
  /** The box's text changed by typing. */
  onType: (value: string) => void;
  /** An answer was chosen (Enter, Tab after typing, or a click): its label goes in the box. */
  onChoose: (label: string) => void;
  /**
   * Ctrl+Enter with the list open: the highlighted answer is taken as Enter would take it, without moving on, and the key
   * goes on to the row, which saves. Without it the key goes to the row as it is.
   */
  onTake?: (label: string) => void;
  /** What the list shows for what has been typed since it opened (null: nothing yet). */
  sections: (q: string | null) => ListSection[];
  /** The list's accessible name. */
  listLabel: string;
  /** The list is at least this wide. */
  minWidth?: number;
  /** Enter is this box's own even when it chooses nothing, so it never answers a question asked in the bar above the list. */
  ownEnter?: boolean;
  /** Choosing writes at once, so only Enter on an answer or a click chooses: Tab closes the list and moves on. */
  atOnce?: boolean;
}

/**
 * One of the edit row's list boxes (owner, 1 December 2026; mockups/register.html): Payee, Category and a split line's
 * Category. A `combobox` whose `listbox` floats under it, fixed to the window so the register never clips it: compact
 * rows in normal weight, section headings that cannot be chosen. It opens when the box gets the focus, and as you type
 * it filters; Up and Down move the highlight (`aria-activedescendant`), Enter, Tab after typing, or a click chooses;
 * Escape closes it, and Down or a click in the box opens it again. The box keeps the focus throughout, so typing always reaches it. A key it
 * handles is marked handled (`preventDefault`), so the row's own keys leave it alone: a second Escape, with the list
 * closed, reaches the row and cancels it. It closes when the focus leaves the box or the page really scrolls. A pinned
 * answer (Split under the Category list) sits beneath the scrolling answers as the listbox's last option.
 */
export const EntryCombo = forwardRef<HTMLInputElement, EntryComboProps>(function EntryCombo(
  { value, onType, onChoose, onTake, sections, listLabel, minWidth = 240, ownEnter = false, atOnce = false, onFocus, onBlur, onClick, onKeyDown, className, ...rest }, ref,
) {
  const id = useId();
  const listId = `${id}-list`;
  const box = useRef<HTMLInputElement>(null);
  const pop = useRef<HTMLDivElement>(null);
  // The part of the list that scrolls; a pinned answer sits beneath it, always in view.
  const scroller = useRef<HTMLDivElement>(null);
  useImperativeHandle(ref, () => box.current as HTMLInputElement);
  const [open, setOpen] = useState(false);
  // What was typed since the list opened; null while nothing has been.
  const [q, setQ] = useState<string | null>(null);
  // The highlighted option chosen with the arrows; null: the usual one (the first match, or the answer the box holds).
  const [moved, setMoved] = useState<number | null>(null);
  const shown = open ? sections(q) : [];
  const options = optionsOf(shown);
  // Once something is typed: an exact match, then one starting with it, then the first (`defaultHighlight`).
  const usual = q !== null ? defaultHighlight(options, q) : options.findIndex((o) => lower(o.label) === lower(value.trim()));
  const hi = moved !== null && moved < options.length ? moved : usual;
  const optionId = (k: number) => `${id}-o${k}`;

  // Read-only (its row is being saved), it neither opens nor chooses, so what it searches never leaves the box's text.
  const readOnly = !!rest.readOnly;
  const show = (typed: string | null) => { if (readOnly) return; setOpen(true); setQ(typed); setMoved(null); };
  const close = () => { setOpen(false); setQ(null); setMoved(null); };
  const choose = (o: ListOption | undefined) => { if (!o || readOnly) return; close(); onChoose(o.label); };

  useLayoutEffect(() => {
    if (!open || !box.current || !pop.current) return;
    placeUnder(box.current, pop.current, minWidth);
  });
  // The highlighted option in view, with its heading when it is the first under one; centred when the list opens.
  const opened = useRef(false);
  useLayoutEffect(() => {
    const list = scroller.current;
    if (!open || !list) { opened.current = false; return; }
    const o = hi >= 0 ? document.getElementById(optionId(hi)) : null;
    if (!o || !list.contains(o)) return;
    const prev = o.previousElementSibling;
    const head = prev && prev.matches('.phead, .psub') ? (prev as HTMLElement) : null;
    const top = (head ?? o).offsetTop, bottom = o.offsetTop + o.offsetHeight;
    if (!opened.current) list.scrollTop = Math.max(0, top - (list.clientHeight - o.offsetHeight) / 2);
    else if (top < list.scrollTop) list.scrollTop = top;
    else if (bottom > list.scrollTop + list.clientHeight) list.scrollTop = bottom - list.clientHeight;
    opened.current = true;
  });
  useCloseOnScroll(open, () => pop.current, close);

  function keys(e: KeyboardEvent<HTMLInputElement>) {
    onKeyDown?.(e);
    if (e.defaultPrevented) return;
    if (ownEnter && e.key === 'Enter') e.preventDefault();
    if (!open) {
      if (e.key === 'ArrowDown' && !e.altKey) { e.preventDefault(); show(null); }
      return;
    }
    if (e.key === 'Escape') { e.preventDefault(); close(); }
    // Enter still held from the press that opened this list (a button, the box before) chooses nothing in it.
    else if (e.key === 'Enter' && e.repeat) e.preventDefault();
    else if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      const n = options.length;
      if (!n) return;
      const down = e.key === 'ArrowDown';
      setMoved(hi < 0 ? (down ? 0 : n - 1) : Math.max(0, Math.min(n - 1, hi + (down ? 1 : -1))));
    } else if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) {
      // Not marked handled: the row saves, with the answer taken.
      const o = hi >= 0 ? options[hi] : undefined;
      close();
      if (o && onTake && !readOnly) onTake(o.label);
    } else if (e.key === 'Enter') {
      if (hi >= 0) { e.preventDefault(); choose(options[hi]); } else close();
    } else if (e.key === 'Tab') {
      if (!atOnce && !e.shiftKey && q !== null && hi >= 0) { e.preventDefault(); choose(options[hi]); } else close();
    }
  }

  // Options are numbered in the order `optionsOf` gives them: the scrolling answers, then a pinned one.
  let k = -1;
  const optionRow = (it: ListOption, j: number) => {
    const at = it.pinned ? options.indexOf(it) : ++k;
    const f = it.figure;
    return (
      <div key={j} id={optionId(at)} role="option" aria-selected={at === hi} data-label={it.label}
        className={['opt', it.indent && 'in1', it.add && 'add', it.pinned && 'pin'].filter(Boolean).join(' ')} onClick={() => choose(it)}>
        <span>{it.text}</span>
        {f !== undefined && <span className={['pav', f < 0 && 'neg', f === 0 && 'zero'].filter(Boolean).join(' ')}>{formatMoney(f)}</span>}
      </div>
    );
  };
  const pinned = options.filter((o) => o.pinned);
  const list = open && createPortal(
    <div ref={pop} id={listId} className="pop list" role="listbox" aria-label={listLabel}
      onMouseDown={(e: MouseEvent) => e.preventDefault()}>
      <div ref={scroller} className="pscroll" role="presentation">
        {!shown.some((s) => s.items.some((it) => !(it.kind === 'option' && it.pinned))) && <div className="pnote" role="presentation">Nothing matches</div>}
        {shown.map((s, n) => {
          const items = s.items.filter((it) => !(it.kind === 'option' && it.pinned));
          if (!items.length) return null;
          const headId = `${id}-h${n}`;
          const rows = items.map((it, j) => {
            if (it.kind === 'sub') return <div key={j} className="psub" role="presentation">{it.text}</div>;
            if (it.kind === 'note') return <div key={j} className="pnote" role="presentation">{it.text}</div>;
            return optionRow(it, j);
          });
          return s.head
            ? <div key={n} role="group" aria-labelledby={headId}><div className="phead" id={headId} role="presentation">{s.head}</div>{rows}</div>
            : <div key={n} role="presentation">{n > 0 && <div className="psep" />}{rows}</div>;
        })}
      </div>
      {/* A pinned answer (Split, owner 2 December 2026) is the listbox's last option, so Down past the last answer and a
          screen reader reach it as any other; it is drawn beneath the scrolling part, always in view. */}
      {pinned.length > 0 && <div className="pfoot" role="presentation">{pinned.map(optionRow)}</div>}
    </div>,
    document.body,
  );

  return (
    <>
      <input ref={box} type="text" autoComplete="off" {...rest} className={className} role="combobox" aria-autocomplete="list"
        aria-expanded={open} aria-controls={open ? listId : undefined} aria-activedescendant={open && hi >= 0 ? optionId(hi) : undefined}
        value={value}
        onChange={(e: ChangeEvent<HTMLInputElement>) => { if (readOnly) return; onType(e.target.value); show(e.target.value); }}
        onFocus={(e) => { onFocus?.(e); show(null); }}
        onBlur={(e) => { onBlur?.(e); close(); }}
        onClick={(e) => { onClick?.(e); if (!open) show(null); }}
        onKeyDown={keys} />
      {list}
    </>
  );
});
