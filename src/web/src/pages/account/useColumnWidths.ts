import { useRef, useState } from 'react';
import { columnsIn, loadColumnWidths, saveColumnWidths, type ColumnId, type ColumnWidths, type RegisterLayout, withWidth, without } from '../../register/columns';

/**
 * The register's column widths for a budget, one set shared by the account register and All accounts: live while a
 * handle moves, stored when it is let go. `layout` is the register on screen: Reset columns and `changed` cover only the
 * columns it draws, so neither register resets or counts a column it does not show.
 */
export function useColumnWidths(budgetId: string, layout: RegisterLayout = 'account') {
  const mine = columnsIn(layout);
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
      put(id ? without(latest.current, id) : mine.reduce(without, latest.current), true);
    },
    changed: mine.some((id) => widths[id] !== undefined),
  };
}
