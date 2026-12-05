import { useEffect, useId, useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react';
import { createPortal } from 'react-dom';
import { formatMoney } from '../../money';

/**
 * Where the money for Fund comes from (SPEC 4.6): Unallocated as far as it goes, a category's spare money, or all of it,
 * below zero. A category's key is `c:` and its id.
 */
type FundKey = 'unallocated' | 'all' | `c:${string}`;
interface FundChoice { key: FundKey; words: string; belowZero: boolean; source?: FundSource }

/** A category with spare money (`funding.spareCents` above zero), by its full name. */
export interface FundSource { id: string; name: string; fullName: string; spareCents: number }

/** What the person chose: below zero or not, and the category the money comes from, if any. */
export interface FundPick { belowZero: boolean; source?: FundSource }

/**
 * The choices, from the server's figures: From Unallocated only while it would fund something, then each category with
 * spare money in the order given, then All of it last.
 */
function choicesFor(fromUnallocatedCents: number, sources: FundSource[]): FundChoice[] {
  return [
    ...(fromUnallocatedCents > 0 ? [{ key: 'unallocated' as const, words: `From Unallocated: funds ${formatMoney(fromUnallocatedCents)}`, belowZero: false }] : []),
    ...sources.map((s) => ({ key: `c:${s.id}` as const, words: `From ${s.fullName}: ${formatMoney(s.spareCents)} spare`, belowZero: false, source: s })),
    { key: 'all', words: 'All of it: takes Unallocated below zero', belowZero: true },
  ];
}

/** A held Enter or Space never sends, opens or advances anything; stopping its default also stops the click. */
function holdRepeat(e: KeyboardEvent<HTMLElement>) {
  if (e.repeat && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); e.stopPropagation(); }
}

const FOCUSABLE = 'button, [tabindex="0"]';

/**
 * The Fund box (owner, 3 December 2026): opened from the headline's Fund it when Unallocated does not cover everything
 * underfunded. It offers From Unallocated, each category with spare money (fund from a category, the same day), and All
 * of it. Below zero is never the default: with something unallocated From Unallocated is chosen, otherwise nothing is,
 * and Enter waits for a choice made by arrow or pointer. The choice is held by its key, so a refresh that takes the chosen
 * option away leaves nothing chosen rather than another. One request on confirm.
 */
export function FundBox({ totalCents, fromUnallocatedCents, sources, anchor, onClose, onConfirm, heading }: {
  totalCents: number; fromUnallocatedCents: number;
  /** The box's heading; Fund underfunded's by default. Fund until next pay names its own (owner, 6 December 2026). */
  heading?: string;
  /** Categories with spare money, in display order, from the server's unfiltered data. */
  sources: FundSource[];
  anchor: HTMLElement;
  /** Closes the box; focus goes back to Fund it unless `keepFocus` (a click elsewhere put it there). */
  onClose: (keepFocus?: boolean) => void;
  onConfirm: (pick: FundPick) => void;
}) {
  const id = useId();
  const box = useRef<HTMLDivElement>(null);
  const listRef = useRef<HTMLUListElement>(null);
  const choices = choicesFor(fromUnallocatedCents, sources);
  const [active, setActive] = useState<FundKey | null>(fromUnallocatedCents > 0 ? 'unallocated' : null);
  const chosen = choices.find((c) => c.key === active);
  // Two clicks before a render both see the box open; this ref sees the first.
  const sent = useRef(false);

  // Below the button, kept on screen; placed before it is shown, then the list takes focus.
  useLayoutEffect(() => {
    const el = box.current;
    if (!el) return;
    const r = anchor.getBoundingClientRect(), b = el.getBoundingClientRect();
    el.style.top = `${r.bottom + 6}px`;
    el.style.left = `${Math.max(8, Math.min(r.left, window.innerWidth - b.width - 8))}px`;
    el.style.visibility = 'visible';
    listRef.current?.focus();
  }, [anchor]);

  // A click anywhere else closes the box; focus stays where that click put it.
  useEffect(() => {
    const down = (e: MouseEvent) => {
      const t = e.target as Node;
      if (box.current?.contains(t) || anchor.contains(t)) return;
      onClose(true);
    };
    document.addEventListener('mousedown', down);
    return () => document.removeEventListener('mousedown', down);
  }, [anchor, onClose]);

  function confirm() {
    if (!chosen || sent.current) return;
    sent.current = true;
    onConfirm({ belowZero: chosen.belowZero, source: chosen.source });
  }

  function step(by: 1 | -1) {
    const i = choices.findIndex((c) => c.key === active);
    const next = i < 0 ? 0 : Math.max(0, Math.min(choices.length - 1, i + by));
    const to = choices[next];
    setActive(to?.key ?? null);
    // The list scrolls once it is long (every category holding spare money is a choice): keep the choice in sight, so
    // what Enter will send is never out of view. The option is already drawn; only its highlight moves.
    if (to) document.getElementById(optionId(to))?.scrollIntoView?.({ block: 'nearest' });
  }

  function onKeyDown(e: KeyboardEvent<HTMLDivElement>) {
    e.stopPropagation();
    if (e.key === 'Escape') { e.preventDefault(); onClose(); return; }
    if (e.key !== 'Tab') return;
    const stops = Array.from(box.current?.querySelectorAll<HTMLElement>(FOCUSABLE) ?? []);
    const first = stops[0], last = stops[stops.length - 1];
    if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last?.focus(); }
    else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first?.focus(); }
  }

  function onListKey(e: KeyboardEvent<HTMLUListElement>) {
    if (e.key === 'ArrowDown') { e.preventDefault(); step(1); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); step(-1); }
    else if (e.key === 'Enter') { e.preventDefault(); confirm(); }
  }

  const optionId = (c: FundChoice) => `${id}-o-${c.key.replace(/[^\w-]/g, '-')}`;
  return createPortal(
    <div ref={box} className="move-box fund-box" role="dialog" aria-modal="true" aria-labelledby={`${id}-t`} onKeyDown={onKeyDown}
      onKeyDownCapture={holdRepeat} style={{ visibility: 'hidden' }}>
      <h2 id={`${id}-t`}>{heading ?? `Fund ${formatMoney(totalCents)} underfunded`}</h2>
      <ul ref={listRef} className="move-list" role="listbox" tabIndex={0} aria-label="Fund from"
        aria-activedescendant={chosen ? optionId(chosen) : undefined} onKeyDown={onListKey}>
        {choices.map((c) => (
          <li key={c.key} id={optionId(c)} role="option" aria-selected={c === chosen}
            onMouseDown={(e) => e.preventDefault()}
            onClick={() => { setActive(c.key); listRef.current?.focus(); }}>
            <span>{c.words}</span>
          </li>
        ))}
      </ul>
      <div className="btnrow">
        {/* aria-disabled, never disabled, so the focus can rest on it while nothing is chosen. */}
        <button type="button" className="btn" aria-disabled={!chosen || undefined}
          onClick={(e) => { if (e.detail > 1) return; confirm(); }}>Fund</button>
        <button type="button" className="btn ghost" onClick={() => onClose()}>Cancel</button>
      </div>
    </div>,
    document.body,
  );
}
