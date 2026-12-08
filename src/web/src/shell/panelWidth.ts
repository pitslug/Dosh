// The accounts side panel's width (owner, 8 December 2026): display only, remembered per browser, one width for every budget.
import type { CSSProperties } from 'react';

/** The panel's usual width, the stylesheet's default (`--panel-w` unset). */
export const PANEL_DEFAULT = 264;
/** The narrowest and widest the panel may be; a stored width outside this is not read. */
export const PANEL_MIN = 200;
export const PANEL_MAX = 420;
/** The one storage key: the same width at every budget. Read and written only through this file. */
export const PANEL_KEY = 'accounts-panel-width';

/** A width in whole pixels, never below the least or above the most. */
export const clampPanel = (px: number): number => Math.min(PANEL_MAX, Math.max(PANEL_MIN, Math.round(px)));

/** A stored width as read: a finite number within the range (whole pixels); anything else is ignored. */
export function readPanelWidth(raw: string | null): number | null {
  let parsed: unknown;
  try { parsed = raw === null ? null : JSON.parse(raw); } catch { return null; }
  return typeof parsed === 'number' && Number.isFinite(parsed) && parsed >= PANEL_MIN && parsed <= PANEL_MAX ? Math.round(parsed) : null;
}

export function loadPanelWidth(): number | null {
  try { return readPanelWidth(localStorage.getItem(PANEL_KEY)); } catch { return null; }
}

/** Stores the width; none (the default) removes the key. */
export function savePanelWidth(width: number | null): void {
  try {
    if (width === null) localStorage.removeItem(PANEL_KEY);
    else localStorage.setItem(PANEL_KEY, JSON.stringify(width));
  } catch { /* private mode */ }
}

/** The width as the layout reads it: one custom property, and none at all while it is the default. */
export const panelStyle = (width: number | null): CSSProperties | undefined =>
  (width === null ? undefined : ({ '--panel-w': `${width}px` } as CSSProperties));
