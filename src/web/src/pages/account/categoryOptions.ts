import type { CategoryGroup } from '../../api/types';
import { L } from '../../labels';
import { UNALLOCATED_OPTION } from './useRegisterActions';

export interface CategoryOption { value: string; label: string; unallocated?: boolean }

/** What a transaction can be given: Unallocated (income) or any leaf category, in display order. */
export function categoryOptions(groups: CategoryGroup[]): CategoryOption[] {
  const leaves = groups.flatMap((g) => g.categories.flatMap((c) => (c.items.length ? c.items : [c]))).filter((c) => !c.isHidden);
  return [{ value: UNALLOCATED_OPTION, label: L.unallocated, unallocated: true }, ...leaves.map((c) => ({ value: c.id, label: c.name }))];
}
