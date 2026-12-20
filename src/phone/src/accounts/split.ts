import type { AllAccountsRow, Cents, Id } from '../../../web/src/api/types';
import { centsToEntry } from '../../../web/src/money';
import { amountOf } from '../amount';

/**
 * One category's part of a split (docs/SPEC.md 4.41). `text` is what was typed for it, or null for the line that takes what the
 * others leave, which is the first until a person types its own. `stored` is the name the server gave a stored line's category,
 * for one that is hidden now. Its note is the website's; here it is only kept.
 */
export interface Line { key: number; id: Id | null; text: string | null; memo: string; stored?: string | null }

let keys = 0;
export const newLine = (id: Id | null = null, text: string | null = ''): Line => ({ key: ++keys, id, text, memo: '' });
/** What a split starts as: the category the transaction has, or none, with everything, and one more to choose. */
export const startSplit = (id: Id | null): Line[] => [newLine(id, null), newLine()];

/** A line's amount, never signed: money goes the way the whole transaction does. */
export function lineCents(lines: Line[], at: number, total: Cents): Cents {
  const line = lines[at]!;
  return line.text !== null ? amountOf(line.text) : total - lines.reduce((sum, l, i) => (i === at || l.text === null ? sum : sum + amountOf(l.text)), 0);
}
/** What is left to split: below zero when the lines come to more than the whole. Nothing is, while a line takes the rest. */
export const leftOf = (lines: Line[], total: Cents): Cents => total - lines.reduce((sum, _, i) => sum + lineCents(lines, i, total), 0);
/** How far the typed lines alone go past the whole, or 0: the line that takes the rest has then nothing to take. */
export const overOf = (lines: Line[], total: Cents): Cents => Math.max(0, lines.reduce((sum, l) => sum + (l.text === null ? 0 : amountOf(l.text)), 0) - total);
/** Whether the lines can be saved: two or more, each with a category `named` can show and some money, adding up to the whole. */
export const splitFits = (lines: Line[], total: Cents, named: (line: Line) => unknown): boolean =>
  lines.length > 1 && leftOf(lines, total) === 0 && lines.every((l, i) => !!l.id && !!named(l) && lineCents(lines, i, total) > 0);

/** Takes a line away. With no line left to take the rest, the first one does, so the split still adds up. */
export function without(lines: Line[], at: number): Line[] {
  const left = lines.filter((_, i) => i !== at);
  return left.some((l) => l.text === null) ? left : left.map((l, i) => (i === 0 ? { ...l, text: null } : l));
}

export const linesOf = (t: AllAccountsRow): Line[] | null =>
  t.splits.length ? t.splits.map((l) => ({ ...newLine(l.categoryId, centsToEntry(Math.abs(l.amountCents))), memo: l.memo, stored: l.categoryName })) : null;
/**
 * Whether this screen can show a stored split as it is: every line has a category and goes the way the whole does. One that mixes
 * money in and out, or is reconciled, is shown and changed on the website. A transaction that is not split is no concern of this.
 */
export const splitShows = (t: AllAccountsRow): boolean =>
  !t.splits.length || (t.state !== 'reconciled' && t.splits.every((l) => !!l.categoryId && l.amountCents !== 0 && l.amountCents > 0 === t.amountCents > 0));
