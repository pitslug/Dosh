import { describe, expect, it } from 'vitest';
import { anyReturnSending, beginReturn, endReturn, isReturnSending } from './hideSending';

// The one list of Returns on their way, per budget (SPEC 4.9). The two tests run in order: the first leaves an entry
// behind, and the shared test setup clears it before the second.
describe('Returns on their way', () => {
  it('are kept per budget: a second Return for the same category is refused until the first answers', () => {
    expect(beginReturn('b1', 'fuel')).toBe(true);
    expect(beginReturn('b1', 'fuel')).toBe(false);
    expect(isReturnSending('b2', 'fuel')).toBe(false);
    expect(beginReturn('b1', 'groceries')).toBe(true);
    endReturn('b1', 'groceries');
    expect(isReturnSending('b1', 'groceries')).toBe(false);
    // Fuel's entry is left for the next test.
    expect(anyReturnSending()).toBe(true);
  });

  it('are all forgotten between tests by the shared test setup', () => {
    expect(anyReturnSending()).toBe(false);
    expect(isReturnSending('b1', 'fuel')).toBe(false);
  });
});
