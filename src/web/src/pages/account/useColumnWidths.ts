import { useRef, useState } from 'react';
import { loadColumnWidths, saveColumnWidths, type ColumnId, type ColumnWidths, withWidth, without } from '../../register/columns';

/** The register's column widths for a budget: live while a handle moves, stored when it is let go. */
export function useColumnWidths(budgetId: string) {
  const [widths, setWidths] = useState<ColumnWidths>(() => loadColumnWidths(budgetId));
  const latest = useRef(widths);
  const put = (next: ColumnWidths, store: boolean) => {
    latest.current = next;
    setWidths(next);
    if (store) saveColumnWidths(budgetId, next);
  };
  return {
    widths,
    /** Sets one column's width, clamped; `store` writes it to storage (a drag stores only on release). */
    set: (id: ColumnId, px: number, store: boolean) => put(withWidth(latest.current, id, px), store),
    /** Stores what a drag left. */
    commit: () => saveColumnWidths(budgetId, latest.current),
    /** Back to the default: one column, or all of them. */
    reset: (id?: ColumnId) => {
      put(id ? without(latest.current, id) : {}, true);
    },
    changed: Object.keys(widths).length > 0,
  };
}
