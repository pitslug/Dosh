import { useRef, type KeyboardEvent, type PointerEvent } from 'react';
import type { PanelWidth } from './usePanelWidth';

/**
 * The handle on a side panel's edge (owner, 8 December 2026): the accounts panel's right edge, or (`side="left"`) the budget
 * page's category panel's left edge. A drag (pointer capture, no text selection) or the arrow keys (8 px, 32 with Shift)
 * move the edge, so dragging or pressing away from the panel widens it; Home and End go to the least and the most; a
 * double-click sets the default. All start from the width on screen. A drag ends on release, on cancel and when the capture
 * is lost. Keys pressed on it never reach the page's shortcuts. Shown only above phone width (CSS). `panelOf` finds the panel
 * it sizes (its parent, the accounts `aside`, unless told otherwise).
 */
export function PanelGrip({ panel, side = 'right', label = 'Resize the accounts panel', controls, panelOf = (g) => g.parentElement }: {
  panel: PanelWidth; side?: 'left' | 'right'; label?: string; /** The id of the panel it sizes (`aria-controls`). */ controls?: string; panelOf?: (grip: HTMLElement) => HTMLElement | null;
}) {
  const { min } = panel.spec;
  const { max, disabled, shown } = panel;
  const ref = useRef<HTMLDivElement>(null);
  const drag = useRef<{ x: number; w: number } | null>(null);
  /** A key changed the width and it is not yet stored: it is written once, when the key comes up (or the focus leaves). */
  const unsaved = useRef(false);
  const now = shown;
  // A left-edge handle's edge moves left as the panel widens.
  const toward = side === 'left' ? -1 : 1;
  /** The panel's width on screen now, or the one in force where there is no layout (tests). */
  const start = () => { const w = ref.current ? panelOf(ref.current)?.getBoundingClientRect().width : 0; return w ? Math.round(w) : now; };

  function onKeyDown(e: KeyboardEvent) {
    if (disabled) return;
    // Tab moves on; a Ctrl, Meta or Alt combination is not the handle's (undo and redo still work from here).
    if (e.key === 'Tab' || e.ctrlKey || e.metaKey || e.altKey) return;
    e.stopPropagation();
    const big = e.shiftKey ? 32 : 8;
    const widen = side === 'left' ? 'ArrowLeft' : 'ArrowRight';
    const narrow = side === 'left' ? 'ArrowRight' : 'ArrowLeft';
    const next = e.key === widen ? start() + big : e.key === narrow ? start() - big : e.key === 'Home' ? min : e.key === 'End' ? max : null;
    if (next === null) return;
    e.preventDefault();
    // The page follows at once, however long the key is held; the one write comes with the key up.
    // A request that is not a width shown (wider at the cap) changes nothing, and so leaves nothing to write.
    if (panel.set(next, false)) unsaved.current = true;
  }
  function settle() {
    if (!unsaved.current) return;
    unsaved.current = false;
    panel.commit();
  }
  function onPointerDown(e: PointerEvent<HTMLDivElement>) {
    if (e.button > 0 || disabled) return;
    e.preventDefault();
    e.stopPropagation();
    e.currentTarget.setPointerCapture?.(e.pointerId);
    drag.current = { x: e.clientX, w: start() };
  }
  function onPointerMove(e: PointerEvent<HTMLDivElement>) {
    if (drag.current) panel.set(drag.current.w + toward * (e.clientX - drag.current.x), false);
  }
  function onPointerEnd(e: PointerEvent<HTMLDivElement>) {
    if (!drag.current) return;
    drag.current = null;
    if (e.currentTarget.hasPointerCapture?.(e.pointerId)) e.currentTarget.releasePointerCapture?.(e.pointerId);
    panel.commit();
  }

  return (
    <div ref={ref} className={'panelgrip' + (side === 'left' ? ' detailgrip' : '')} role="separator" aria-orientation="vertical" tabIndex={0} aria-label={label}
      aria-controls={controls} aria-disabled={disabled ? true : undefined} aria-valuenow={now} aria-valuemin={disabled ? now : min} aria-valuemax={max}
      onKeyDown={onKeyDown} onKeyUp={settle} onBlur={settle} onPointerDown={onPointerDown} onPointerMove={onPointerMove} onPointerUp={onPointerEnd} onPointerCancel={onPointerEnd} onLostPointerCapture={onPointerEnd}
      onClick={(e) => e.stopPropagation()} onDoubleClick={(e) => { e.stopPropagation(); if (!disabled) panel.reset(); }} />
  );
}
