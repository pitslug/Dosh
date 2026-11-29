import { describe, expect, it } from 'vitest';
import { reorderChanges } from './reorder';

const list = (...orders: number[]) => orders.map((sortOrder, i) => ({ id: String.fromCharCode(97 + i), sortOrder }));

describe('reorderChanges', () => {
  it('swaps two neighbours and saves only what changed', () => {
    expect(reorderChanges(list(0, 1, 2), 2, -1)).toEqual([{ id: 'c', sortOrder: 1 }, { id: 'b', sortOrder: 2 }]);
    expect(reorderChanges(list(0, 1, 2), 0, 1)).toEqual([{ id: 'b', sortOrder: 0 }, { id: 'a', sortOrder: 1 }]);
  });
  it('renumbers a list whose sort orders are equal or have gaps, so the move takes effect', () => {
    expect(reorderChanges(list(0, 0, 0), 1, -1)).toEqual([{ id: 'a', sortOrder: 1 }, { id: 'c', sortOrder: 2 }]);
    expect(reorderChanges(list(1, 5, 9), 0, 1)).toEqual([{ id: 'b', sortOrder: 0 }, { id: 'c', sortOrder: 2 }]);
  });
  it('does nothing past either end', () => {
    expect(reorderChanges(list(0, 1), 0, -1)).toEqual([]);
    expect(reorderChanges(list(0, 1), 1, 1)).toEqual([]);
  });
});
