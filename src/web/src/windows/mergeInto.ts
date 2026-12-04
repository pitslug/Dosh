// Merge into…, in the Categories window (owner, 4 December 2026; mockups/assets/windows.js, mergeChoices).
import type { CategoryGroup } from '../api/types';
import { fullCategoryName } from '../register/lists';

/** A category a category can be merged into: one that takes money (no line items), by its full name. */
export interface MergeTarget { id: string; label: string; hidden: boolean }

/**
 * Every category that takes money (a category with no line items, or a line item), by its full name, in the budget's order;
 * the category itself is left out. A hidden one is marked; why it cannot be chosen is the server's to say.
 */
export function mergeTargets(groups: CategoryGroup[], id: string): MergeTarget[] {
  return groups.flatMap((g) => g.categories.flatMap((c) => (c.items.length
    ? c.items.filter((i) => i.id !== id).map((i) => ({ id: i.id, label: fullCategoryName(g.name, i.name, c.name, i.kind), hidden: c.isHidden || i.isHidden }))
    : c.id === id ? [] : [{ id: c.id, label: fullCategoryName(g.name, c.name, undefined, c.kind), hidden: c.isHidden }])));
}

/** The targets whose label holds the typed text, case ignored. */
export function matchingTargets(list: MergeTarget[], q: string): MergeTarget[] {
  const t = q.trim().toLowerCase();
  return t ? list.filter((d) => d.label.toLowerCase().includes(t)) : list;
}

/** The highlight before any arrow is pressed: an exact match of the typed text, then one starting with it, then the first. */
export function usualTarget(list: MergeTarget[], q: string): number {
  const t = q.trim().toLowerCase();
  if (t) {
    const exact = list.findIndex((d) => d.label.toLowerCase() === t);
    if (exact >= 0) return exact;
    const starts = list.findIndex((d) => d.label.toLowerCase().startsWith(t));
    if (starts >= 0) return starts;
  }
  return 0;
}