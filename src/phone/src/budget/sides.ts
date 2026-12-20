import type { BudgetCategory, BudgetMonth, Id } from '../../../web/src/api/types';
import { canAllocate, findCategory, visibleGroups } from '../../../web/src/budget/logic';

/** One end of a move: a category's id, or null for Unallocated (as the server's own body names it). */
export type Side = { id: Id | null };
export const UNALLOCATED: Side = { id: null };

/** The category a side names on the budget as it stands now, or undefined when it has gone or is hidden. */
export const categoryOf = (data: BudgetMonth, side: Side): BudgetCategory | undefined => (side.id === null ? undefined : findCategory(visibleGroups(data.groups), side.id));
export const sideName = (data: BudgetMonth, side: Side) => (side.id === null ? 'Unallocated' : categoryOf(data, side)?.name);
export const sideCents = (data: BudgetMonth, side: Side) => (side.id === null ? data.unallocatedCents : categoryOf(data, side)?.figures.availableCents ?? 0);

/**
 * Where Move money starts (owner, 20 December 2026): a category that is overspent or short is where the money goes, from
 * Unallocated while it holds any; any other is where it comes from.
 */
export function startOfMove(data: BudgetMonth, c: BudgetCategory): { from: Side | null; to: Side | null; cents: number } {
  const wants = c.figures.status !== 'covered' || c.figures.availableCents < 0;
  return wants ? { from: data.unallocatedCents > 0 ? UNALLOCATED : null, to: { id: c.id }, cents: Math.max(0, -c.figures.availableCents) } : { from: { id: c.id }, to: null, cents: 0 };
}

export interface PickGroup { key: string; name: string; rows: BudgetCategory[] }
/** The categories money may go to or come from, under their groups, a category's line items under its own name; `not` is left out. */
export function pickGroups(data: BudgetMonth, not: Id | null, search: string): PickGroup[] {
  const q = search.trim().toLocaleLowerCase();
  // Whether a category holds line items is judged on the budget as sent: with all of them hidden it only looks like a leaf.
  const leaf = (c: BudgetCategory) => { const sent = findCategory(data.groups, c.id); return !!sent && canAllocate(sent); };
  const fits = (c: BudgetCategory, above: string) => c.id !== not && leaf(c) && (!q || `${above} ${c.name}`.toLocaleLowerCase().includes(q));
  return visibleGroups(data.groups).flatMap((g) => {
    const own = { key: g.id, name: g.name, rows: g.categories.filter((c) => fits(c, '')) };
    const parents = g.categories.filter((c) => c.items.length).map((c) => ({ key: c.id, name: `${g.name}: ${c.name}`, rows: c.items.filter((i) => fits(i, c.name)) }));
    return [own, ...parents];
  }).filter((g) => g.rows.length > 0);
}
