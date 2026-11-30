import { describe, expect, it } from 'vitest';
import { writeTarget } from './target';
import type { BudgetMonth } from '../api/types';

const november = { budgetId: 'b-trial', month: '2026-11', scale: 'week', mode: 'plan' } as BudgetMonth;

describe('writeTarget', () => {
  it('writes to the budget, month, scale and mode on screen', () => {
    expect(writeTarget(november, false)).toEqual({ budgetId: 'b-trial', month: '2026-11', scale: 'week', mode: 'plan' });
  });
  it('takes the budget from the figures, whatever budget the address names', () => {
    // The page reads the budget in the address; a write goes to the budget whose figures are shown.
    expect(writeTarget({ ...november, budgetId: 'b-home' }, false)?.budgetId).toBe('b-home');
  });
  it('allows no write while the next month is loading behind the one on screen', () => {
    expect(writeTarget(november, true)).toBeNull();
  });
  it('allows no write before anything has loaded', () => {
    expect(writeTarget(undefined, false)).toBeNull();
  });
});
