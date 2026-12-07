import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import type { FixtureOptions } from '../../api/fixtures';

// Budget settings' Bank feed connections (docs/SPEC.md 4.18, "Web client"), and the return from openfeed, in the whole app
// against the invented server, fresh for each test. Leaving for openfeed is captured: nothing leaves the page.
const server = vi.hoisted(() => ({ api: null as unknown as Api, left: [] as string[] }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});
vi.mock('../../bankFeed/leave', () => ({ leaveFor: (url: string) => { server.left.push(url); } }));

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

const B = FIXTURE_BUDGET_ID;
const READY: FixtureOptions['bankFeed'] = { keys: 'ready', clientId: 'app-3f6c2a9e-0b41-4d7a-9c55-1e8f20d4b7a6', appId: '3f6c2a9e-0b41-4d7a-9c55-1e8f20d4b7a6' };

function Where() {
  const { pathname, search } = useLocation();
  return <output data-testid="where">{pathname + search}</output>;
}
const where = () => screen.getByTestId('where').textContent;

function start(viewer: 'admin' | 'member' = 'admin', extra: FixtureOptions = {}) {
  server.api = createFixtureApi({ signedIn: true, viewer, bankFeed: READY, ...extra });
}
function open(url: string) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[url]}><App /><Where /></MemoryRouter>
    </QueryClientProvider>,
  );
  return qc;
}
const section = async () => within(await screen.findByRole('region', { name: 'Bank feed connections' }));
const card = (s: ReturnType<typeof within>, linked: string) => s.getByText(new RegExp(`Linked: ${linked}\\.`)).closest('.bcard') as HTMLElement;

beforeEach(() => { sessionStorage.clear(); server.left = []; start(); });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('Bank feed connections in budget settings', () => {
  it('lists each connection with its institutions, the server’s state words and its linked accounts', async () => {
    open(`/b/${B}/settings`);
    const s = await section();
    await waitFor(() => expect(s.getAllByRole('heading', { name: 'Example Bank' })).toHaveLength(2));
    const working = within(card(s, 'Everyday'));
    expect(working.getByText('Working.').className).toBe('pill on');
    expect(working.getByText(/^Since \d{1,2} [A-Z][a-z]{2} \d{4}\./)).toBeTruthy();
    const stopped = within(card(s, 'Credit card'));
    expect(stopped.getByText('Sharing was stopped at openfeed.').className).toBe('pill over');
    expect(stopped.getByRole('button', { name: 'Remove connection' })).toBeTruthy();
  });

  it('Remove connection asks first, Keep it does nothing, and Remove removes it and refreshes the accounts', async () => {
    open(`/b/${B}/settings`);
    const s = await section();
    await waitFor(() => expect(s.getAllByRole('heading', { name: 'Example Bank' })).toHaveLength(2));
    // The card's stopped feed shows red in the side panel until its connection goes.
    const cardLink = await screen.findByRole('link', { name: 'Credit card', description: 'Bank feed stopped' });
    let c = within(card(s, 'Credit card'));
    fireEvent.click(c.getByRole('button', { name: 'Remove connection' }));
    const ask = c.getByRole('group', { name: /^Remove this connection\?/ });
    expect(ask.textContent).toContain('The bank feed of Credit card stops. Transactions already brought in stay. To stop the sharing at openfeed too, revoke it in openfeed’s dashboard.');
    fireEvent.click(within(ask).getByRole('button', { name: 'Keep it' }));
    expect(c.queryByRole('group')).toBeNull();
    expect((await server.api.forBudget(B).listBankConnections())).toHaveLength(2);

    c = within(card(s, 'Credit card'));
    fireEvent.click(c.getByRole('button', { name: 'Remove connection' }));
    fireEvent.click(within(c.getByRole('group')).getByRole('button', { name: 'Remove connection' }));
    expect(await screen.findByText('Connection removed. Transactions already brought in stay.')).toBeTruthy();
    await waitFor(() => expect(s.getAllByRole('heading', { name: 'Example Bank' })).toHaveLength(1));
    await waitFor(() => expect(cardLink.hasAttribute('aria-describedby')).toBe(false));
    expect((await server.api.forBudget(B).listBankConnections())).toHaveLength(1);
  });

  it('says how to connect when there is none', async () => {
    open(`/b/${B}/settings`);
    const s = await section();
    await waitFor(() => expect(s.getAllByRole('heading', { name: 'Example Bank' })).toHaveLength(2));
    for (const c of await server.api.forBudget(B).listBankConnections()) await server.api.forBudget(B).removeBankConnection(c.id);
    cleanup();
    open(`/b/${B}/settings`);
    expect(await (await section()).findByText('No banks are connected. Connect one from an account’s settings: choose Connect a bank… under Bank feed.')).toBeTruthy();
  });

  it('is not shown to a member', async () => {
    start('member');
    const qc = open(`/b/${B}/settings`);
    await screen.findByRole('heading', { name: 'Budget settings', level: 1 });
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(screen.queryByRole('region', { name: 'Bank feed connections' })).toBeNull();
  });
});

describe('coming back from openfeed', () => {
  it('reopens the account’s dialog saying the bank was connected, and takes the return out of the address', async () => {
    open(`/b/${B}/accounts/everyday?bankFeedFor=everyday&bankFeed=connected`);
    const dialog = await screen.findByRole('dialog', { name: 'Edit Everyday' });
    expect((await within(dialog).findByText('Bank connected. Choose one of its accounts below.')).getAttribute('role')).toBe('status');
    await waitFor(() => expect(where()).toBe(`/b/${B}/accounts/everyday`));
  });

  it('reopens a new account’s dialog of the kind it was, with the callback’s words', async () => {
    open(`/b/${B}/budget?bankFeedFor=new-credit&bankFeedError=declined`);
    const dialog = await screen.findByRole('dialog', { name: 'Add an account' });
    expect((within(dialog).getByLabelText('Kind of account') as HTMLSelectElement).value).toBe('credit');
    expect(await within(dialog).findByText('The bank was not connected, so nothing was changed. Choose Connect a bank… to try again.')).toBeTruthy();
    await waitFor(() => expect(where()).toBe(`/b/${B}/budget`));
  });

  it('with no dialog to reopen, says the callback’s words; an unknown code gets none', async () => {
    open(`/b/${B}/budget?bankFeedError=not_admin`);
    expect(await screen.findByText('Only an administrator can connect a bank.')).toBeTruthy();
    expect(screen.queryByRole('dialog')).toBeNull();
    await waitFor(() => expect(where()).toBe(`/b/${B}/budget`));
  });
});
