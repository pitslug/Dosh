import { describe, expect, it } from 'vitest';
import { droppedOrder, movedOrder } from './reorder';

const list = (...names: string[]) => names.map((id) => ({ id }));

describe('movedOrder', () => {
  it('gives every id of the list in its new order, the one moved one place', () => {
    expect(movedOrder(list('a', 'b', 'c'), 2, -1)).toEqual(['a', 'c', 'b']);
    expect(movedOrder(list('a', 'b', 'c'), 0, 1)).toEqual(['b', 'a', 'c']);
    expect(movedOrder(list('a', 'b', 'c', 'd'), 1, 1)).toEqual(['a', 'c', 'b', 'd']);
  });
  it('gives nothing past either end, or for an index outside the list', () => {
    expect(movedOrder(list('a', 'b'), 0, -1)).toBeNull();
    expect(movedOrder(list('a', 'b'), 1, 1)).toBeNull();
    expect(movedOrder(list('a'), 0, 1)).toBeNull();
    expect(movedOrder(list('a', 'b'), 5, -1)).toBeNull();
  });
});

describe('droppedOrder', () => {
  it('gives every id of the list in its new order, the one at `index` put before place `at` (the list\'s length: last)', () => {
    expect(droppedOrder(list('a', 'b', 'c', 'd'), 2, 0)).toEqual(['c', 'a', 'b', 'd']);
    expect(droppedOrder(list('a', 'b', 'c', 'd'), 0, 3)).toEqual(['b', 'c', 'a', 'd']);
    expect(droppedOrder(list('a', 'b', 'c', 'd'), 1, 4)).toEqual(['a', 'c', 'd', 'b']);
  });
  it('gives nothing for its own place (before itself or after it), or for an index or place outside the list', () => {
    expect(droppedOrder(list('a', 'b', 'c'), 1, 1)).toBeNull();
    expect(droppedOrder(list('a', 'b', 'c'), 1, 2)).toBeNull();
    expect(droppedOrder(list('a', 'b'), 5, 0)).toBeNull();
    expect(droppedOrder(list('a', 'b'), 0, 3)).toBeNull();
    expect(droppedOrder(list('a', 'b'), 0, -1)).toBeNull();
  });
});
