import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import { viewLabel } from './useRegisterView';

// The reconcile panel (brief 5.3, review row R11): a reconcile that succeeds closes the panel, says so in a toast and puts the
// focus on the toolbar's Reconcile button; one the server refuses says the server's words and never hangs on "Reconciling…".
// The whole app against the invented server, fresh for each test.
const server = vi.hoisted(() => ({ api: null as unknown as Api, refuse: null as null | { status: number; message: string; code: string } }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { ApiError } = await import('../../api');
const { App } = await import('../../App');

const NEEDS_CATEGORY = '1 cleared transaction needs a category. Give it one, or mark it not cleared, before reconciling.';

beforeEach(() => {
  sessionStorage.clear();
  server.refuse = null;
  const real = createFixtureApi({ signedIn: true });
  server.api = new Proxy(real, {
    get: (target, key: string) => key !== 'forBudget' ? (target as unknown as Record<string, unknown>)[key] : (id: string) => {
      const b = target.forBudget(id);
      return new Proxy(b, {
        get: (bt, k: string) => {
          const fn = (bt as unknown as Record<string, unknown>)[k];
          if (k !== 'reconcileAccount' || !server.refuse) return fn;
          const { status, message, code } = server.refuse;
          return () => Promise.reject(new ApiError(status, message, null, code));
        },
      });
    },
  }) as Api;
});
afterEach(() => { cleanup(); localStorage.clear(); });

function open() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}
const toastText = () => document.getElementById('toast')?.textContent ?? '';
const panel = () => screen.queryByRole('region', { name: 'Reconcile' });
const reconcileButton = () => screen.getByRole('button', { name: 'Reconcile' });

/** Opens Reconcile and reads the cleared balance from its question, as shown ("$1,234.56") and as typed ("1234.56"). */
async function startReconcile(): Promise<{ shown: string; typed: string }> {
  await screen.findByText('Southern Mobile');
  fireEvent.click(reconcileButton());
  const heading = await within(await screen.findByRole('region', { name: 'Reconcile' })).findByRole('heading');
  expect(heading.textContent).toMatch(/^Does the bank show .+ cleared for Everyday\?$/);
  const shown = heading.querySelector('b')?.textContent ?? '';
  return { shown, typed: shown.replace(/[$,]/g, '').replace('−', '-') };
}
function enterBankBalance(typed: string) {
  fireEvent.click(screen.getByRole('button', { name: 'No' }));
  fireEvent.change(screen.getByLabelText('Bank balance for Everyday'), { target: { value: typed } });
  fireEvent.click(screen.getByRole('button', { name: 'Compare' }));
}

describe('a reconcile that succeeds', () => {
  it('on Yes closes the panel, says so with the figure, and puts the focus on Reconcile', async () => {
    open();
    const { shown } = await startReconcile();
    fireEvent.click(screen.getByRole('button', { name: 'Yes' }));
    await waitFor(() => expect(toastText()).toBe(`Everyday reconciled at ${shown}`));
    expect(panel()).toBeNull();
    expect(document.activeElement).toBe(reconcileButton());
  });

  it('with a balancing transaction says the bank’s figure, closes the panel and puts the focus on Reconcile', async () => {
    open();
    await startReconcile();
    enterBankBalance('4321.09');
    expect(panel()?.textContent).toContain('Mark rows cleared or not cleared below until they agree, or add a balancing transaction.');
    fireEvent.click(screen.getByRole('button', { name: /^Add a balancing transaction of / }));
    await waitFor(() => expect(toastText()).toBe('Everyday reconciled at $4,321.09'));
    expect(panel()).toBeNull();
    expect(document.activeElement).toBe(reconcileButton());
  });

  it('by itself when the bank’s figure is the cleared balance, closing the panel', async () => {
    open();
    const { shown, typed } = await startReconcile();
    enterBankBalance(typed);
    await waitFor(() => expect(toastText()).toBe(`Everyday reconciled at ${shown}`));
    expect(panel()).toBeNull();
    expect(document.activeElement).toBe(reconcileButton());
  });
});

describe('a reconcile the server refuses', () => {
  it('by itself says the server’s words and goes back to the bank balance, never hanging on Reconciling…', async () => {
    open();
    const { typed } = await startReconcile();
    server.refuse = { status: 409, message: NEEDS_CATEGORY, code: 'reconcile_needs_category' };
    enterBankBalance(typed);
    await waitFor(() => expect(toastText()).toBe(NEEDS_CATEGORY));
    const box = await screen.findByLabelText('Bank balance for Everyday');
    expect((box as HTMLInputElement).value).toBe(typed);
    expect(panel()?.textContent).not.toContain('Reconciling');
  });
});

describe('the Filter panel', () => {
  it('groups its three Show boxes under one name', async () => {
    open();
    await screen.findByText('Southern Mobile');
    fireEvent.click(screen.getByRole('button', { name: /^Filter/ }));
    const show = within(await screen.findByRole('dialog', { name: 'Filter transactions' })).getByRole('group', { name: 'Show' });
    expect(within(show).getAllByRole('checkbox').map((b) => b.closest('label')?.textContent?.trim())).toEqual(['Reconciled', 'Running total', 'Notes']);
  });

  it('keeps "All dates" in its button’s title, though the range button says All', () => {
    expect(viewLabel({ range: 'all', from: '', to: '', showRec: true, showRun: true, showNote: true })).toBe('All dates');
  });
});
