import type { KeyboardEvent } from 'react';

/**
 * A held Enter or Space repeats, and a repeat never presses, opens, advances or sends anything: holding Enter on a figure
 * would otherwise open its box, go to the list and move the whole Available to the first choice. Stopping the key's default
 * also stops the click a button would make of it. A held Space in a box that takes text is typing, and is left alone.
 */
export function holdRepeat(e: KeyboardEvent<HTMLElement>) {
  if (!e.repeat || (e.key !== 'Enter' && e.key !== ' ')) return;
  if (e.key === ' ' && e.target instanceof HTMLInputElement) return;
  e.preventDefault();
  e.stopPropagation();
}
