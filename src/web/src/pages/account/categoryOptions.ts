import type { CategoryGroup, CategoryItem } from '../../api/types';
import { L } from '../../labels';
import { fullCategoryName } from '../../register/lists';
import { UNALLOCATED_OPTION } from './useRegisterActions';

/**
 * `label` is the category's full name ("Group: Category", "Group: Category: Line item"; a payment category its own name),
 * as the register shows it everywhere (owner, 1 December 2026). `group` is its group's name.
 */
export interface CategoryOption { value: string; label: string; unallocated?: boolean; group?: string }

/** What a transaction can be given: Unallocated (income) or any leaf category, in display order. */
export function categoryOptions(groups: CategoryGroup[]): CategoryOption[] {
  const leaves = groups.flatMap((g) => g.categories.flatMap((c): { c: CategoryItem; parent?: string; group: string }[] =>
    (c.items.length ? c.items.map((i) => ({ c: i, parent: c.name, group: g.name })) : [{ c, group: g.name }])))
    .filter(({ c }) => !c.isHidden);
  return [
    { value: UNALLOCATED_OPTION, label: L.unallocated, unallocated: true },
    ...leaves.map(({ c, parent, group }) => ({ value: c.id, label: fullCategoryName(group, c.name, parent, c.kind), group })),
  ];
}
