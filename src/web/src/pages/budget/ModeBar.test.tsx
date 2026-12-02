import { afterEach, describe, expect, it } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import type { BudgetMonth } from '../../api/types';
import { ModeBar } from './ModeBar';
import type { BudgetView } from './useBudgetView';

afterEach(cleanup);

describe('the Now mode bar', () => {
  it('says weekly and fortnightly categories follow the week count', () => {
    const data = { month: '2026-12', weeksInMonth: 4, weekCountWeekday: 'friday', weeksToPay: null } as unknown as BudgetMonth;
    const view = { scale: 'month', mode: 'now' } as unknown as BudgetView;
    render(<ModeBar data={data} view={view} />);
    expect(screen.getByText(/December has 4 Fridays, so weekly and fortnightly categories need 4 weeks of money\./)).toBeTruthy();
  });
});
