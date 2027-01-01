import { centsToEntry, formatMoney, parseAmountEntry } from '../../web/src/money';

/** The keypad's keys, as they are laid out. */
export const KEYS = ['1', '2', '3', '4', '5', '6', '7', '8', '9', '00', '0', 'erase'] as const;
export type Key = (typeof KEYS)[number];
/** The most that can be typed: nine figures, $9,999,999.99. */
const MOST = 999_999_999;

/** The whole cents typed: read by the website's one parser (money is never a floating point number). */
export const amountOf = (text: string): number => (text ? parseAmountEntry(text, 0) ?? 0 : 0);

/**
 * What is typed after a key. The cents are typed first, so there is no point to type: 1, 2, 5 is $0.01, $0.12, $1.25 (owner, 31
 * December 2026). An amount is always held whole ("1.25"), as one that was filled in is, and nothing is an empty text.
 */
export function pressKey(text: string, key: Key): string {
  const digits = String(amountOf(text)), next = Number(key === 'erase' ? digits.slice(0, -1) : digits + key);
  if (key !== 'erase' && next > MOST) return text;
  return next ? centsToEntry(next) : '';
}

/** What is typed, as it is shown: "$1,234.50". */
export const amountShown = (text: string): string => formatMoney(amountOf(text));

// ---------- a figure that is changed, not only typed ----------

export type Op = '+' | '-';
/**
 * What is typed on a stored figure (an allocation; owner, 1 January 2027). Without an `op` the text takes the figure's place; with
 * one it is added to or taken from `base`, the figure that was on screen when the operator was pressed, whatever is stored since.
 * `before` is what stood there then, null for nothing typed, so that Delete can take the operator back. Nothing typed at all is
 * null, and the figure is the stored one, however often that is read again.
 */
export type Sum = { op: null; text: string } | { op: Op; base: number; text: string; before: Sum | null };

/** The whole cents a sum comes to: below zero too, as on the website. */
export function sumCents(sum: Sum | null, stored: number): number {
  if (!sum) return stored;
  if (!sum.op) return amountOf(sum.text);
  return sum.op === '+' ? sum.base + amountOf(sum.text) : sum.base - amountOf(sum.text);
}

/** What is typed after a key, on the figure `stored`. A key that would take the figure past the most that can be typed does nothing. */
export function pressSum(sum: Sum | null, stored: number, key: Key | Op): Sum | null {
  if (key === '+' || key === '-') {
    // Nothing typed after the last operator: this one takes its place. Otherwise what is typed is folded in.
    if (sum?.op && !sum.text) return { ...sum, op: key };
    return { op: key, base: sumCents(sum, stored), text: '', before: sum };
  }
  if (!sum) return { op: null, text: pressKey(key === 'erase' && stored > 0 ? centsToEntry(stored) : '', key) };
  if (sum.op && key === 'erase' && !sum.text) return sum.before;
  const next = { ...sum, text: pressKey(sum.text, key) };
  const size = Math.abs(sumCents(next, stored));
  return next.op && key !== 'erase' && size > MOST && size > Math.abs(next.base) ? sum : next;
}

const sumWords = (sum: Sum | null, plus: string, minus: string) => (sum?.op ? `${formatMoney(sum.base)} ${sum.op === '+' ? plus : minus} ${amountShown(sum.text)}` : null);
/** The sum over its result, "$100.00 + $50.00"; null while there is none. */
export const sumShown = (sum: Sum | null) => sumWords(sum, '+', '−');
/** The same for a screen reader, which may leave the signs out. */
export const sumSaid = (sum: Sum | null) => sumWords(sum, 'plus', 'minus');
