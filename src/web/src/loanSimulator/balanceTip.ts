import type { IsoDate, SimulationResult } from '../api/types';
import { pointAt } from './pointAt';
import { monthText, wholeMoney } from './words';

/**
 * The balance chart's tip at a date under the pointer: the server's figures at one point, titled with that point's date.
 * While your strategy runs it is the strategy's point, with minimum only read on that date. After the strategy has ended it
 * is minimum only's point, and the strategy says it has ended: none of its last figures (offset, interest so far) are shown
 * under a later date they do not belong to.
 */
export function balanceTip({ series, tiles }: Pick<SimulationResult, 'series' | 'tiles'>, iso: IsoDate): { date: IsoDate; rows: [string, string][] } | null {
  const last = series.strategy.at(-1);
  const b = pointAt(series.minimum, iso);
  // Past both lines' ends (minimum only ending first, as debt recycling can make it), the later end: the strategy's.
  if (last && (last.date >= iso || !b || b.date <= last.date)) {
    const s = pointAt(series.strategy, iso);
    if (!s) return null;
    // Minimum only's figure only from a point of its own on that date (a lump sum or redraw dates a strategy point between
    // its repayments); otherwise its row is left out, never filled in from another date.
    const m = pointAt(series.minimum, s.date);
    const minEnd = series.minimum.at(-1);
    const min: [string, string][] = m?.date === s.date ? [['Minimum only', wholeMoney(m.balanceCents)]]
      // Minimum only ended before this date (debt recycling can make it end first): it says so, as the strategy does.
      : minEnd && minEnd.date < s.date ? [['Minimum only', tiles.minimumPaidOff ? `Paid off ${monthText(tiles.minimumPaidOff)}` : 'Ended']] : [];
    return { date: s.date, rows: [...min, ['Your strategy', wholeMoney(s.balanceCents)], ['Offset', wholeMoney(s.offsetCents)],
      ['Net owing', wholeMoney(s.netOwingCents)], ['Interest so far', wholeMoney(s.interestToDateCents)]] };
  }
  if (!b) return null;
  const ended = tiles.cleared && tiles.paidOff ? `Paid off ${monthText(tiles.paidOff)}` : 'Ended';
  return { date: b.date, rows: [['Minimum only', wholeMoney(b.balanceCents)], ['Your strategy', ended]] };
}
