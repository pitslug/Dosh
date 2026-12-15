import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import { budgetViewKey } from '../../budgets/paths';

// The budget table is the month only (owner, 3 December 2026): no Week, Fortnight or Year view, and no scale control.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); vi.restoreAllMocks(); });

const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);
const KEY = budgetViewKey(FIXTURE_BUDGET_ID);

function open(stored: Record<string, string>, search = '?month=2026-12') {
  localStorage.setItem(KEY, JSON.stringify(stored));
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget${search}`]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
}
// The layouts and the modes sit in the header's second row (SPEC 4.30).
const headline = () => screen.findByRole('region', { name: 'Month and view' });

describe('the budget page is the month only', () => {
  it('draws no scale control, and keeps Now and Plan and the layouts', async () => {
    open({ mode: 'now', layout: 'list' });
    const head = await headline();
    expect(within(head).queryByRole('group', { name: 'Scale' })).toBeNull();
    for (const name of ['Week', 'Fortnight', 'Month', 'Year']) expect(within(head).queryByRole('button', { name })).toBeNull();
    expect(within(head).getByRole('group', { name: 'Layout' })).toBeTruthy();
    expect(within(head).getByRole('button', { name: 'Plan' })).toBeTruthy();
  });

  it('reads the month whatever scale was stored before, and stores none again', async () => {
    const read = vi.spyOn(home(), 'getBudget');
    open({ scale: 'week', mode: 'now', layout: 'list' });
    const head = await headline();
    await waitFor(() => expect(read).toHaveBeenCalled());
    expect(read.mock.calls.every(([, scale]) => scale === 'month')).toBe(true);
    fireEvent.click(within(head).getByRole('button', { name: 'Plan' }));
    await waitFor(() => expect(JSON.parse(localStorage.getItem(KEY) ?? '{}').mode).toBe('plan'));
    expect('scale' in JSON.parse(localStorage.getItem(KEY) ?? '{}')).toBe(false);
    expect(read.mock.calls.every(([, scale]) => scale === 'month')).toBe(true);
  });

  it('opens an old link carrying a scale as the month view', async () => {
    const read = vi.spyOn(home(), 'getBudget');
    open({ mode: 'now', layout: 'list' }, '?month=2026-12&scale=fortnight');
    await headline();
    expect(await screen.findByText('Groceries', { selector: 'td.name, td.name > button.nm' }).then((e) => e.closest('td') as HTMLElement)).toBeTruthy();
    expect(read.mock.calls.every(([, scale]) => scale === 'month')).toBe(true);
  });

  it('shows the month’s Needed in the Needed column, as a full column', async () => {
    open({ scale: 'year', mode: 'now', layout: 'list' });
    const cell = await screen.findByText('Groceries', { selector: 'td.name, td.name > button.nm' }).then((e) => e.closest('td') as HTMLElement);
    // 400.00 a week in a four-Friday December.
    expect((cell.closest('tr') as HTMLElement).querySelectorAll('td')[1]?.textContent).toBe('$1,600.00');
  });
});
