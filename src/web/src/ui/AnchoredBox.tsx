import { useEffect, useLayoutEffect, useRef, type KeyboardEvent, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { holdRepeat } from './heldKeys';

/** What Tab goes round. */
const STOPS = 'input, button:not(:disabled), a, [tabindex="0"]';

/**
 * A small box that opens at something on the page and asks one thing: the budget page's Move, Fund and Hide boxes and its
 * name and group panels. It sits under what it opened at, kept on screen, or above it where there is no room below; above,
 * it hangs from its bottom edge, so a box that grows or shrinks stays against what it opened at. While it is open the focus
 * stays inside: Tab goes round it, no key reaches the page behind, and a held Enter or Space does nothing. Escape calls
 * `onEscape`; a press anywhere else calls `onAway`, and the focus stays where that press put it. What closing means, and
 * where the focus then goes, is the caller's.
 */
export function AnchoredBox({ at, align = 'left', inset = 0, className = '', label, labelledBy, describedBy, focusFirst, ownButton, onEscape, onAway, children }: {
  /** What the box opens at, as it is when the box opens: a row drawn again under an open box never moves the box or the focus. */
  at: HTMLElement;
  /** Which of its edges the box lines up with, and how far in from it. */
  align?: 'left' | 'right';
  inset?: number;
  className?: string;
  label?: string;
  labelledBy?: string;
  describedBy?: string;
  /** Puts the focus in the box, once, when it has been placed: a box still hidden cannot be focused. */
  focusFirst: () => void;
  /** The control that opened the box, when a press on it is its own to answer (it closes the box itself). */
  ownButton?: () => HTMLElement | null;
  onEscape: () => void;
  onAway: () => void;
  children: ReactNode;
}) {
  const box = useRef<HTMLDivElement>(null);

  // Placed before it is shown, then focused. Once, as it opens.
  useLayoutEffect(() => {
    const el = box.current;
    if (!el) return;
    const r = at.getBoundingClientRect(), b = el.getBoundingClientRect();
    const below = r.bottom + 6;
    if (below + b.height > window.innerHeight && r.top - 6 - b.height > 0) el.style.bottom = `${window.innerHeight - r.top + 6}px`;
    else el.style.top = `${below}px`;
    const left = align === 'right' ? r.right - b.width : r.left + inset;
    el.style.left = `${Math.max(8, Math.min(left, window.innerWidth - b.width - 8))}px`;
    el.style.visibility = 'visible';
    focusFirst();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const now = useRef({ ownButton, onAway });
  now.current = { ownButton, onAway };
  useEffect(() => {
    const down = (e: MouseEvent) => {
      const t = e.target as Node;
      if (box.current?.contains(t) || now.current.ownButton?.()?.contains(t)) return;
      now.current.onAway();
    };
    document.addEventListener('mousedown', down);
    return () => document.removeEventListener('mousedown', down);
  }, []);

  function onKeyDown(e: KeyboardEvent<HTMLDivElement>) {
    e.stopPropagation();
    if (e.key === 'Escape') { e.preventDefault(); onEscape(); return; }
    if (e.key !== 'Tab') return;
    const stops = Array.from(box.current?.querySelectorAll<HTMLElement>(STOPS) ?? []);
    const first = stops[0], last = stops[stops.length - 1];
    if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last?.focus(); }
    else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first?.focus(); }
  }

  return createPortal(
    <div ref={box} className={`move-box ${className}`.trim()} role="dialog" aria-modal="true" aria-label={label} aria-labelledby={labelledBy}
      aria-describedby={describedBy} onKeyDown={onKeyDown} onKeyDownCapture={holdRepeat} style={{ visibility: 'hidden' }}>
      {children}
    </div>,
    document.body,
  );
}
