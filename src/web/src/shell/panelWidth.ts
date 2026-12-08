// The side panels' widths (owner, 8 December 2026): display only, remembered per browser, one width for every budget. Two panels
// have one: the accounts panel (handle on its right edge) and the budget page's category panel (handle on its left edge).
import type { CSSProperties } from 'react';

/** One resizable panel: its custom property, its one storage key, and its range and default width in px. */
export interface WidthSpec { readonly prop: string; readonly key: string; readonly min: number; readonly usual: number; readonly max: number }

/** The accounts panel: 264 px by default (the stylesheet's `var(--panel-w, 264px)`), 200 to 420. */
export const ACCOUNTS_PANEL: WidthSpec = { prop: '--panel-w', key: 'accounts-panel-width', min: 200, usual: 264, max: 420 };
/** The category panel beside the budget table: 320 px by default (`var(--detail-w, 320px)`), 260 to 520 so its funding boxes and sentences still fit. */
export const DETAIL_PANEL: WidthSpec = { prop: '--detail-w', key: 'detail-panel-width', min: 260, usual: 320, max: 520 };

/** A width in whole pixels, never below the least or above the most. */
export const clampWidth = (spec: WidthSpec, px: number): number => Math.min(spec.max, Math.max(spec.min, Math.round(px)));

/** A stored width as read: a finite number within the panel's range (whole pixels); anything else is ignored. */
export function readWidth(spec: WidthSpec, raw: string | null): number | null {
  let parsed: unknown;
  try { parsed = raw === null ? null : JSON.parse(raw); } catch { return null; }
  return typeof parsed === 'number' && Number.isFinite(parsed) && parsed >= spec.min && parsed <= spec.max ? Math.round(parsed) : null;
}

export function loadWidth(spec: WidthSpec): number | null {
  try { return readWidth(spec, localStorage.getItem(spec.key)); } catch { return null; }
}

/** Stores the width; none (the default) removes the key. */
export function saveWidth(spec: WidthSpec, width: number | null): void {
  try {
    if (width === null) localStorage.removeItem(spec.key);
    else localStorage.setItem(spec.key, JSON.stringify(width));
  } catch { /* private mode */ }
}

/** The width as the layout reads it: one custom property, and none at all while it is the default. */
export const widthStyle = (spec: WidthSpec, width: number | null): CSSProperties | undefined =>
  (width === null ? undefined : ({ [spec.prop]: `${width}px` } as CSSProperties));

// The accounts panel's own names, as first written.
export const PANEL_DEFAULT = ACCOUNTS_PANEL.usual;
export const PANEL_MIN = ACCOUNTS_PANEL.min;
export const PANEL_MAX = ACCOUNTS_PANEL.max;
export const PANEL_KEY = ACCOUNTS_PANEL.key;
export const clampPanel = (px: number): number => clampWidth(ACCOUNTS_PANEL, px);
export const readPanelWidth = (raw: string | null): number | null => readWidth(ACCOUNTS_PANEL, raw);
export const loadPanelWidth = (): number | null => loadWidth(ACCOUNTS_PANEL);
export const savePanelWidth = (width: number | null): void => saveWidth(ACCOUNTS_PANEL, width);
export const panelStyle = (width: number | null): CSSProperties | undefined => widthStyle(ACCOUNTS_PANEL, width);
