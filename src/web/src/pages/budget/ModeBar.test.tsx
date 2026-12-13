import { afterEach, describe, expect, it } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import type { BudgetMonth } from '../../api/types';
import { ModeBar } from './ModeBar';
import type { BudgetView } from './useBudgetView';

afterEach(cleanup);

describe('the Now mode bar', () => {
  it('shows the week count, with why weeks are counted behind its i', () => {
    const data = { month: '2026-12', weeksInMonth: 4, weekCountWeekday: 'friday', weeksToPay: { weeks: 2, name: 'Alex' } } as unknown as BudgetMonth;
    const view: BudgetView = { mode: 'now', layout: 'list' };
    const { container } = render(<ModeBar data={data} view={view} />);
    expect(container.querySelector('.modebar')?.textContent).toMatch(/^Now: actual figures\. 4 Fridays in December\..* 2 weeks until Alex is paid\.$/);
    const tip = screen.getByRole('button', { name: 'About weeks counted' });
    expect(document.getElementById(tip.getAttribute('aria-controls') ?? '')?.textContent)
      .toBe('Weekly and fortnightly needs count one week of money for each Friday: 4 weeks in December.');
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
