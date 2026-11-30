import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';

// The whole app against the invented server, fresh for each test.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

function open(url: string) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[url]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}
const todoBanner = async () => {
  const el = await waitFor(() => {
    const found = document.querySelector('.todo');
    if (!found) throw new Error('no to-do banner yet');
    return found as HTMLElement;
  });
  return el;
};
const registerRows = () => [...document.querySelectorAll('table tbody tr')].map((r) => r.textContent ?? '');

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });

/**
 * A transfer from a cash account to a loan with no category. The server refuses that shape from hand entry; it arrives
 * only from an import, as a row brought across with no category, so the invented server is seeded with it that way.
 */
const withImportedLoanTransfer = () => {
  server.api = createFixtureApi({
    signedIn: true,
    importedTransfers: [{ budgetId: FIXTURE_BUDGET_ID, accountId: 'bills', transferAccountId: 'mortgage', date: '2026-12-10', amountCents: -40000 }],
  });
};
afterEach(() => { cleanup(); localStorage.clear(); });

describe('the register\'s to-do banner and filter', () => {
  it('count and show a transfer with a loan that the server says needs a category, on the cash side', async () => {
    withImportedLoanTransfer();
    open(`/b/${FIXTURE_BUDGET_ID}/accounts/bills`);

    const todo = await todoBanner();
    expect(todo.textContent).toContain('1 to categorise');
    expect(todo.textContent).not.toContain('to approve');
    fireEvent.click(within(todo).getByRole('button', { name: 'Show only these' }));
    await waitFor(() => expect(registerRows().filter((r) => r.includes('Transfer to Home loan'))).toHaveLength(1));
    expect(registerRows().some((r) => r.includes('Starting balance'))).toBe(false);
  });

  it('count the same transfer on the loan side, matching the side panel dot', async () => {
    withImportedLoanTransfer();
    open(`/b/${FIXTURE_BUDGET_ID}/accounts/mortgage`);

    expect((await todoBanner()).textContent).toContain('1 to categorise');
    expect(await screen.findByRole('link', { name: 'Home loan', description: '1 transaction to approve or categorise' })).toBeTruthy();
  });
});
