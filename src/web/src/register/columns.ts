// The register's resizable columns (owner, 1 December 2026): display only, remembered per browser and per budget.
import { registerColumnsKey } from '../budgets/paths';

export type ColumnId = 'date' | 'account' | 'payee' | 'category' | 'out' | 'in' | 'run';

/** Which register a table is: an account's, or All accounts (an Account column after Date, no running total). */
export type RegisterLayout = 'account' | 'all';

/**
 * The columns with a handle, in header order, and the registers that draw each (`in`). Note has none: it takes whatever
 * the others leave. `floor` is the narrowest a column may be, so the edit row always fits (the Date box shows dd/mm/yyyy in
 * 96 px, as the mock-up has it); `fallback` is its usual width, used before it has been measured on screen.
 */
const BOTH: readonly RegisterLayout[] = ['account', 'all'];
export const RESIZABLE: readonly { id: ColumnId; in: readonly RegisterLayout[]; label: string; floor: number; fallback: number; usual?: number }[] = [
  { id: 'date', in: BOTH, label: 'Date', floor: 96, fallback: 100, usual: 100 },
  { id: 'account', in: ['all'], label: 'Account', floor: 80, fallback: 116, usual: 116 },
  { id: 'payee', in: BOTH, label: 'Payee', floor: 80, fallback: 240 },
  { id: 'category', in: BOTH, label: 'Category', floor: 80, fallback: 170 },
  { id: 'out', in: BOTH, label: 'Out', floor: 80, fallback: 112, usual: 112 },
  { id: 'in', in: BOTH, label: 'In', floor: 80, fallback: 112, usual: 112 },
  { id: 'run', in: ['account'], label: 'Running total', floor: 80, fallback: 120, usual: 120 },
];

/** The columns a register draws, so its Reset columns and its "changed" state count only those. */
export const columnsIn = (layout: RegisterLayout): ColumnId[] => RESIZABLE.filter((c) => c.in.includes(layout)).map((c) => c.id);

/** Note's floor: it has no handle and takes what is left, but the table grows (and scrolls) before Note goes below this. */
export const NOTE_FLOOR = 80;
/** The table's least width when nothing is set (the CSS default). */
export const TABLE_MIN = 960;

/** No column is ever wider than this; a stored width past it is not read. */
export const COLUMN_MAX = 640;

/** The link icon's column (SPEC 4.19): a fixed 28 px, never stored or resized. */
const LINK_COLUMN = 28;

export type ColumnWidths = Partial<Record<ColumnId, number>>;

const columnOf = (id: ColumnId) => RESIZABLE.find((c) => c.id === id);

/** A width for the column in whole pixels, never below its floor or above the maximum. */
export function clampColumn(id: ColumnId, px: number): number {
  const floor = columnOf(id)?.floor ?? 0;
  return Math.min(COLUMN_MAX, Math.max(floor, Math.round(px)));
}

/**
 * The widths with one column set (clamped); a column set back to its usual fixed width is left out, so nothing differs
 * from the defaults and Reset columns is not offered for it.
 */
export function withWidth(widths: ColumnWidths, id: ColumnId, px: number): ColumnWidths {
  const w = clampColumn(id, px);
  return w === columnOf(id)?.usual ? without(widths, id) : { ...widths, [id]: w };
}

/** The widths with one column back to its default. */
export const without = (widths: ColumnWidths, id: ColumnId): ColumnWidths =>
  Object.fromEntries(Object.entries(widths).filter(([k]) => k !== id)) as ColumnWidths;

/** What a key does on a handle: a step in px, 'floor' for Home, or null for a key the handle leaves alone. */
export function keyStep(key: string, shift: boolean): number | 'floor' | null {
  if (key === 'ArrowRight') return shift ? 32 : 8;
  if (key === 'ArrowLeft') return shift ? -32 : -8;
  if (key === 'Home') return 'floor';
  return null;
}

/**
 * The table's custom properties, read above phone width only: one per stored width, and the table's least width
 * (`--reg-min`), so that with the columns as set Note keeps its floor and the table scrolls sideways instead. Payee
 * left as it was is 22% of the table; a hidden running total takes no width but the state column then takes 152 px.
 */
export function columnStyle(widths: ColumnWidths, showRun = true, layout: RegisterLayout = 'account'): Record<string, string> {
  const style: Record<string, string> = {};
  if (!Object.keys(widths).length) return style;
  if (layout === 'all') return allAccountsStyle(widths);
  let fixed = 40 + LINK_COLUMN + NOTE_FLOOR + (showRun ? 40 : 152);
  for (const c of RESIZABLE) {
    const w = widths[c.id];
    if (c.id === 'account') continue;
    if (w !== undefined) style[`--col-${c.id}`] = `${w}px`;
    if (c.id === 'run' && !showRun) continue;
    if (c.id === 'payee' && w === undefined) continue;
    fixed += w ?? (c.id === 'category' ? NOTE_FLOOR : c.fallback);
  }
  const least = Math.ceil(widths.payee === undefined ? fixed / 0.78 : fixed);
  style['--reg-min'] = `${Math.max(TABLE_MIN, least)}px`;
  return style;
}

/** All accounts' usual widths (mockups/all-accounts.html): Out and In are narrower than the account register's. */
const ALL_USUAL: Partial<Record<ColumnId, number>> = { date: 100, account: 116, out: 104, in: 104 };

/**
 * All accounts' custom properties: as the account register's, with Account and without a running total; the state
 * column is 132 px, and Payee left as it was is 17% of the table (mockups/all-accounts.html).
 */
function allAccountsStyle(widths: ColumnWidths): Record<string, string> {
  const style: Record<string, string> = {};
  let fixed = 40 + LINK_COLUMN + 132 + NOTE_FLOOR;
  for (const c of RESIZABLE) {
    if (c.id === 'run') continue;
    const w = widths[c.id];
    if (w !== undefined) style[`--col-${c.id}`] = `${w}px`;
    if (c.id === 'payee' && w === undefined) continue;
    fixed += w ?? ALL_USUAL[c.id] ?? NOTE_FLOOR;
  }
  style['--reg-min'] = `${Math.max(TABLE_MIN, Math.ceil(widths.payee === undefined ? fixed / 0.82 : fixed))}px`;
  return style;
}

/**
 * Stored widths as read from storage, each kept only when it is a finite number within its column's floor and the
 * maximum (rounded to whole pixels). Anything else, a column unknown here included, is ignored.
 */
export function readColumnWidths(raw: string | null): ColumnWidths {
  let parsed: unknown;
  try { parsed = raw === null ? null : JSON.parse(raw); } catch { return {}; }
  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return {};
  const out: ColumnWidths = {};
  for (const c of RESIZABLE) {
    const v = (parsed as Record<string, unknown>)[c.id];
    if (typeof v === 'number' && Number.isFinite(v) && v >= c.floor && v <= COLUMN_MAX) out[c.id] = Math.round(v);
  }
  return out;
}

export function loadColumnWidths(budgetId: string): ColumnWidths {
  try { return readColumnWidths(localStorage.getItem(registerColumnsKey(budgetId))); } catch { return {}; }
}

/** Stores the widths; none left removes the key. */
export function saveColumnWidths(budgetId: string, widths: ColumnWidths): void {
  try {
    const key = registerColumnsKey(budgetId);
    if (Object.keys(widths).length) localStorage.setItem(key, JSON.stringify(widths));
    else localStorage.removeItem(key);
  } catch { /* private mode */ }
}
