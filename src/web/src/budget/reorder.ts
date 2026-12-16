/**
 * Moving one item up or down a list (SPEC 4.32): the whole list's ids in the new order, the item at `index` moved one place,
 * for the one write that saves an order (`PUT /accounts/order`, `/category-groups/order`, `/categories/order`). Null when it
 * cannot move (past either end).
 */
export function movedOrder(list: readonly { id: string }[], index: number, direction: -1 | 1): string[] | null {
  const target = index + direction;
  if (index < 0 || index >= list.length || target < 0 || target >= list.length) return null;
  const ids = list.map((x) => x.id);
  const [moved] = ids.splice(index, 1);
  if (moved === undefined) return null;
  ids.splice(target, 0, moved);
  return ids;
}
