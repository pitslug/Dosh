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
