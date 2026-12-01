import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import { budgetViewKey } from '../../budgets/paths';
import { formatMoney } from '../../money';

// The whole app against the invented server (SPEC 4.6: a hand allocation is never refused for want of money, and
// the Unallocated figure going below zero is the warning).
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); });

const groceriesCell = () => screen.getAllByRole('button', { name: /^Allocated for Groceries, / })[0] as HTMLElement;
const unallocatedBox = () => document.querySelector('.unalloc') as HTMLElement;

describe('an allocation beyond Unallocated on the budget page', () => {
  it('is saved, and Unallocated shows below zero in the short colour', async () => {
    localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify({ scale: 'month', mode: 'now', layout: 'list' }));
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget?month=2026-12`]}>
          <App />
        </MemoryRouter>
      </QueryClientProvider>,
    );
    await screen.findByRole('region', { name: 'Headline figures' });
    await waitFor(() => expect(unallocatedBox().textContent).toContain(formatMoney(34200)));
    expect(unallocatedBox().classList.contains('negv')).toBe(false);

    fireEvent.click(await waitFor(groceriesCell));
    const box = await screen.findByRole('textbox', { name: /^Allocated for Groceries/ });
    fireEvent.change(box, { target: { value: '+500' } });
    fireEvent.keyDown(box, { key: 'Enter' });

    await waitFor(() => expect(unallocatedBox().querySelector('b')?.textContent).toBe(formatMoney(-15800)));
    expect(unallocatedBox().classList.contains('negv')).toBe(true);
    expect(document.getElementById('toast')?.textContent ?? '').not.toMatch(/unallocated/i);
  });
});
