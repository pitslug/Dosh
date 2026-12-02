import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';

// The account register's own keys, kept as they were when the shared list keys moved to useRegisterList.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

function open() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
}

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); });

const reconcile = () => screen.queryByRole('region', { name: 'Reconcile' });

describe('the account register’s R key', () => {
  it('opens Reconcile, with Shift held too', async () => {
    open();
    await screen.findByRole('checkbox', { name: /^Select Coastline Fuel/ });
    expect(reconcile()).toBeNull();
    fireEvent.keyDown(window, { key: 'R', shiftKey: true });
    expect(await screen.findByRole('region', { name: 'Reconcile' })).toBeTruthy();
  });

  it('opens Reconcile while the add row is open and the focus is outside its boxes', async () => {
    open();
    fireEvent.click(await screen.findByRole('button', { name: 'Add transaction' }));
    await screen.findByRole('combobox', { name: /^Payee, new transaction/ });
    act(() => { (document.activeElement as HTMLElement | null)?.blur(); });
    fireEvent.keyDown(window, { key: 'r' });
    expect(await screen.findByRole('region', { name: 'Reconcile' })).toBeTruthy();
    expect(screen.getByRole('combobox', { name: /^Payee, new transaction/ })).toBeTruthy();
  });
});

describe('Escape in the account register', () => {
  it('leaves the add row open when something before the register has already handled it', async () => {
    open();
    fireEvent.click(await screen.findByRole('button', { name: 'Add transaction' }));
    await screen.findByRole('combobox', { name: /^Payee, new transaction/ });
    act(() => { (document.activeElement as HTMLElement | null)?.blur(); });
    const handled = new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true });
    handled.preventDefault();
    act(() => { window.dispatchEvent(handled); });
    expect(screen.getByRole('combobox', { name: /^Payee, new transaction/ })).toBeTruthy();
    act(() => { window.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true })); });
    expect(screen.queryByRole('combobox', { name: /^Payee, new transaction/ })).toBeNull();
  });
});
