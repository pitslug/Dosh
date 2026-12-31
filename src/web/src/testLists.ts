import { fireEvent, waitFor } from '@testing-library/react';

/** The open list a box controls (the register's `EntryCombo`), or null while it is closed. */
export const listOfBox = (box: HTMLElement): HTMLElement | null =>
  (box.getAttribute('aria-expanded') === 'true' ? document.getElementById(box.getAttribute('aria-controls') ?? '') : null);

/** The answers the box's open list offers, by their whole words. */
export const answersOf = (box: HTMLElement): string[] =>
  [...(listOfBox(box)?.querySelectorAll('[role="option"]') ?? [])].map((o) => o.getAttribute('data-label') ?? '');

/**
 * Chooses an answer in one of the register's list boxes as a person does: into the box, its words typed, Enter. Waits for the
 * answer to be offered, since rows draw before the categories are read.
 */
export async function chooseFrom(box: HTMLElement, label: string): Promise<void> {
  fireEvent.focus(box);
  fireEvent.change(box, { target: { value: label } });
  await waitFor(() => { if (!answersOf(box).includes(label)) throw new Error(`${label} is not offered: ${answersOf(box).join(', ')}`); });
  fireEvent.keyDown(box, { key: 'Enter' });
}
