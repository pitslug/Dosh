import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import { gettingStartedKey } from '../../budgets/paths';

// The whole app against the invented server, so the account dialog is the real one the budget's frame holds.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi } = await import('../../api/fixtures');
const { App } = await import('../../App');

function open(url: string) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(<QueryClientProvider client={qc}><MemoryRouter initialEntries={[url]}><App /></MemoryRouter></QueryClientProvider>);
  return qc;
}

afterEach(() => { cleanup(); localStorage.clear(); sessionStorage.clear(); });

describe('Getting started’s focus with the account dialog (SPEC 4.38)', () => {
  it('puts the focus on the next step when the dialog step 1 opened closes after that step was done', async () => {
    server.api = createFixtureApi({ signedIn: true });
    for (const old of await server.api.listBudgets()) await server.api.deleteBudget(old.id, { confirmName: old.name, currentPassword: 'right' });
    const fresh = await server.api.createBudget('First of mine');
    const qc = open(`/b/${fresh.id}/budget`);
    const card = await screen.findByRole('region', { name: 'Getting started' });
    fireEvent.click(await within(card).findByRole('button', { name: 'Add an account' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add an account' });
    // The account comes another way while the dialog is open (another tab), and the page's read lands with step 1 done.
    await act(async () => {
      await server.api.forBudget(fresh.id).createAccount({ name: 'Everyday', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
      await qc.invalidateQueries();
    });
    await waitFor(() => expect(within(card).queryByRole('button', { name: 'Add an account' })).toBeNull());
    fireEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(document.activeElement).toBe(within(card).getByRole('button', { name: 'Set up pay' })));
  });
});

/** A fresh household with one empty budget, its budget page open. */
async function freshBudget(): Promise<string> {
  server.api = createFixtureApi({ signedIn: true });
  for (const old of await server.api.listBudgets()) await server.api.deleteBudget(old.id, { confirmName: old.name, currentPassword: 'right' });
  return (await server.api.createBudget('First of mine')).id;
}
async function addNamed(name: string) {
  const dialog = await screen.findByRole('dialog', { name: 'Add an account' });
  fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: name } });
  fireEvent.click(within(dialog).getByRole('button', { name: 'Add account' }));
  await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Add an account' })).toBeNull());
}

describe('Adding an account with Getting started on the page (owner, 19 December 2026)', () => {
  it('stays on the budget page from step 1, the focus on the next step, and from the side panel after it', async () => {
    const id = await freshBudget();
    open(`/b/${id}/budget`);
    const card = await screen.findByRole('region', { name: 'Getting started' });
    fireEvent.click(await within(card).findByRole('button', { name: 'Add an account' }));
    await addNamed('Everyday');
    await waitFor(() => expect(document.activeElement).toBe(within(card).getByRole('button', { name: 'Set up pay' })));
    expect(screen.queryByRole('heading', { name: 'Everyday' })).toBeNull();

    const add = screen.getByRole('button', { name: '+ Add account' });
    add.focus();
    fireEvent.click(add);
    await addNamed('Visa');
    await screen.findByRole('link', { name: /^Visa/ });
    expect(card.isConnected).toBe(true);
    expect(screen.queryByRole('heading', { name: 'Visa' })).toBeNull();
  });

  it('opens the new account when the card has been put away', async () => {
    const id = await freshBudget();
    localStorage.setItem(gettingStartedKey(id), 'hidden');
    open(`/b/${id}/budget`);
    await screen.findByText('No categories yet.');
    const add = screen.getByRole('button', { name: '+ Add account' });
    add.focus();
    fireEvent.click(add);
    await addNamed('Everyday');
    expect(await screen.findByRole('heading', { name: 'Everyday' })).toBeTruthy();
  });
});
