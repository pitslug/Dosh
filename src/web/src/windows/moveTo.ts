// Move to, in the Categories window (owner, 2 December 2026; mockups/assets/windows.js, moveChoices).
import type { CategoryGroup, UpdateCategoryRequest } from '../api/types';

/** A place a category or line item can be moved to: a group (it becomes a category there) or a category (a line item under it). */
export interface Destination {
  kind: 'group' | 'category';
  groupId: string;
  /** The category it would go under; null for a group. */
  categoryId: string | null;
  /** "Group", or "Group: Category". */
  label: string;
  /** Where it is now: shown, marked, and not choosable. */
  here: boolean;
  hidden: boolean;
}

/**
 * Every group, then each of its categories as "Group: Category", in the budget's order. The category itself and its own
 * line items are left out (only categories, never line items, are destinations); the place it is in now is marked.
 * Nothing else is left out: what may hold line items is the server's to say.
 */
export function destinations(groups: CategoryGroup[], id: string): Destination[] {
  let groupNow: string | null = null, parentNow: string | null = null;
  for (const g of groups) for (const c of g.categories) {
    if (c.id === id) groupNow = g.id;
    if (c.items.some((i) => i.id === id)) parentNow = c.id;
  }
  return groups.flatMap((g) => [
    { kind: 'group' as const, groupId: g.id, categoryId: null, label: g.name, here: g.id === groupNow, hidden: false },
    ...g.categories.filter((c) => c.id !== id).map((c) => ({
      kind: 'category' as const, groupId: g.id, categoryId: c.id, label: `${g.name}: ${c.name}`, here: c.id === parentNow, hidden: c.isHidden,
    })),
  ]);
}

/** The destinations whose label holds the typed text, case ignored. */
export function matching(list: Destination[], q: string): Destination[] {
  const t = q.trim().toLowerCase();
  return t ? list.filter((d) => d.label.toLowerCase().includes(t)) : list;
}

/**
 * The highlight before any arrow is pressed: an exact match of the typed text, then one starting with it, then the first
 * that can be chosen. The place it is now counts as a match, so typing its name shows it highlighted.
 */
export function usualHighlight(list: Destination[], q: string): number {
  const t = q.trim().toLowerCase();
  if (t) {
    const exact = list.findIndex((d) => d.label.toLowerCase() === t);
    if (exact >= 0) return exact;
    const starts = list.findIndex((d) => d.label.toLowerCase().startsWith(t));
    if (starts >= 0) return starts;
  }
  return Math.max(0, list.findIndex((d) => !d.here));
}

/** The PATCH a move sends: a group with no parent, or a category's group and the category as parent. */
export function moveRequest(d: Destination): UpdateCategoryRequest {
  return { groupId: d.groupId, parentId: d.categoryId };
}
