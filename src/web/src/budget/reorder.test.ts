import { describe, expect, it } from 'vitest';
import { movedOrder } from './reorder';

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
