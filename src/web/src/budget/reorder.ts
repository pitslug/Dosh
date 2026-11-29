/**
 * Moving one item up or down a list ordered by `sortOrder`. The server sorts
 * siblings by sortOrder and then by name, so two equal sortOrders cannot be
 * swapped: the whole list is renumbered 0, 1, 2... in the new order, and only
 * the items whose number changes are returned, to be saved one PATCH each.
 */
export function reorderChanges<T extends { id: string; sortOrder: number }>(list: readonly T[], index: number, direction: -1 | 1): { id: string; sortOrder: number }[] {
  const target = index + direction;
  if (index < 0 || index >= list.length || target < 0 || target >= list.length) return [];
  const order = [...list];
  const [moved] = order.splice(index, 1);
  if (!moved) return [];
  order.splice(target, 0, moved);
  return order.flatMap((item, i) => (item.sortOrder === i ? [] : [{ id: item.id, sortOrder: i }]));
}
