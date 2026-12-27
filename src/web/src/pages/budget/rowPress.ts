import type { KeyboardEvent, MouseEvent } from 'react';

/** Chooses a category or, when it is the chosen one, clears it so the panel is about the whole budget again (SPEC 4.46). */
export type OnPress = (id: string, secondClick?: boolean) => void;

/** What a press on a category makes the chosen one. The second click of a double click never undoes what the first did. */
export const afterPress = (chosen: string | null, id: string, secondClick: boolean): string | null =>
  (secondClick ? (chosen === null ? null : id) : chosen === id ? null : id);

/** A List or Runway row's click and keys: Enter as a click, Escape clears the chosen row; any other key is the row menu's. */
export function rowPress(id: string, selected: boolean, onPress: OnPress, menuKey: (e: KeyboardEvent<HTMLElement>) => void) {
  return {
    onClick: (e: MouseEvent<HTMLElement>) => onPress(id, e.detail > 1),
    onKeyDown: (e: KeyboardEvent<HTMLElement>) => {
      const own = e.target === e.currentTarget;
      if (own && e.key === 'Enter') { if (!e.repeat) onPress(id); }
      else if (own && e.key === 'Escape' && selected) { e.preventDefault(); if (!e.repeat) onPress(id); }
      else menuKey(e);
    },
  };
}
