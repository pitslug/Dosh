import { useRef, useState } from 'react';
import { ACCOUNTS_PANEL, clampWidth, loadWidth, saveWidth, type WidthSpec } from './panelWidth';

/**
 * A resizable panel's width (the accounts panel by default): live while the handle moves, stored when it is let go.
 * `width` is null while it is the default, so nothing differs from the stylesheet and nothing is kept.
 */
export function usePanelWidth(spec: WidthSpec = ACCOUNTS_PANEL) {
  const [width, setWidth] = useState<number | null>(() => loadWidth(spec));
  const latest = useRef(width);
  const put = (next: number | null, store: boolean) => {
    latest.current = next;
    setWidth(next);
    if (store) saveWidth(spec, next);
  };
  return {
    spec,
    width,
    /** Sets the width (clamped); one back at the default is kept as none. `store` writes it (a drag stores only on release). */
    set: (px: number, store: boolean) => { const w = clampWidth(spec, px); put(w === spec.usual ? null : w, store); },
    /** Stores what a drag left. */
    commit: () => saveWidth(spec, latest.current),
    /** Back to the default. */
    reset: () => put(null, true),
  };
}
export type PanelWidth = ReturnType<typeof usePanelWidth>;
