import { describe, expect, it } from 'vitest';
import { anyHideSending, beginHide, endHide, isHideSending } from './hideSending';

// The one list of hides on their way, per budget (SPEC 4.6, 4.9). The two tests run in order: the first leaves an entry
// behind, and the shared test setup clears it before the second.
describe('hides on their way', () => {
  it('are kept per budget: a second hide of the same category is refused until the first answers', () => {
    expect(beginHide('b1', 'fuel')).toBe(true);
    expect(beginHide('b1', 'fuel')).toBe(false);
    expect(isHideSending('b2', 'fuel')).toBe(false);
    expect(beginHide('b1', 'groceries')).toBe(true);
    endHide('b1', 'groceries');
    expect(isHideSending('b1', 'groceries')).toBe(false);
    // Fuel's entry is left for the next test.
    expect(anyHideSending()).toBe(true);
  });

  it('are all forgotten between tests by the shared test setup', () => {
    expect(anyHideSending()).toBe(false);
    expect(isHideSending('b1', 'fuel')).toBe(false);
  });
});
