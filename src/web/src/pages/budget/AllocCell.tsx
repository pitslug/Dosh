import { useRef } from 'react';
import type { BudgetCategory } from '../../api/types';
import { L } from '../../labels';
import { centsToEntry, formatMoney } from '../../money';
import type { Allocate } from './useAllocate';

/**
 * Click the allocated figure and type a sum: "+23.15" adds to it, "-10" takes
 * away, a plain amount replaces it (brief 5.4). Enter or leaving the box saves;
 * Escape cancels.
 * `onOpen` runs as the box opens: the List uses it to select the row, so its panel shows what is being changed.
 */
export function AllocCell({ category, where, allocate, onOpen }: { category: BudgetCategory; where: string; allocate: Allocate; onOpen?: () => void }) {
  const key = `${where}:${category.id}`;
  const done = useRef(false);
  const amount = category.figures.allocatedCents;
  // No write target means another month is loading: the figure is shown but cannot be changed.
  if (!allocate.mayAllocate(category) || !allocate.target) return <>{formatMoney(amount)}</>;

  if (allocate.editing !== key) {
    return (
      <button type="button" className="edit" title="Click, then type +23.15 to add to it"
        aria-label={`${L.allocated} for ${category.name}, ${formatMoney(amount)}. Click to change.`}
        onClick={(e) => { e.stopPropagation(); done.current = false; onOpen?.(); allocate.setEditing(key); }}>
        {formatMoney(amount)}
      </button>
    );
  }
  const finish = (value: string | null) => {
    if (done.current) return;
    done.current = true;
    if (value === null) allocate.setEditing(null);
    else allocate.commit(category, value);
  };
  // The box lies over the figure, which stays in place unseen, so the cell keeps its width and height while typing.
  return (
    <span className="edit alloc-box">
      <span className="alloc-fig" aria-hidden="true">{formatMoney(amount)}</span>
      <input className="alloc" defaultValue={centsToEntry(amount)} inputMode="decimal" autoFocus
        aria-label={`${L.allocated} for ${category.name}. Type +23.15 to add to it.`}
        onFocus={(e) => e.currentTarget.select()}
        onClick={(e) => e.stopPropagation()}
        onKeyDown={(e) => {
          e.stopPropagation();
          if (e.key === 'Enter') finish(e.currentTarget.value);
          else if (e.key === 'Escape') finish(null);
        }}
        onBlur={(e) => finish(e.currentTarget.value)} />
    </span>
  );
}
