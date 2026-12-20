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
 * Unallocated while that holds enough to cover it; any other is where the money comes from.
 */
export function startOfMove(data: BudgetMonth, c: BudgetCategory): { from: Side | null; to: Side | null; cents: number } {
  const cents = Math.max(0, -c.figures.availableCents);
  if (c.figures.status === 'covered' && cents === 0) return { from: { id: c.id }, to: null, cents: 0 };
  return { from: data.unallocatedCents > 0 && data.unallocatedCents >= cents ? UNALLOCATED : null, to: { id: c.id }, cents };
}

/** Whether money goes to a category itself, judged on the budget as sent: with all its line items hidden one only looks it. */
export function holdsMoney(data: BudgetMonth, id: Id): boolean {
  const sent = findCategory(data.groups, id);
  return !!sent && canAllocate(sent);
}

export interface PickGroup { key: string; name: string; rows: BudgetCategory[] }
/** The categories money may go to or come from, under their groups, a category's line items under its own name; `not` is left out, and so
 * are the payment categories when the choice is for `spending`. */
export function pickGroups(data: BudgetMonth, not: Id | null, search: string, spending = false): PickGroup[] {
  const q = search.trim().toLocaleLowerCase();
  const fits = (c: BudgetCategory, above: string) => c.id !== not && (!spending || c.kind === 'normal') && holdsMoney(data, c.id) && (!q || `${above} ${c.name}`.toLocaleLowerCase().includes(q));
  return visibleGroups(data.groups).flatMap((g) => {
    const own = { key: g.id, name: g.name, rows: g.categories.filter((c) => fits(c, '')) };
    const parents = g.categories.filter((c) => c.items.length).map((c) => ({ key: c.id, name: `${g.name}: ${c.name}`, rows: c.items.filter((i) => fits(i, c.name)) }));
    return [own, ...parents];
  }).filter((g) => g.rows.length > 0);
}
