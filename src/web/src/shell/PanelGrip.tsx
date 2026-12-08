import { useRef, type KeyboardEvent, type PointerEvent } from 'react';
import { PANEL_DEFAULT, PANEL_MAX, PANEL_MIN } from './panelWidth';
import type { PanelWidth } from './usePanelWidth';

/**
 * The handle on the accounts panel's right edge (owner, 8 December 2026). A drag (pointer capture, no text selection) or
 * Left and Right (8 px, 32 with Shift; Home and End to the least and most) set the width, starting from the width on
 * screen; a double-click sets it back to the default. A drag ends on release, on cancel and when the capture is lost. Keys
 * pressed on it never reach the page's shortcuts. Shown only above phone width (CSS). It is a child of the panel's
 * `aside`, which is positioned, so the handle sits on the edge.
 */
export function PanelGrip({ panel }: { panel: PanelWidth }) {
  const ref = useRef<HTMLDivElement>(null);
  const drag = useRef<{ x: number; w: number } | null>(null);
  const now = panel.width ?? PANEL_DEFAULT;
  /** The panel's width on screen now, or the one in force where there is no layout (tests). */
  const start = () => { const w = ref.current?.parentElement?.getBoundingClientRect().width; return w ? Math.round(w) : now; };

  function onKeyDown(e: KeyboardEvent) {
    if (e.key === 'Tab') return;
    e.stopPropagation();
    const big = e.shiftKey ? 32 : 8;
    const next = e.key === 'ArrowRight' ? start() + big : e.key === 'ArrowLeft' ? start() - big : e.key === 'Home' ? PANEL_MIN : e.key === 'End' ? PANEL_MAX : null;
    if (next === null) return;
    e.preventDefault();
    panel.set(next, true);
  }
  function onPointerDown(e: PointerEvent<HTMLDivElement>) {
    if (e.button > 0) return;
    e.preventDefault();
    e.stopPropagation();
    e.currentTarget.setPointerCapture?.(e.pointerId);
    drag.current = { x: e.clientX, w: start() };
  }
  function onPointerMove(e: PointerEvent<HTMLDivElement>) {
    if (drag.current) panel.set(drag.current.w + e.clientX - drag.current.x, false);
  }
  function onPointerEnd(e: PointerEvent<HTMLDivElement>) {
    if (!drag.current) return;
    drag.current = null;
    if (e.currentTarget.hasPointerCapture?.(e.pointerId)) e.currentTarget.releasePointerCapture?.(e.pointerId);
    panel.commit();
  }

  return (
    <div ref={ref} className="panelgrip" role="separator" aria-orientation="vertical" tabIndex={0} aria-label="Resize the accounts panel"
      aria-valuenow={now} aria-valuemin={PANEL_MIN} aria-valuemax={PANEL_MAX}
      onKeyDown={onKeyDown} onPointerDown={onPointerDown} onPointerMove={onPointerMove} onPointerUp={onPointerEnd} onPointerCancel={onPointerEnd} onLostPointerCapture={onPointerEnd}
      onClick={(e) => e.stopPropagation()} onDoubleClick={(e) => { e.stopPropagation(); panel.reset(); }} />
  );
}
