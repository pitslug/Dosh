import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import { budgetViewKey } from '../../budgets/paths';

// The whole app against the invented server (owner, 2 December 2026: Fund shortfall in the category panel).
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

function open(month = '2026-12') {
  localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify({ scale: 'month', mode: 'now', layout: 'list' }));
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget?month=${month}`]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}
async function select(name: string) {
  const cell = await screen.findByText(name, { selector: 'td.name, td.name > button.nm' }).then((e) => e.closest('td') as HTMLElement);
  fireEvent.click(cell);
  return screen.findByRole('complementary', { name: `About ${name}` });
}

describe('Fund shortfall', () => {
  it('sits under the Now and Plan boxes on an overspent category, shows what it adds, and sends the server\'s figure', async () => {
    open();
    const spy = vi.spyOn(home(), 'setAllocation');
    const panel = await select('Eating out');
    const button = await within(panel).findByRole('button', { name: 'Fund shortfall: $45.50' });
    const pair = panel.querySelector('.pair') as HTMLElement;
    expect(pair.compareDocumentPosition(button) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    // The old Fund to Needed button is gone: the Now box is that button now.
    expect(within(panel).queryByRole('button', { name: /Fund to Needed|Funded to Needed/ })).toBeNull();
    fireEvent.click(button);
    // Allocated 320.00 plus the 45.50 overspend: the figure the server gave.
    await waitFor(() => expect(spy).toHaveBeenCalledWith('2026-12', 'eating', 36550, 'month', 'now'));
  });

  it('is absent when it would add nothing', async () => {
    open();
    const panel = await select('Groceries');
    await within(panel).findByRole('button', { name: /^Fund this month/ });
    expect(within(panel).queryByRole('button', { name: /^Fund shortfall/ })).toBeNull();
  });
});
