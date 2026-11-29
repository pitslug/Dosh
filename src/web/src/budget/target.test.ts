import { describe, expect, it } from 'vitest';
import { writeTarget } from './target';
import type { BudgetMonth } from '../api/types';

const november = { month: '2026-11', scale: 'week', mode: 'plan' } as BudgetMonth;

describe('writeTarget', () => {
  it('writes to the month, scale and mode on screen', () => {
    expect(writeTarget(november, false)).toEqual({ month: '2026-11', scale: 'week', mode: 'plan' });
  });
  it('allows no write while the next month is loading behind the one on screen', () => {
    expect(writeTarget(november, true)).toBeNull();
  });
  it('allows no write before anything has loaded', () => {
    expect(writeTarget(undefined, false)).toBeNull();
  });
});
