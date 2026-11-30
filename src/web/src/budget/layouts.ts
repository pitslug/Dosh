// Pure logic behind the Board and Runway layouts (brief 9.2). Every figure and
// date is the server's; this only picks, orders and classes what it sent.
import type { Cents, ComingUpEntry, Figures, IsoDate, Runway } from '../api/types';
import { L, overdueText, payFlagText } from '../labels';

export type LayoutId = 'list' | 'runway' | 'board';
export type RunwayPeriod = Runway['periods'][number];
export type RunwayCell = Runway['rows'][number]['cells'][number];

/** A phone always shows the Board (brief 9.2); a wider screen shows the layout chosen. */
export const effectiveLayout = (chosen: LayoutId, phone: boolean): LayoutId => (phone ? 'board' : chosen);

export interface ComingEvent { key: string; date: IsoDate; title: string; amountCents: Cents; kind: 'in' | 'out' }

/**
 * The Board's strip of pays and bills coming up: exactly the server's list, in its order. The server picks the
 * window and every occurrence in it; this only words each entry.
 */
export const comingEvents = (list: ComingUpEntry[]): ComingEvent[] => list.map((e) => ({
  key: `${e.kind}:${e.scheduledItemId}:${e.date}${e.overdueCount ? ':overdue' : ''}`,
  date: e.date,
  title: e.kind === 'pay' ? `${L.pay}, ${e.name}` : e.overdueCount ? overdueText(e.name, e.overdueCount) : e.name,
  amountCents: e.amountCents,
  kind: e.kind === 'pay' ? 'in' : 'out',
}));

/** A runway column's pay flag, naming the pays the server says land in it; empty when none do. */
export const payFlag = (period: RunwayPeriod): string => (period.pays.length ? payFlagText(period.pays.map((p) => p.name)) : '');

/** How full a tile's meter is: the month's allocation against the month's Needed, in whole percent from 0 to 100. */
export function meterPercent(f: Figures): number {
  const need = f.monthNeededCents;
  if (need <= 0) return 100;
  const n = Math.max(0, f.allocatedCents) * 100;
  let q = Math.floor(n / need);
  if ((n % need) * 2 >= need) q += 1;
  return Math.min(100, q);
}

/** The index of the runway period that holds `date` (start and end both included), or -1. */
export const periodHolding = (periods: RunwayPeriod[], date: IsoDate): number =>
  periods.findIndex((p) => p.start <= date && date <= p.end);

/**
 * A runway cell's classes, as the mock-up draws them: `full` when the category's money covers it, `due` when a bill
 * falls in it, and an uncovered bill is a `gap` if its period starts by the funded-ahead line, otherwise `later`.
 */
export function runwayCellClass(cell: RunwayCell, period: RunwayPeriod, fundedUntil: IsoDate): string {
  let cls = 'cell';
  if (cell.funded) cls += ' full';
  if (cell.hasBill) cls += ' due';
  if (cell.hasBill && !cell.funded) cls += period.start <= fundedUntil ? ' gap' : ' later';
  return cls;
}
