// Pure logic behind the Board and Runway layouts (brief 9.2). Every figure and
// date is the server's; this only picks, orders and classes what it sent.
import type { BudgetGroup, BudgetPay, Cents, Figures, IsoDate, Runway } from '../api/types';
import { addDays, toIso } from '../dates';
import { L } from '../labels';
import { leaves } from './logic';

export type LayoutId = 'list' | 'runway' | 'board';
export type RunwayPeriod = Runway['periods'][number];
export type RunwayCell = Runway['rows'][number]['cells'][number];

/** A phone always shows the Board (brief 9.2); a wider screen shows the layout chosen. */
export const effectiveLayout = (chosen: LayoutId, phone: boolean): LayoutId => (phone ? 'board' : chosen);

export interface ComingEvent { key: string; date: IsoDate; title: string; amountCents: Cents; kind: 'in' | 'out' }

/**
 * The Board's strip of pays and bills coming up: each pay's next date and each visible bill's next due date, as
 * the server gave them, from today for `days` days, soonest first (a pay before a bill on the same day). The
 * server sends only the next occurrence of each, so an item that falls twice in the window shows once.
 */
export function comingUp(groups: BudgetGroup[], pays: BudgetPay[], today: Date, days = 21): ComingEvent[] {
  const from = toIso(today), until = toIso(addDays(today, days));
  const events: ComingEvent[] = [
    ...pays.flatMap((p) => (p.nextDate ? [{ key: 'pay:' + p.scheduledItemId, date: p.nextDate, title: `${L.pay}, ${p.name}`, amountCents: p.amountCents, kind: 'in' as const }] : [])),
    ...leaves(groups).flatMap((c) => (c.bill?.nextDue ? [{ key: 'bill:' + c.id, date: c.bill.nextDue, title: c.name, amountCents: -c.bill.amountCents, kind: 'out' as const }] : [])),
  ];
  // Array.prototype.sort is stable, so pays stay ahead of bills on the same day.
  return events.filter((e) => e.date >= from && e.date < until).sort((a, b) => a.date.localeCompare(b.date));
}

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
