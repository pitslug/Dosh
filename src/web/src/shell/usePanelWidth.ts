import { useRef, useState } from 'react';
import { clampPanel, loadPanelWidth, PANEL_DEFAULT, savePanelWidth } from './panelWidth';

/**
 * The accounts panel's width: live while the handle moves, stored when it is let go. `width` is null while it is the
 * default, so nothing differs from the stylesheet and nothing is kept.
 */
export function usePanelWidth() {
  const [width, setWidth] = useState<number | null>(() => loadPanelWidth());
  const latest = useRef(width);
  const put = (next: number | null, store: boolean) => {
    latest.current = next;
    setWidth(next);
    if (store) savePanelWidth(next);
  };
  return {
    width,
    /** Sets the width (clamped); one back at the default is kept as none. `store` writes it (a drag stores only on release). */
    set: (px: number, store: boolean) => { const w = clampPanel(px); put(w === PANEL_DEFAULT ? null : w, store); },
    /** Stores what a drag left. */
    commit: () => savePanelWidth(latest.current),
    /** Back to the default. */
    reset: () => put(null, true),
  };
}
export type PanelWidth = ReturnType<typeof usePanelWidth>;
