import { useCallback, useLayoutEffect, useRef, useState, type KeyboardEvent, type PointerEvent } from 'react';
import { COLUMN_MAX, keyStep, RESIZABLE, type ColumnId } from '../../register/columns';
import type { useColumnWidths } from './useColumnWidths';

/**
 * The handle on a header cell's right edge. A drag (pointer capture, no text selection) or Left and Right (8 px, 32
 * with Shift; Home to the floor) set the column's width, starting from the width on screen (which differs from the
 * stored one when Note is hidden and the others share its room); a double-click sets it back to its default. A drag
 * ends on release, on cancel and when the capture is lost. Keys pressed on it never reach the register's shortcuts.
 * Shown only above phone width (CSS).
 */
export function ColumnGrip({ id, columns, layoutKey }: {
  id: ColumnId; columns: ReturnType<typeof useColumnWidths>;
  /** Changes whenever any column may have moved, so the width shown to assistive technology is measured again. */
  layoutKey: string;
}) {
  const col = RESIZABLE.find((c) => c.id === id);
  const ref = useRef<HTMLSpanElement>(null);
  const drag = useRef<{ x: number; w: number } | null>(null);
  /** A key changed the width and it is not yet stored: written once, when the key comes up (or the focus leaves). */
  const unsaved = useRef(false);
  const [measured, setMeasured] = useState<number | null>(null);
  /** The cell's width on screen now, or null where there is no layout (tests). */
  const onScreen = useCallback(() => {
    const w = ref.current?.parentElement?.getBoundingClientRect().width;
    return w ? Math.round(w) : null;
  }, []);
  const measure = useCallback(() => setMeasured(onScreen()), [onScreen]);
  // Its cell's width moves with the window and with the other columns: one observer for the handle's life, not one per
  // drag move. ResizeObserver is missing only in tests.
  useLayoutEffect(() => {
    const cell = ref.current?.parentElement;
    const observer = typeof ResizeObserver === 'undefined' || !cell ? null : new ResizeObserver(measure);
    if (observer && cell) observer.observe(cell);
    window.addEventListener('resize', measure);
    return () => { observer?.disconnect(); window.removeEventListener('resize', measure); };
  }, [measure]);
  // Measured again whenever any column may have moved, where no observer saw it.
  useLayoutEffect(() => { measure(); }, [measure, layoutKey]);
  if (!col) return null;
  const stored = columns.widths[id];
  const floor = col.floor;
  const now = measured ?? stored ?? col.fallback;
  /** The width a change starts from: the cell's width on screen now, or the stored one where there is no layout. */
  const start = () => onScreen() ?? stored ?? now;

  function onKeyDown(e: KeyboardEvent) {
    if (e.key === 'Tab') return;
    e.stopPropagation();
    const step = keyStep(e.key, e.shiftKey);
    if (step === null) return;
    e.preventDefault();
    columns.set(id, step === 'floor' ? floor : start() + step, false);
    unsaved.current = true;
  }
  function settle() {
    if (!unsaved.current) return;
    unsaved.current = false;
    columns.commit();
  }
  function onPointerDown(e: PointerEvent<HTMLSpanElement>) {
    if (e.button > 0) return;
    e.preventDefault();
    e.stopPropagation();
    e.currentTarget.setPointerCapture?.(e.pointerId);
    drag.current = { x: e.clientX, w: start() };
  }
  function onPointerMove(e: PointerEvent<HTMLSpanElement>) {
    if (!drag.current) return;
    columns.set(id, drag.current.w + e.clientX - drag.current.x, false);
  }
  function onPointerEnd(e: PointerEvent<HTMLSpanElement>) {
    if (!drag.current) return;
    drag.current = null;
    if (e.currentTarget.hasPointerCapture?.(e.pointerId)) e.currentTarget.releasePointerCapture?.(e.pointerId);
    columns.commit();
  }

  return (
    <span ref={ref} className="colgrip" role="separator" aria-orientation="vertical" tabIndex={0} aria-label={`Resize ${col.label} column`}
      aria-valuenow={now} aria-valuemin={col.floor} aria-valuemax={COLUMN_MAX}
      onKeyDown={onKeyDown} onKeyUp={settle} onBlur={settle} onPointerDown={onPointerDown} onPointerMove={onPointerMove} onPointerUp={onPointerEnd} onPointerCancel={onPointerEnd} onLostPointerCapture={onPointerEnd}
      onClick={(e) => e.stopPropagation()} onDoubleClick={(e) => { e.stopPropagation(); columns.reset(id); }} />
  );
}
