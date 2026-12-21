// Move to, in the Categories window (owner, 2 December 2026; mockups/assets/windows.js, moveChoices).
import type { CategoryGroup, CategoryKind, UpdateCategoryRequest } from '../api/types';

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
 * Whether a category of `kind` may arrive in group `g` from another group (owner, 21 December 2026; the server's
 * `payment_group_payments_only` and `payment_category_stays`): an ordinary one never enters a payment group, and a payment
 * category goes only to its own kind's. Read from the group's `systemKind` as the server sent it.
 */
export function mayEnter(kind: CategoryKind, g: CategoryGroup): boolean {
  const own = kind === 'cardPayment' ? 'cardPayments' : kind === 'loanPayment' ? 'loanPayments' : null;
  return own === null ? g.systemKind === null : g.systemKind === own;
}

/**
 * Every group, then each of its categories as "Group: Category", in the budget's order. The category itself and its own
 * line items are left out (only categories, never line items, are destinations), and so is every other group it may not
 * enter (`mayEnter`) with its categories; the place it is in now is marked. Nothing else is left out: what may hold line
 * items is the server's to say.
 */
export function destinations(groups: CategoryGroup[], id: string): Destination[] {
  // `groupNow`: the group it is a category of (a line item has none); `inGroup`: the group it is in either way.
  let groupNow: string | null = null, parentNow: string | null = null, inGroup: string | null = null, kind: CategoryKind = 'normal';
  for (const g of groups) for (const c of g.categories) {
    if (c.id === id) { groupNow = inGroup = g.id; kind = c.kind; }
    const item = c.items.find((i) => i.id === id);
    if (item) { inGroup = g.id; parentNow = c.id; kind = item.kind; }
  }
  return groups.filter((g) => g.id === inGroup || mayEnter(kind, g)).flatMap((g) => [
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
