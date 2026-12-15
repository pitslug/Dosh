import { afterEach, describe, expect, it } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import type { BudgetMonth } from '../../api/types';
import { ModeBar } from './ModeBar';
import type { BudgetView } from './useBudgetView';

afterEach(cleanup);

describe('the mode band in Now', () => {
  it('is not drawn: Now has no band (SPEC 4.30), its weeks counted sit beside the month', () => {
    const data = { month: '2026-12', weeksInMonth: 4, weekCountWeekday: 'friday', weeksToPay: { weeks: 2, name: 'Alex' } } as unknown as BudgetMonth;
    const view: BudgetView = { mode: 'now', layout: 'list' };
    const { container } = render(<ModeBar data={data} view={view} />);
    expect(container.querySelector('.modebar')).toBeNull();
    expect(container.textContent).toBe('');
  });
});

describe('the Plan mode bar', () => {
  it('keeps the figures in view and says what Plan means behind its i', () => {
    const data = { month: '2026-12', planPayCents: 500000, planCostsCents: 420000 } as unknown as BudgetMonth;
    const view: BudgetView = { mode: 'plan', layout: 'list' };
    const { container } = render(<ModeBar data={data} view={view} />);
    expect(container.querySelector('.modebar')?.textContent).toContain('Pay $5,000, costs $4,200, left over $800 a month.');
    const tip = screen.getByRole('button', { name: 'About Plan' });
    expect(document.getElementById(tip.getAttribute('aria-controls') ?? '')?.textContent).toBe('A year of pay and costs, averaged to a month.');
  });
});
