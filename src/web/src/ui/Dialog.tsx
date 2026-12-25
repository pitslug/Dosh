import { useEffect, useRef, type KeyboardEvent, type ReactNode } from 'react';

/**
 * A modal window over a veil. Escape or a click on the veil closes it, Tab
 * stays inside it, and focus goes back where it came from on close.
 */
export function Dialog({ label, onClose, children, wide, className, returnFocusQuietly }: {
  label: string; onClose: () => void; children: ReactNode; wide?: boolean; className?: string;
  /** Give the focus back with `focusVisible: false` (where the browser knows the option), so a keyboard close leaves no focus-visible styling on the control it returns to. */
  returnFocusQuietly?: boolean;
}) {
  const ref = useRef<HTMLDivElement>(null);

  useEffect(() => {
    const returnTo = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    // An "i" beside a heading (`InfoTip`) is never where a window starts.
    ref.current?.querySelector<HTMLElement>('input, select, textarea, button:not(:disabled):not(.infotip)')?.focus();
    return () => { if (returnFocusQuietly) returnTo?.focus({ focusVisible: false } as FocusOptions); else returnTo?.focus(); };
    // Read once, with the opener: the window is keyed by what it shows.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  function onKeyDown(e: KeyboardEvent<HTMLDivElement>) {
    // Keys inside the window never reach the page's own shortcuts.
    e.stopPropagation();
    // A control inside that handled Escape itself (closing a calendar or a list) keeps the window open.
    if (e.key === 'Escape') { if (e.defaultPrevented) return; e.preventDefault(); onClose(); return; }
    if (e.key !== 'Tab' || !ref.current) return;
    const focusable = [...ref.current.querySelectorAll<HTMLElement>('input, select, button, [tabindex="0"]')].filter((el) => !el.hasAttribute('disabled'));
    // Judged by what lies beyond the focus, which may be on a heading or other text that Tab itself never reaches.
    const beyond = e.shiftKey ? Node.DOCUMENT_POSITION_PRECEDING : Node.DOCUMENT_POSITION_FOLLOWING;
    if (focusable.some((el) => (document.activeElement?.compareDocumentPosition(el) ?? 0) & beyond)) return;
    e.preventDefault();
    focusable[e.shiftKey ? focusable.length - 1 : 0]?.focus();
  }

  return (
    <div className="veil" onMouseDown={(e) => { if (e.target === e.currentTarget) onClose(); }}>
      <div className={'dialog' + (wide ? ' wide' : '') + (className ? ` ${className}` : '')} role="dialog" aria-modal="true" aria-label={label} ref={ref} onKeyDown={onKeyDown}>
        {children}
      </div>
    </div>
  );
}
