import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import type { FixtureOptions } from '../../api/fixtures';

// Budget settings' Bank feed connections (docs/SPEC.md 4.18, "Web client"), and the return from openfeed, in the whole app
// against the invented server, fresh for each test. Leaving for openfeed is captured: nothing leaves the page.
const server = vi.hoisted(() => ({ api: null as unknown as Api, left: [] as string[], budget: {} as Record<string, unknown> }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  // A test may replace one budget call (`server.budget`).
  const forBudget = (id: string) => {
    const made = server.api.forBudget(id) as unknown as Record<string, unknown>;
    return new Proxy(made, { get: (t, key: string) => (key in server.budget ? server.budget[key] : t[key]) });
  };
  const api = new Proxy({}, { get: (_t, key: string) => (key === 'forBudget' ? forBudget : (server.api as unknown as Record<string, unknown>)[key]) }) as Api;
  return { ...real, useFixtures: false, api };
});
vi.mock('../../bankFeed/leave', () => ({ leaveFor: (url: string) => { server.left.push(url); } }));

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');
const { ApiError } = await import('../../api/api');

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

beforeEach(() => { sessionStorage.clear(); server.left = []; server.budget = {}; start(); });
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
    const cardLink = await screen.findByRole('link', { name: 'Credit card', description: 'Bank feed stopped Right-click, long-press or press Shift+F10 to edit the account' });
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
    await waitFor(() => expect(cardLink.getAttribute('aria-describedby')).not.toContain('af-'));   // only the menu hint is left
    expect((await server.api.forBudget(B).listBankConnections())).toHaveLength(1);
  });

  it('only a single click removes: the second click of a double click on the first Remove does nothing', async () => {
    open(`/b/${B}/settings`);
    const s = await section();
    await waitFor(() => expect(s.getAllByRole('heading', { name: 'Example Bank' })).toHaveLength(2));
    const c = within(card(s, 'Credit card'));
    fireEvent.click(c.getByRole('button', { name: 'Remove connection' }));
    fireEvent.click(within(c.getByRole('group')).getByRole('button', { name: 'Remove connection' }), { detail: 2 });
    expect(c.getByRole('group')).toBeTruthy();
    expect(await server.api.forBudget(B).listBankConnections()).toHaveLength(2);
  });

  it('a held Enter on Remove connection does nothing', async () => {
    open(`/b/${B}/settings`);
    const s = await section();
    await waitFor(() => expect(s.getAllByRole('heading', { name: 'Example Bank' })).toHaveLength(2));
    const c = within(card(s, 'Credit card'));
    expect(fireEvent.keyDown(c.getByRole('button', { name: 'Remove connection' }), { key: 'Enter', repeat: true })).toBe(false);
    fireEvent.click(c.getByRole('button', { name: 'Remove connection' }));
    expect(fireEvent.keyDown(within(c.getByRole('group')).getByRole('button', { name: 'Remove connection' }), { key: 'Enter', repeat: true })).toBe(false);
  });

  it('a connection already removed elsewhere says so after the refresh', async () => {
    open(`/b/${B}/settings`);
    const s = await section();
    await waitFor(() => expect(s.getAllByRole('heading', { name: 'Example Bank' })).toHaveLength(2));
    const doomed = (await server.api.forBudget(B).listBankConnections())[1];
    if (!doomed) throw new Error('no connection');
    server.budget.removeBankConnection = async (id: string) => {
      await server.api.forBudget(B).removeBankConnection(id);
      throw new ApiError(404, 'There is no bank connection with that id.');
    };
    const c = within(card(s, 'Credit card'));
    fireEvent.click(c.getByRole('button', { name: 'Remove connection' }));
    fireEvent.click(within(c.getByRole('group')).getByRole('button', { name: 'Remove connection' }));
    expect(await screen.findByText('That connection was already removed.')).toBeTruthy();
    await waitFor(() => expect(s.getAllByRole('heading', { name: 'Example Bank' })).toHaveLength(1));
  });

  it('heads a connection that names no institution as a bank connection', async () => {
    const real = server.api.forBudget(B);
    server.budget.listBankConnections = async () => (await real.listBankConnections()).map((c) => ({ ...c, institutions: [] }));
    open(`/b/${B}/settings`);
    const s = await section();
    await waitFor(() => expect(s.getAllByRole('heading', { name: 'Bank connection' })).toHaveLength(2));
  });

  it('says how to connect when there is none', async () => {
    open(`/b/${B}/settings`);
    const s = await section();
    await waitFor(() => expect(s.getAllByRole('heading', { name: 'Example Bank' })).toHaveLength(2));
    expect(s.getByText('Each is one person’s sharing at openfeed. Link bank accounts from Edit account (the pencil beside an account).')).toBeTruthy();
    for (const c of await server.api.forBudget(B).listBankConnections()) await server.api.forBudget(B).removeBankConnection(c.id);
    cleanup();
    open(`/b/${B}/settings`);
    expect(await (await section()).findByText('No banks connected. In Edit account, choose Connect a bank… under Bank feed.')).toBeTruthy();
    expect((await section()).queryByText(/^Each is one person/)).toBeNull();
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
  it('reopens an unlinked account’s dialog saying the bank was connected, with the Bank account box focused', async () => {
    open(`/b/${B}/accounts/bills?bankFeedFor=bills&bankFeed=connected`);
    const dialog = await screen.findByRole('dialog', { name: 'Edit Bills account' });
    expect((await within(dialog).findByText('Bank connected. Choose one of its accounts below.')).getAttribute('role')).toBe('status');
    await waitFor(() => expect(document.activeElement).toBe(within(dialog).getByLabelText('Bank account')));
    await waitFor(() => expect(where()).toBe(`/b/${B}/accounts/bills`));
  });

  it('reopens a loan’s dialog with its Bank account box focused', async () => {
    open(`/b/${B}/accounts/mortgage?bankFeedFor=mortgage&bankFeed=connected`);
    const dialog = await screen.findByRole('dialog', { name: 'Edit Home loan' });
    expect((await within(dialog).findByText('Bank connected. Choose one of its accounts below.')).getAttribute('role')).toBe('status');
    await waitFor(() => expect(document.activeElement).toBe(within(dialog).getByLabelText('Bank account')));
    await waitFor(() => expect(where()).toBe(`/b/${B}/accounts/mortgage`));
  });

  it('after a Reconnect on a linked account says the bank was reconnected', async () => {
    open(`/b/${B}/accounts/card?bankFeedFor=card&bankFeed=connected`);
    const dialog = await screen.findByRole('dialog', { name: 'Edit Credit card' });
    expect((await within(dialog).findByText('Bank reconnected.')).getAttribute('role')).toBe('status');
    expect(within(dialog).queryByText('Bank connected. Choose one of its accounts below.')).toBeNull();
  });

  it('the server’s own fallback address, the accounts page, still says the callback’s words', async () => {
    open(`/b/${B}/accounts?bankFeedError=state_invalid`);
    expect(await screen.findByText('That connection attempt had expired or was already used. Choose Connect a bank… to start again.')).toBeTruthy();
  });

  it('a refusal for a dialog that draws no box (a closed account) says its words as a toast', async () => {
    open(`/b/${B}/accounts/everyday?bankFeedFor=oldsave&bankFeedError=declined`);
    expect(await screen.findByText('The bank was not connected, so nothing was changed. Choose Connect a bank… to try again.')).toBeTruthy();
    expect(screen.queryByRole('dialog')).toBeNull();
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
