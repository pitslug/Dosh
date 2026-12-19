import { useEffect, useId, useLayoutEffect, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { createPortal } from 'react-dom';
import type { BudgetCategory, BudgetMonth } from '../../api/types';
import { findCategory, isHiddenIn } from '../../budget/logic';
import { monthName } from '../../dates';
import { centsToEntry, formatMoney, parseAmountEntry } from '../../money';
import { UNALLOCATED_SIDE, type MoveSide, type Mover } from './useMove';

/** The words a figure's button is named by: what clicking it does, and the figure. */
function moveFigureName(c: BudgetCategory): string {
  const a = c.figures.availableCents;
  return a < 0 ? `Cover ${c.name}, overspent by ${formatMoney(-a)}` : `Move money out of ${c.name}, ${formatMoney(a)} available`;
}

/**
 * A category's Available figure. For a category money can be allocated to, while the month on screen can be written
 * to, it is a button that opens the move box; drawn exactly as the plain figure, so no column or row changes size.
 */
export function MoveFigure({ category: c, mover, mayEdit, className, children }: {
  category: BudgetCategory; mover: Mover; className?: string; children: React.ReactNode;
  /** Whether the person may change the budget, from the parent: a figure is drawn for every row. */
  mayEdit: boolean;
}) {
  // Nothing hints at a button for someone who may not change the budget (SPEC 4.39).
  if (!mayEdit) return <span className={className?.replace('edit move', '').trim() || undefined}>{children}</span>;
  if (!mover.mayMove(c) || !mover.target) return <span className={className}>{children}</span>;
  const open = mover.open?.categoryId === c.id;
  return (
    <button type="button" className={className} aria-label={moveFigureName(c)} aria-haspopup="dialog" aria-expanded={open}
      onKeyDown={holdRepeat}
      onClick={(e) => { e.stopPropagation(); mover.toggle(c, e.currentTarget); }}>
      {children}
    </button>
  );
}

/**
 * A held Enter or Space repeats. A repeat never opens, advances or sends anything: holding Enter on a figure would
 * otherwise open the box, go to the list and move the whole Available to the first choice. Stopping the key's default
 * also stops the click a button would make of it.
 */
function isRepeat(e: KeyboardEvent<HTMLElement>): boolean {
  return e.repeat && (e.key === 'Enter' || e.key === ' ');
}
function holdRepeat(e: KeyboardEvent<HTMLElement>) {
  if (isRepeat(e)) { e.preventDefault(); e.stopPropagation(); }
}

interface Choice extends MoveSide { key: string; availableCents: number; item: boolean }
type Line = { kind: 'head'; key: string; name: string; item: boolean } | { kind: 'choice'; choice: Choice };

/**
 * Unallocated, then each group's categories under its heading, line items under their category. Never `self`, and never
 * a category that may not be allocated to (one whose line items are all hidden looks like a leaf in `data`). A hidden
 * category or line item is never offered, either way: the page shows none (owner, 4 December 2026; SPEC 4.6, 4.9), and
 * money that reaches one is moved after showing it from the Hidden list.
 */
function linesOf(data: BudgetMonth, selfId: string, mayMove: (c: BudgetCategory) => boolean): Line[] {
  const lines: Line[] = [{ kind: 'choice', choice: { ...UNALLOCATED_SIDE, key: 'unallocated', availableCents: data.unallocatedCents, item: false } }];
  for (const g of data.groups) {
    const shown = g.categories.filter((c) => !c.isHidden);
    if (!shown.length) continue;
    lines.push({ kind: 'head', key: 'g-' + g.id, name: g.name, item: false });
    for (const c of shown) {
      if (c.items.length) {
        const items = c.items.filter((i) => !i.isHidden);
        if (!items.length) continue;
        lines.push({ kind: 'head', key: 'p-' + c.id, name: c.name, item: true });
        for (const i of items) if (i.id !== selfId) lines.push({ kind: 'choice', choice: { id: i.id, name: i.name, key: i.id, availableCents: i.figures.availableCents, item: true } });
      } else if (c.id !== selfId && mayMove(c)) lines.push({ kind: 'choice', choice: { id: c.id, name: c.name, key: c.id, availableCents: c.figures.availableCents, item: false } });
    }
  }
  return lines;
}

/** The lines whose choice matches the filter, with the group and category headings above each match. */
function filtered(lines: Line[], text: string): Line[] {
  const q = text.trim().toLocaleLowerCase();
  if (!q) return lines;
  const out: Line[] = [];
  let group: Line | null = null, parent: Line | null = null;
  for (const line of lines) {
    if (line.kind === 'head') {
      if (line.item) parent = line; else { group = line; parent = null; }
      continue;
    }
    if (!line.choice.item) parent = null;
    if (!line.choice.name.toLocaleLowerCase().includes(q)) continue;
    for (const head of [group, parent]) if (head && !out.includes(head)) out.push(head);
    out.push(line);
  }
  return out;
}

const FOCUSABLE = 'input, button:not(:disabled), [tabindex="0"]';

/**
 * The move box (SPEC 4.6, "Move"): opened from a category's Available figure. Positive or zero: Move, the whole
 * Available, To. Overspent: Cover, the overspend, From, judged when the box opens. One request; a refusal shows the
 * server's words here.
 */
export function MoveBox({ data, mover }: { data: BudgetMonth; mover: Mover }) {
  const { open } = mover;
  // Read from the figures on screen each render, so the box always shows the category as it now stands.
  const c = open ? findCategory(data.groups, open.categoryId) : undefined;
  // `data` is the budget as sent: a category hidden meanwhile (another tab, any refresh) is gone, as if deleted.
  const gone = !!open && (!c || isHiddenIn(data.groups, c.id) || !mover.mayMove(c));
  useEffect(() => { if (gone) mover.close(true); }, [gone, mover]);
  if (!open || !c || gone || !mover.target) return null;
  // Keyed by category, so another figure starts a fresh box.
  return <Box key={open.categoryId} data={data} mover={mover} category={c} anchor={open.anchor} />;
}

function Box({ data, mover, category: c, anchor }: { data: BudgetMonth; mover: Mover; category: BudgetCategory; anchor: HTMLElement }) {
  // Move or Cover is decided once, as the box opens: a refresh that takes Available across zero while it is open never
  // turns what was typed ("20 to Fuel") round. The prefill still follows the figure, in the direction the box has.
  const [cover] = useState(() => c.figures.availableCents < 0);
  const prefill = Math.max(0, cover ? -c.figures.availableCents : c.figures.availableCents);
  const title = cover ? 'Cover' : 'Move';
  const id = useId();
  const box = useRef<HTMLDivElement>(null);
  const amountRef = useRef<HTMLInputElement>(null);
  const chooserRef = useRef<HTMLInputElement>(null);
  // Follows the prefill until the person types, so an allocation that lands just after the box opens shows in it.
  const [typed, setTyped] = useState<string | null>(null);
  const amount = typed ?? centsToEntry(prefill);
  const [query, setQuery] = useState('');
  const [active, setActive] = useState(0);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  // Two clicks before a render both see busy false; this ref sees the first.
  const sending = useRef(false);

  const all = useMemo(() => linesOf(data, c.id, mover.mayMove), [data, c.id, mover.mayMove]);
  const lines = useMemo(() => filtered(all, query), [all, query]);
  const choices = lines.flatMap((l) => (l.kind === 'choice' ? [l.choice] : []));
  const chosen = choices[Math.min(active, choices.length - 1)];

  // Below the figure, its right edge at the figure's, kept on screen; above it when there is no room below. Placed
  // before it is shown, then the amount takes focus: a box still hidden cannot be focused.
  useLayoutEffect(() => {
    const el = box.current;
    if (!el) return;
    const r = anchor.getBoundingClientRect(), b = el.getBoundingClientRect();
    // Above, it hangs from its bottom edge, so a shorter list after filtering stays against the figure.
    const below = r.bottom + 6;
    if (below + b.height > window.innerHeight && r.top - 6 - b.height > 0) el.style.bottom = `${window.innerHeight - r.top + 6}px`;
    else el.style.top = `${below}px`;
    el.style.left = `${Math.max(8, Math.min(r.right - b.width, window.innerWidth - b.width - 8))}px`;
    el.style.visibility = 'visible';
    amountRef.current?.focus();
    amountRef.current?.select();
  }, [anchor]);

  // A click anywhere else closes the box; focus stays where that click put it.
  useEffect(() => {
    const down = (e: MouseEvent) => {
      const t = e.target as Node;
      if (box.current?.contains(t) || anchor.contains(t)) return;
      mover.close(true);
    };
    document.addEventListener('mousedown', down);
    return () => document.removeEventListener('mousedown', down);
  }, [anchor, mover]);

  async function submit(choice: Choice | undefined) {
    if (sending.current) return;
    const cents = parseAmountEntry(amount, prefill);
    if (cents === null || cents <= 0) return setError('Enter an amount more than zero.');
    if (!choice) return setError(`Choose where the money ${cover ? 'comes from' : 'goes'}.`);
    const self = { id: c.id, name: c.name };
    sending.current = true;
    setBusy(true);
    const refused = cover ? await mover.send(choice, self, cents) : await mover.send(self, choice, cents);
    // On success the box is gone; on a refusal it stays with the server's words.
    if (refused !== null) { sending.current = false; setBusy(false); setError(refused); }
  }

  function onKeyDown(e: KeyboardEvent<HTMLDivElement>) {
    e.stopPropagation();
    if (e.key === 'Escape') { e.preventDefault(); mover.close(); return; }
    if (e.key !== 'Tab') return;
    const stops = Array.from(box.current?.querySelectorAll<HTMLElement>(FOCUSABLE) ?? []);
    const first = stops[0], last = stops[stops.length - 1];
    if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last?.focus(); }
    else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first?.focus(); }
  }

  function onChooserKey(e: KeyboardEvent<HTMLInputElement>) {
    if (e.key === 'ArrowDown') { e.preventDefault(); setActive((i) => Math.min(i + 1, choices.length - 1)); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); setActive((i) => Math.max(i - 1, 0)); }
    else if (e.key === 'Enter') { e.preventDefault(); void submit(chosen); }
  }

  const optionId = (choice: Choice) => `${id}-o-${choice.key}`;
  const side = cover ? 'From' : 'To';
  return createPortal(
    <div ref={box} className="move-box" role="dialog" aria-modal="true" aria-labelledby={`${id}-t`} onKeyDown={onKeyDown}
      onKeyDownCapture={(e) => { if (isRepeat(e) && (e.key === 'Enter' || e.target instanceof HTMLButtonElement)) { e.preventDefault(); e.stopPropagation(); } }}
      style={{ visibility: 'hidden' }}>
      <h2 id={`${id}-t`}>{title}</h2>
      <p className="sub">{c.name}, {monthName(data.month)}</p>
      <label htmlFor={`${id}-a`}>Amount</label>
      <input id={`${id}-a`} ref={amountRef} className="move-amt" inputMode="decimal" value={amount}
        onChange={(e) => { setTyped(e.target.value); setError(null); }}
        onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); chooserRef.current?.focus(); } }} />
      <label htmlFor={`${id}-c`}>{side}</label>
      <input id={`${id}-c`} ref={chooserRef} role="combobox" aria-expanded="true" aria-controls={`${id}-l`} aria-autocomplete="list"
        aria-activedescendant={chosen ? optionId(chosen) : undefined} placeholder="Type to find a category" value={query}
        onChange={(e) => { setQuery(e.target.value); setActive(0); setError(null); }} onKeyDown={onChooserKey} />
      <ul id={`${id}-l`} className="move-list" role="listbox" aria-label={side}>
        {lines.map((line) => line.kind === 'head'
          ? <li key={line.key} role="presentation" className={line.item ? 'mhead parent' : 'mhead'}>{line.name}</li>
          : (
            <li key={line.choice.key} id={optionId(line.choice)} role="option" data-name={line.choice.name}
              aria-selected={line.choice === chosen} className={line.choice.item ? 'item' : undefined}
              onMouseDown={(e) => e.preventDefault()}
              onClick={() => { setActive(choices.indexOf(line.choice)); chooserRef.current?.focus(); }}>
              <span>{line.choice.name}</span><span className={line.choice.availableCents < 0 ? 'neg' : undefined}>{formatMoney(line.choice.availableCents)}</span>
            </li>
          ))}
        {!choices.length && <li role="presentation" className="mhead">Nothing matches.</li>}
      </ul>
      {error && <p className="move-err" role="alert">{error}</p>}
      <div className="btnrow">
        <button type="button" className="btn" disabled={busy} onClick={() => void submit(chosen)}>{title}</button>
        <button type="button" className="btn ghost" onClick={() => mover.close()}>Cancel</button>
      </div>
    </div>,
    document.body,
  );
}
