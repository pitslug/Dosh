import { useEffect, useRef, useState } from 'react';
import { ACCOUNTS_PANEL, loadWidth, saveWidth, type WidthSpec } from './panelWidth';

/**
 * A resizable panel's width, with ONE authority (the accounts panel by default). The width SHOWN is the stored width (or the
 * default) limited by `capOf(window width)`, worked out here and recomputed when the window is resized; the stylesheet only reads
 * it, as a custom property. The handle works on the width shown: a change is kept only if it is a width that is shown, so making a
 * capped panel wider does nothing and writes nothing, and making it narrower stores the new, smaller width. A stored width
 * bigger than the cap is never touched, so a wider window gets it back. Where the cap is under the range's least the panel stays
 * at the cap and `disabled` says the handle does nothing. `width` is what the layout reads: null while the width shown is the
 * stylesheet's default. A resize that does not change the cap that matters renders nothing.
 */
export function usePanelWidth(spec: WidthSpec = ACCOUNTS_PANEL, capOf: (viewport: number) => number = () => Infinity) {
  const [stored, setStored] = useState<number | null>(() => loadWidth(spec));
  // The window's width is read on the first render (so it already draws the capped width) and kept in a ref; only a change in the
  // cap that matters re-renders. A cap above the range's widest never matters, so it is held at the widest.
  const viewport = useRef(window.innerWidth);
  const capNow = () => Math.min(capOf(viewport.current), spec.max);
  const cap = capNow();
  const [, rerender] = useState(0);
  const shownCap = useRef(cap);
  shownCap.current = cap;
  const capOfRef = useRef(capOf);
  capOfRef.current = capOf;
  useEffect(() => {
    const onResize = () => {
      viewport.current = window.innerWidth;
      if (Math.min(capOfRef.current(viewport.current), spec.max) !== shownCap.current) rerender((n) => n + 1);
    };
    window.addEventListener('resize', onResize);
    onResize();
    return () => window.removeEventListener('resize', onResize);
  }, [spec.max]);
  const max = cap;
  const disabled = cap < spec.min;
  const shown = Math.round(Math.min(stored ?? spec.usual, cap));
  const latest = useRef(stored);
  /** A change since the last write: a drag moves live and writes once, on release. */
  const dirty = useRef(false);
  return {
    spec, cap, max, disabled, stored, shown,
    /** What the layout reads: the width shown, or null while it is the default. */
    width: stored === null && shown === spec.usual ? null : shown,
    /**
     * Asks for a width: the one shown after it is the request clamped to the range and the cap. A request that is already the
     * width shown, or any request while disabled, changes nothing (and so writes nothing). `store` writes it at once.
     */
    set: (px: number, store: boolean): boolean => {
      if (disabled) return false;
      const w = Math.round(Math.min(max, Math.max(spec.min, px)));
      if (w === shown) return false;
      const next = w === spec.usual ? null : w;
      latest.current = next;
      dirty.current = true;
      setStored(next);
      if (store) { saveWidth(spec, next); dirty.current = false; }
      return true;
    },
    /** Writes what a drag or a key left, once, if anything changed. */
    commit: () => { if (!dirty.current) return; dirty.current = false; saveWidth(spec, latest.current); },
    /** Back to the default: forgets the stored width. */
    reset: () => { if (disabled) return; latest.current = null; dirty.current = false; setStored(null); saveWidth(spec, null); },
  };
}
export type PanelWidth = ReturnType<typeof usePanelWidth>;
