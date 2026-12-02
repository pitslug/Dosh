import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';

// A reconciled row's category may change without an unlock (owner, 2 December 2026; SPEC 4.4, ReconciledLock): in the
// account register the edit row opens on a reconciled row with only Category to type in; anything else still asks.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

let updates: unknown[][] = [];
function recording(api: Api): Api {
  return new Proxy(api, {
    get(target, key: string) {
      const value = (target as unknown as Record<string, unknown>)[key];
      if (key !== 'forBudget' || typeof value !== 'function') return value;
      return (budgetId: string) => {
        const scoped = (value as (id: string) => BudgetApi).call(target, budgetId);
        return new Proxy(scoped, {
          get(t, k: string) {
            const fn = (t as unknown as Record<string, unknown>)[k];
            if (k !== 'updateTransaction' || typeof fn !== 'function') return fn;
            return (...args: unknown[]) => { updates.push(args); return (fn as (...a: unknown[]) => unknown).apply(t, args); };
          },
        });
      };
    },
  });
}

function open() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
}

beforeEach(() => { sessionStorage.clear(); updates = []; server.api = recording(createFixtureApi({ signedIn: true })); });
afterEach(() => { cleanup(); localStorage.clear(); });

const grocer = async () => (await screen.findByRole('checkbox', { name: /^Select Harvest Lane Grocer, −\$184\.20/ })).closest('tr') as HTMLTableRowElement;
const clickTwice = (el: HTMLElement) => { fireEvent.click(el); fireEvent.click(el); };

describe('a reconciled row in the account register', () => {
  it('opens on its Category alone from the Category cell, and saves the category without an unlock', async () => {
    open();
    clickTwice((await grocer()).cells[3] as HTMLElement);
    const box = await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ });
    expect(screen.queryByRole('button', { name: 'Unlock and edit' })).toBeNull();
    expect(screen.queryByRole('combobox', { name: /^Payee, Harvest Lane Grocer/ })).toBeNull();
    expect(screen.queryByRole('textbox', { name: /^Note, Harvest Lane Grocer/ })).toBeNull();
    expect(screen.getByText(/only the category can change/)).toBeTruthy();
    fireEvent.change(box, { target: { value: 'Living: Household' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updates).toHaveLength(1));
    expect(updates[0]?.[1]).toEqual({ categoryId: 'household' });
    await waitFor(async () => expect((await grocer()).cells[3]?.textContent).toBe('Living: Household'));
    expect((await grocer()).querySelector('.st.r')).toBeTruthy();
  });

  it('opens on its Category from the keyboard too', async () => {
    open();
    fireEvent.click((await grocer()).cells[1] as HTMLElement);
    fireEvent.keyDown(window, { key: 'e' });
    expect(await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Unlock and edit' })).toBeNull();
  });

  it('still asks to unlock it from any other cell', async () => {
    open();
    clickTwice((await grocer()).cells[2] as HTMLElement);
    expect(await screen.findByRole('button', { name: 'Unlock and edit' })).toBeTruthy();
    expect(screen.queryByRole('combobox', { name: /^Category, Harvest Lane Grocer/ })).toBeNull();
  });

  it('still asks to unlock a reconciled transfer with no category, and a starting balance', async () => {
    open();
    const transfer = (await screen.findByRole('checkbox', { name: /^Select Transfer to Bills account/ })).closest('tr') as HTMLTableRowElement;
    clickTwice(transfer.cells[3] as HTMLElement);
    expect(await screen.findByRole('button', { name: 'Unlock and edit' })).toBeTruthy();
  });
});
