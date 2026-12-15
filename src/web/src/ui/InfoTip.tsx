import { useEffect, useId, useLayoutEffect, useRef, useState, type FocusEvent, type KeyboardEvent, type MouseEvent, type ReactNode } from 'react';
import { keepFixedInPlace, placeUnder, useCloseOnScroll } from './floating';
import { InfoIcon } from './icons';

/**
 * A small "i" after a heading, label or figure that opens a short explanation beside it (owner, 13 December 2026), so the
 * words are there when wanted and out of the way otherwise (mockups/assets/infotip.js, `.infotip` in dosh.css).
 *
 * - A real button: a click, Enter or Space opens and closes it, never a hover. `label` names it ("About LVR").
 * - The tip sits under the button, or above it when there is more room there, kept inside the window (`placeUnder`, then
 *   held 8 px inside the top and bottom; a tip taller than the window scrolls inside itself), and drawn there even inside
 *   a size container or a transform (`keepFixedInPlace`).
 * - Escape (from the button or inside the tip) closes it with the focus on the button, and is `preventDefault`ed, so a
 *   `Dialog` or budget window around it stays open. While it is closed Escape is left alone.
 * - A press outside, a page scroll or a resize closes it, and if the focus was in the tip it goes to the button; a press
 *   inside does not. The focus leaving for something outside closes it; focus going nowhere (a press on the words) does not.
 * - A held key does nothing. A click on the "i" or on the tip stops there: it never reaches a row or figure around it.
 *
 * A tip carries words only, never a link or another control: the window and `Dialog` tab stops do not count on it.
 * `Dialog` never starts its focus on the "i". The tip is drawn right after the button, not in a portal, so it stays
 * inside a modal dialog for screen readers and for the dialog's own keys. It is a `span`, so it may sit inside a heading
 * or a paragraph: give its children as `span`s (each is drawn as its own short paragraph). Never place it inside a
 * `button`, a link or a `label` (a button inside those is invalid, and in a label its name joins the control's): put it
 * after them.
 */
export function InfoTip({ label, children }: { label: string; children: ReactNode }) {
  const [open, setOpen] = useState(false);
  const id = useId();
  const button = useRef<HTMLButtonElement>(null);
  const tip = useRef<HTMLSpanElement>(null);

  /** Closes the tip without leaving the focus on something now hidden. */
  const close = () => {
    if (tip.current && tip.current.contains(document.activeElement)) button.current?.focus();
    setOpen(false);
  };
  const closeRef = useRef(close);
  closeRef.current = close;

  useLayoutEffect(() => {
    const b = button.current, t = tip.current;
    if (!open || !b || !t) return;
    placeUnder(b, t, null);
    const top = parseFloat(t.style.top);
    t.style.top = `${Math.max(8, Math.min(top, innerHeight - t.offsetHeight - 8))}px`;
    keepFixedInPlace(t);
  }, [open]);
  useCloseOnScroll(open, () => tip.current, () => closeRef.current());
  useEffect(() => {
    if (!open) return;
    const down = (e: Event) => {
      const inside = e.target instanceof Node && (button.current?.contains(e.target) || tip.current?.contains(e.target));
      if (!inside) closeRef.current();
    };
    document.addEventListener('mousedown', down, true);
    return () => document.removeEventListener('mousedown', down, true);
  }, [open]);

  function keys(e: KeyboardEvent<HTMLElement>) {
    if ((e.key === 'Enter' || e.key === ' ') && e.repeat) { e.preventDefault(); return; }
    if (e.key === 'Escape' && open) {
      e.preventDefault();
      setOpen(false);
      button.current?.focus();
    }
  }

  // The focus leaving for something outside closes it; leaving for nowhere (a press on the words) or within does not.
  const leave = (e: FocusEvent<HTMLElement>) => {
    const to = e.relatedTarget;
    if (!(to instanceof Node)) return;
    if (button.current?.contains(to) || tip.current?.contains(to)) return;
    setOpen(false);
  };

  // A click on the tip's words reaches nothing around it: no row, figure or label.
  const quietClick = (e: MouseEvent<HTMLSpanElement>) => { e.preventDefault(); e.stopPropagation(); };

  return (
    <>
      <button ref={button} type="button" className="infotip" aria-label={label} title={label} aria-expanded={open} aria-controls={id}
        onClick={(e) => { e.stopPropagation(); setOpen((o) => !o); }} onKeyDown={keys} onBlur={leave}>
        <InfoIcon />
      </button>
      <span ref={tip} id={id} className="infotip-pop" hidden={!open} onKeyDown={keys} onClick={quietClick} onBlur={leave}>{children}</span>
    </>
  );
}
