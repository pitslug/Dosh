import { useEffect, useId, useLayoutEffect, useRef, useState, type KeyboardEvent, type MouseEvent, type ReactNode } from 'react';
import { placeUnder, useCloseOnScroll } from './floating';
import { InfoIcon } from './icons';

/**
 * A small "i" after a heading, label or figure that opens a short explanation beside it (owner, 13 December 2026), so the
 * words are there when wanted and out of the way otherwise (mockups/assets/infotip.js, `.infotip` in dosh.css).
 *
 * - A real button: a click, Enter or Space opens and closes it, never a hover. `label` names it ("About LVR").
 * - The tip sits under the button, or above it when there is more room there, kept inside the window (`placeUnder`).
 * - Escape (from the button or inside the tip) closes it with the focus on the button, and is `preventDefault`ed, so a
 *   `Dialog` or budget window around it stays open. While it is closed Escape is left alone.
 * - A press outside, a page scroll or a resize closes it; a press inside does not. A held key does nothing.
 *
 * The tip is drawn right after the button, not in a portal, so it stays inside a modal dialog for screen readers and for
 * the dialog's own keys. It is a `span`, so it may sit inside a heading or a paragraph: give its children as `span`s
 * (each is drawn as its own short paragraph). Place it after a `label` element rather than inside one, so its name
 * does not join the control's; a click on the tip's words never reaches a label around it all the same.
 */
export function InfoTip({ label, children }: { label: string; children: ReactNode }) {
  const [open, setOpen] = useState(false);
  const id = useId();
  const button = useRef<HTMLButtonElement>(null);
  const tip = useRef<HTMLSpanElement>(null);

  useLayoutEffect(() => {
    if (open && button.current && tip.current) placeUnder(button.current, tip.current, null);
  }, [open]);
  useCloseOnScroll(open, () => tip.current, () => setOpen(false));
  useEffect(() => {
    if (!open) return;
    const down = (e: Event) => {
      const inside = e.target instanceof Node && (button.current?.contains(e.target) || tip.current?.contains(e.target));
      if (!inside) setOpen(false);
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

  // A click on the tip's words must not reach a label it sits in (which would tick or focus its control); a link still works.
  const quietClick = (e: MouseEvent<HTMLSpanElement>) => {
    if (!(e.target instanceof Element && e.target.closest('a'))) e.preventDefault();
  };

  return (
    <>
      <button ref={button} type="button" className="infotip" aria-label={label} title={label} aria-expanded={open} aria-controls={id}
        onClick={() => setOpen((o) => !o)} onKeyDown={keys}>
        <InfoIcon />
      </button>
      <span ref={tip} id={id} className="infotip-pop" hidden={!open} onKeyDown={keys} onClick={quietClick}>{children}</span>
    </>
  );
}
