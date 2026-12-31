import { useEffect } from 'react';
import type { BudgetGroup, Id } from '../../api/types';
import { isTextEntry } from '../../register/undo';

/** What takes the keys while it is open: a window, a box, a menu, the month grid, the budget menu. */
const OPEN = '.veil, [aria-modal="true"], [role="dialog"], [role="menu"], .budgetmenu';

const drawn = (id: Id | undefined) => (id === undefined ? null : document.querySelector<HTMLElement>(`[data-cat="${id}"]`));

/**
 * Up and Down with a category chosen choose the one before or after it that the page draws, a line item in its place and a
 * folded group passed over, and take the focus along (owner, 1 January 2027; SPEC 4.46). A chosen one that is not drawn
 * keeps its place in the order. With none that way nothing changes, and the page still does not scroll. With nothing
 * chosen, in a box typed in, in the accounts panel or with anything open over the page, the keys are not the page's.
 */
export function useRowArrows(groups: readonly BudgetGroup[] | undefined, selectedId: Id | null, onSelect: (id: Id) => void) {
  useEffect(() => {
    if (!groups || selectedId === null) return;
    const order = groups.flatMap((g) => g.categories.flatMap((c) => [c.id, ...c.items.map((i) => i.id)]));
    const at = order.indexOf(selectedId);
    if (at < 0) return;
    const onKey = (e: KeyboardEvent) => {
      if ((e.key !== 'ArrowUp' && e.key !== 'ArrowDown') || e.defaultPrevented || e.ctrlKey || e.metaKey || e.altKey || e.shiftKey) return;
      if (isTextEntry(e.target) || (e.target instanceof Element && e.target.closest('.accounts, .budgetpick'))) return;
      if (document.querySelector(OPEN)) return;
      e.preventDefault();
      const step = e.key === 'ArrowDown' ? 1 : -1;
      for (let i = at + step; i >= 0 && i < order.length; i += step) {
        const id = order[i], row = drawn(id);
        if (id === undefined || !row) continue;
        onSelect(id);
        row.focus({ preventScroll: true });
        row.scrollIntoView?.({ block: 'nearest' });
        return;
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [groups, selectedId, onSelect]);
}
