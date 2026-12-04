import { useSyncExternalStore } from 'react';

/**
 * Which categories have a hide on its way, per budget (SPEC 4.6 "Hide", 4.9 "Hiding a category"). One place for the whole
 * page, so the budget page and the Categories window, and a window closed and opened again, all see the same: Hide on a
 * row whose hide is on its way does nothing, and no second hide can be sent for it. An entry is added when the hide is sent
 * and removed when it answers or fails, never by a component going away.
 */
const sending = new Map<string, ReadonlySet<string>>();
const listeners = new Set<() => void>();
const EMPTY: ReadonlySet<string> = new Set();

function set(budgetId: string, next: ReadonlySet<string>) {
  if (next.size) sending.set(budgetId, next); else sending.delete(budgetId);
  for (const l of listeners) l();
}

/** Whether a hide of this category is on its way. */
export function isHideSending(budgetId: string, categoryId: string): boolean {
  return sending.get(budgetId)?.has(categoryId) ?? false;
}

/** Marks a hide as sent; false (and nothing changes) when one for this category is already on its way. */
export function beginHide(budgetId: string, categoryId: string): boolean {
  const now = sending.get(budgetId) ?? EMPTY;
  if (now.has(categoryId)) return false;
  set(budgetId, new Set([...now, categoryId]));
  return true;
}

/** The hide answered or failed. */
export function endHide(budgetId: string, categoryId: string): void {
  const now = sending.get(budgetId);
  if (!now?.has(categoryId)) return;
  const next = new Set(now);
  next.delete(categoryId);
  set(budgetId, next);
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => { listeners.delete(listener); };
}

/** Whether any hide is on its way in any budget (tests check that none is left behind). */
export function anyHideSending(): boolean {
  return sending.size > 0;
}

/** Tests only (`testSetup.ts`): forgets every entry, so nothing one test left behind reaches the next. */
export function resetHidesSending(): void {
  if (!sending.size) return;
  sending.clear();
  for (const l of listeners) l();
}

/** The categories of a budget with a hide on its way, for drawing (busy buttons). */
export function useHidesSending(budgetId: string | null | undefined): ReadonlySet<string> {
  return useSyncExternalStore(subscribe, () => (budgetId ? sending.get(budgetId) ?? EMPTY : EMPTY));
}
