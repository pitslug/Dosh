import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import type { BudgetCategory } from '../../api/types';
import { FIXTURE_BUDGET_ID } from '../../api/fixtures';
import { ToastProvider } from '../../ui/Toast';

// The need window against the invented fixtures.
const holder = vi.hoisted(() => ({ api: null as Api | null }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const { createFixtureApi } = await import('../../api/fixtures');
  const api = createFixtureApi({ signedIn: true });
  holder.api = api;
  return { ...real, api };
});

const { NeedDialog } = await import('./NeedDialog');

function must<T>(v: T | null | undefined): T {
  if (v === null || v === undefined) throw new Error('missing');
  return v;
}
const home = () => must(holder.api).forBudget(FIXTURE_BUDGET_ID);

async function category(id: string): Promise<BudgetCategory> {
  const month = await home().getBudget('2026-12', 'month', 'now');
  return must(month.groups.flatMap((g) => g.categories).find((c) => c.id === id));
}

function open(c: BudgetCategory, onClose = () => {}) {
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <ToastProvider>
        <NeedDialog budgetId={FIXTURE_BUDGET_ID} category={c} onClose={onClose} />
      </ToastProvider>
    </QueryClientProvider>,
  );
}

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

describe('the need window', () => {
  it('offers an amount each fortnight between the week and the month', async () => {
    open(await category('household'));
    const kind = screen.getByLabelText<HTMLSelectElement>('Needed');
    expect(Array.from(kind.options).map((o) => o.textContent)).toEqual(
      ['Nothing', 'An amount each week', 'An amount each fortnight', 'An amount each month', 'An amount by a date']);
  });

  it('labels the amount a fortnight, explains it, and sends kind fortnightly', async () => {
    const setNeed = vi.spyOn(home(), 'setNeed');
    const closed = vi.fn();
    open(await category('household'), closed);
    fireEvent.change(screen.getByLabelText('Needed'), { target: { value: 'fortnightly' } });
    expect(screen.getByText('Each month needs half this amount for every week the month holds, counted by the weekday in Settings.')).toBeTruthy();
    fireEvent.change(screen.getByLabelText('Amount a fortnight'), { target: { value: '400' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(setNeed).toHaveBeenCalledWith('household', { kind: 'fortnightly', amountCents: 40000, mode: 'topUp' });
  });

  it('opens a stored fortnightly need on its own kind and amount', async () => {
    await home().setNeed('household', { kind: 'fortnightly', amountCents: 12345, mode: 'setAside' });
    open(await category('household'));
    expect(screen.getByLabelText<HTMLSelectElement>('Needed').value).toBe('fortnightly');
    expect(screen.getByLabelText<HTMLInputElement>('Amount a fortnight').value).toBe('123.45');
  });
});
