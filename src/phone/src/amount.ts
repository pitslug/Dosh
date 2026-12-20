import { parseAmountEntry } from '../../web/src/money';

/** The keypad's keys, as they are laid out. */
export const KEYS = ['1', '2', '3', '4', '5', '6', '7', '8', '9', '.', '0', 'erase'] as const;
export type Key = (typeof KEYS)[number];

/** What is typed after a key: at most two figures after the point and seven before it, and no noughts in front. */
export function pressKey(text: string, key: Key): string {
  if (key === 'erase') return text.slice(0, -1);
  if (key === '.') return text.includes('.') ? text : `${text || '0'}.`;
  const [whole = '', part] = text.split('.');
  if (part !== undefined) return part.length >= 2 ? text : text + key;
  return whole === '0' ? key : whole.length >= 7 ? text : text + key;
}

/** The whole cents typed: read by the website's one parser (money is never a floating point number). */
export const amountOf = (text: string): number => (text ? parseAmountEntry(text.replace(/\.$/, ''), 0) ?? 0 : 0);

/** What is typed, as it is shown: "$1,234.5". */
export function amountShown(text: string): string {
  const [whole = '', part] = text.split('.');
  return `$${(whole || '0').replace(/\B(?=(\d{3})+$)/g, ',')}${part === undefined ? '' : `.${part}`}`;
}
