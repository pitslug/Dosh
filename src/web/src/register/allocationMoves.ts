import type { AllocationMoves } from '../api/types';
import { monthTitle } from '../dates';
import { formatMoney } from '../money';

/**
 * The server's preview of a change of category's allocations in words (owner, 5 December 2026; SPEC 4.4): per past month, what each
 * category gives up and what each takes, "November 2026: $184.20 from Groceries, $184.20 to Eating out." Every figure and its order
 * are the server's; nothing here adds up.
 */
export const movesWords = (moves: AllocationMoves): string => moves.months.map(({ month, changes }) => `${monthTitle(month)}: ${changes
  .map((c) => (c.changeCents < 0 ? `${formatMoney(-c.changeCents)} from ${c.name}` : `${formatMoney(c.changeCents)} to ${c.name}`)).join(', ')}`).join('. ') + '.';
