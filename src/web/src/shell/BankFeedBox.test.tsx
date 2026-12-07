import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../api/api';
import type { FixtureOptions } from '../api/fixtures';

// The account dialog's Bank feed box (docs/SPEC.md 4.18, "Web client") against the invented server, fresh for each test.
// Leaving for openfeed is captured: nothing leaves the page.
const server = vi.hoisted(() => ({ api: null as unknown as Api, left: [] as string[] }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});
vi.mock('../bankFeed/leave', () => ({ leaveFor: (url: string) => { server.left.push(url); } }));

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../api/fixtures');
const { ToastProvider } = await import('../ui/Toast');
const { BudgetScope } = await import('../budgets/scope');
const { AccountDialog } = await import('./AccountDialog');
const { today } = await import('../clock');
const { keys } = await import('../queries');
const { formatMoney } = await import('../money');
const { toIso } = await import('../dates');

const B = FIXTURE_BUDGET_ID;
const READY: FixtureOptions['bankFeed'] = { keys: 'ready', clientId: 'app-3f6c2a9e-0b41-4d7a-9c55-1e8f20d4b7a6', appId: '3f6c2a9e-0b41-4d7a-9c55-1e8f20d4b7a6' };
const BUSY = 'This bank feed is already being updated.';

function start(extra: FixtureOptions = {}, viewer: 'admin' | 'member' = 'admin') {
  server.api = createFixtureApi({ signedIn: true, viewer, bankFeed: READY, ...extra });
}

type Target = { mode: 'add'; budgetId: string } | { mode: 'edit'; id: string };
let qc: QueryClient;
/** The dialog opens from the side panel, whose account list is already on screen. */
async function open(target: Target, feedReturn?: { connected: boolean; error: string | null }, path = `/b/${B}/budget`) {
  const closed = vi.fn();
  qc = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 0 } } });
  qc.setQueryData(keys.accounts(B), await server.api.forBudget(B).listAccounts());
  render(
    <QueryClientProvider client={qc}>
      <ToastProvider>
        <MemoryRouter initialEntries={[path]}>
          <BudgetScope.Provider value={B}>
            <Routes><Route path="*" element={<AccountDialog target={target} feedReturn={feedReturn} onClose={closed} />} /></Routes>
          </BudgetScope.Provider>
        </MemoryRouter>
      </ToastProvider>
    </QueryClientProvider>,
  );
  return closed;
}
const box = () => within(screen.getByRole('group', { name: 'Bank feed' }));
const picker = () => box().getByLabelText('Bank account') as HTMLSelectElement;
const optionTexts = () => Array.from(picker().options).map((o) => o.textContent);
const choose = (text: string) => {
  const option = Array.from(picker().options).find((o) => o.textContent === text);
  if (!option) throw new Error(`no option ${text}`);
  fireEvent.change(picker(), { target: { value: option.value } });
};
/** A figure in the box, by its label: the dd after its dt. */
const getFigure = (w: ReturnType<typeof within>, label: string) => w.getByText(label, { selector: 'dt' }).nextElementSibling as HTMLElement;
const queryFigure = (w: ReturnType<typeof within>, label: string) => w.queryByText(label, { selector: 'dt' });
const account = async (id: string) => (await server.api.forBudget(B).listAccounts()).find((a) => a.id === id);

beforeEach(() => { sessionStorage.clear(); server.left = []; start(); });
afterEach(cleanup);

describe('the Bank feed box on a new account', () => {
  it('lists the bank accounts as served, None and Connect a bank…', async () => {
    await open({ mode: 'add', budgetId: B });
    await waitFor(() => expect(optionTexts()).toEqual([
      'None', 'Example Bank · Bills Saver · ••4410', 'Example Bank · Low Rate Card · ••9032', 'Connect a bank…',
    ]));
    expect(picker().value).toBe('');
  });

  it('shows a chosen account’s figures as served and the start date, and asks for no balance', async () => {
    await open({ mode: 'add', budgetId: B });
    await waitFor(() => expect(optionTexts()).toContain('Example Bank · Low Rate Card · ••9032'));
    expect(screen.getByLabelText('Balance today')).toBeTruthy();
    choose('Example Bank · Low Rate Card · ••9032');
    const figures = getFigure(box(), 'Current balance');
    expect(figures.textContent).toBe(formatMoney(-128455));
    expect(getFigure(box(), 'Available').textContent).toBe(formatMoney(871545));
    expect(getFigure(box(), 'Limit').textContent).toBe(formatMoney(1000000));
    expect(box().getByText(/^Read .+\.$/)).toBeTruthy();
    const startBox = box().getByLabelText('Start date') as HTMLInputElement;
    expect(startBox.value).toBe(`${toIso(today()).slice(0, 8)}01`);
    expect(screen.queryByLabelText('Balance today')).toBeNull();
    expect(screen.queryByLabelText('As at')).toBeNull();
    expect(box().getByText('The starting balance comes from the bank: its current balance less the transactions brought in, dated the day before the start date.')).toBeTruthy();
  });

  it('saves the new account and its link in the same write', async () => {
    const closed = await open({ mode: 'add', budgetId: B });
    await waitFor(() => expect(optionTexts()).toContain('Example Bank · Bills Saver · ••4410'));
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Bills saver' } });
    choose('Example Bank · Bills Saver · ••4410');
    fireEvent.change(box().getByLabelText('Start date'), { target: { value: '2026-12-01' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add account' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    const made = (await server.api.forBudget(B).listAccounts()).find((a) => a.name === 'Bills saver');
    expect(made).toMatchObject({ balanceCents: 295000, bankFeed: { state: 'working' } });
  });

  it('shows the server’s refusal of the link in the box and keeps the dialog open', async () => {
    start({ bankFeedLinks: { noBalance: true } });
    const closed = await open({ mode: 'add', budgetId: B });
    await waitFor(() => expect(optionTexts()).toContain('Example Bank · Bills Saver · ••4410'));
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Bills saver' } });
    choose('Example Bank · Bills Saver · ••4410');
    fireEvent.click(screen.getByRole('button', { name: 'Add account' }));
    expect((await box().findByRole('alert')).textContent)
      .toBe('The bank did not give a current balance for this account. Try again later, or create the account without a bank feed.');
    expect(closed).not.toHaveBeenCalled();
  });

  it('Connect a bank… posts connect with this page and goes to the answer', async () => {
    await open({ mode: 'add', budgetId: B });
    await waitFor(() => expect(optionTexts()).toContain('Connect a bank…'));
    fireEvent.change(screen.getByLabelText('Kind of account'), { target: { value: 'credit' } });
    choose('Connect a bank…');
    await waitFor(() => expect(server.left).toEqual([`/b/${B}/budget?bankFeedFor=new-credit&bankFeed=connected`]));
  });

  it('shows the server’s words when connecting is refused, and goes nowhere', async () => {
    start({ bankFeed: { keys: 'ready' } });
    await open({ mode: 'add', budgetId: B });
    await waitFor(() => expect(optionTexts()).toContain('Connect a bank…'));
    expect(await box().findByText('No bank accounts to choose yet. Connect a bank to list its accounts.')).toBeTruthy();
    choose('Connect a bank…');
    expect((await box().findByRole('alert')).textContent).toBe('Set up the bank feed in Settings first.');
    expect(picker().value).toBe('');
    expect(server.left).toEqual([]);
  });

  it('says on return that the bank was connected, or the callback’s words, and nothing for an unknown code', async () => {
    await open({ mode: 'add', budgetId: B }, { connected: true, error: null });
    expect((await within(await screen.findByRole('group', { name: 'Bank feed' })).findByRole('status')).textContent).toBe('Bank connected. Choose one of its accounts below.');
    cleanup();
    await open({ mode: 'add', budgetId: B }, { connected: false, error: 'declined' });
    expect((await within(await screen.findByRole('group', { name: 'Bank feed' })).findByRole('alert')).textContent).toBe('The bank was not connected, so nothing was changed. Choose Connect a bank… to try again.');
    cleanup();
    await open({ mode: 'add', budgetId: B }, { connected: false, error: 'made_up' });
    await waitFor(() => expect(optionTexts()).toContain('Connect a bank…'));
    expect(box().queryByRole('alert')).toBeNull();
    expect(box().queryByRole('status')).toBeNull();
  });

  it('is not shown to a member, or for a loan or a tracking account', async () => {
    start({}, 'member');
    await open({ mode: 'add', budgetId: B });
    expect(await screen.findByLabelText('Name')).toBeTruthy();
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(screen.queryByRole('group', { name: 'Bank feed' })).toBeNull();
    cleanup();
    start();
    await open({ mode: 'add', budgetId: B });
    await screen.findByRole('group', { name: 'Bank feed' });
    fireEvent.change(screen.getByLabelText('Kind of account'), { target: { value: 'loan' } });
    expect(screen.queryByRole('group', { name: 'Bank feed' })).toBeNull();
    fireEvent.change(screen.getByLabelText('Kind of account'), { target: { value: 'super' } });
    expect(screen.queryByRole('group', { name: 'Bank feed' })).toBeNull();
  });
});

describe('the Bank feed box on a linked account', () => {
  it('working: the server’s words in a pill, the bank’s figures, the last sync and Sync now', async () => {
    await open({ mode: 'edit', id: 'everyday' });
    const b = within(await screen.findByRole('group', { name: 'Bank feed' }));
    expect(b.getByText('Working.').className).toBe('pill on');
    expect(getFigure(b, 'Bank’s current balance').textContent).toBe(formatMoney(482310));
    expect(getFigure(b, 'Available').textContent).toBe(formatMoney(471285));
    expect(queryFigure(b, 'Limit')).toBeNull();
    expect(b.getByText(/^Last synced .+8:02 am\.$/)).toBeTruthy();
    expect(b.queryByRole('button', { name: 'Reconnect' })).toBeNull();
    fireEvent.click(b.getByRole('button', { name: 'Sync now' }));
    expect(await screen.findByText('Bank feed updated')).toBeTruthy();
    // The fixtures' clock: the pull ran at the invented server's "now".
    await waitFor(() => expect(b.getByText(/^Last synced .+10:30 am\.$/)).toBeTruthy());
  });

  it('Sync now shows bank_feed_busy’s words below it', async () => {
    start({ bankFeedLinks: { busy: true } });
    await open({ mode: 'edit', id: 'everyday' });
    const b = within(await screen.findByRole('group', { name: 'Bank feed' }));
    fireEvent.click(b.getByRole('button', { name: 'Sync now' }));
    expect((await b.findByRole('alert')).textContent).toBe(BUSY);
  });

  it('a stopped feed: the words in a red box and Reconnect, which connects again for this account', async () => {
    await open({ mode: 'edit', id: 'card' }, undefined, `/b/${B}/accounts/card`);
    const b = within(await screen.findByRole('group', { name: 'Bank feed' }));
    const words = b.getByRole('status');
    expect(words.textContent).toBe('Sharing was stopped at openfeed.');
    expect(words.className).toBe('failbox');
    expect(b.queryByRole('button', { name: 'Sync now' })).toBeNull();
    fireEvent.click(b.getByRole('button', { name: 'Reconnect' }));
    await waitFor(() => expect(server.left).toEqual([`/b/${B}/accounts/card?bankFeedFor=card&bankFeed=connected`]));
  });

  it('reconnect needed offers Reconnect; credits out offers only the link to top up at openfeed', async () => {
    start({ bankFeedLinks: { everydayConnection: 'reconnectNeeded' } });
    await open({ mode: 'edit', id: 'everyday' });
    let b = within(await screen.findByRole('group', { name: 'Bank feed' }));
    expect(b.getByRole('status').textContent).toBe('Reconnect needed.');
    expect(b.getByRole('button', { name: 'Reconnect' })).toBeTruthy();
    cleanup();

    start({ bankFeedLinks: { everydayConnection: 'creditsOut' } });
    await open({ mode: 'edit', id: 'everyday' });
    b = within(await screen.findByRole('group', { name: 'Bank feed' }));
    expect(b.getByRole('status').textContent).toBe('openfeed credits ran out. Top up at openfeed.');
    const topUp = b.getByRole('link', { name: 'Top up at openfeed' });
    expect(topUp.getAttribute('href')).toBe('https://app.openfeed.au/');
    expect(topUp.getAttribute('target')).toBe('_blank');
    expect(topUp.getAttribute('rel')).toBe('noopener');
    expect(b.queryByRole('button', { name: 'Sync now' })).toBeNull();
    expect(b.queryByRole('button', { name: 'Reconnect' })).toBeNull();
  });

  it('not updating: the words in an amber box, and Sync now', async () => {
    start({ bankFeedLinks: { everydayLink: 'notUpdating' } });
    await open({ mode: 'edit', id: 'everyday' });
    const b = within(await screen.findByRole('group', { name: 'Bank feed' }));
    const words = b.getByRole('status');
    expect(words.textContent).toMatch(/^Not updating since /);
    expect(words.className).toBe('warnbox');
    expect(b.getByRole('button', { name: 'Sync now' })).toBeTruthy();
  });

  it('None stops the feed on Save and keeps the rows', async () => {
    const before = (await server.api.forBudget(B).getRegister('everyday', { includeReconciled: true })).transactions.length;
    const closed = await open({ mode: 'edit', id: 'everyday' });
    await screen.findByRole('group', { name: 'Bank feed' });
    expect(optionTexts()).toEqual(['Linked bank account', 'None']);
    choose('None');
    expect(box().getByText('Saving stops this account’s bank feed. The transactions it brought in stay.')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(await account('everyday')).toMatchObject({ bankFeed: null, bankFeedStopped: false });
    expect((await server.api.forBudget(B).getRegister('everyday', { includeReconciled: true })).transactions.length).toBe(before);
  });

  it('no longer shared: offers the list, and saving another bank account feeds the account from it', async () => {
    start({ bankFeedLinks: { everydayLink: 'noLongerShared' } });
    const closed = await open({ mode: 'edit', id: 'everyday' });
    await screen.findByRole('group', { name: 'Bank feed' });
    await waitFor(() => expect(optionTexts()).toEqual([
      'Linked bank account (no longer shared)', 'None', 'Example Bank · Bills Saver · ••4410', 'Example Bank · Low Rate Card · ••9032', 'Connect a bank…',
    ]));
    expect(box().getByText('This account is no longer shared. Choose another bank account, connect the bank again, or choose None to stop the feed.')).toBeTruthy();
    choose('Example Bank · Bills Saver · ••4410');
    expect(box().getByText('This account already has transactions, so no starting balance is added. If it differs from the bank, the next reconcile settles it. Transactions entered by hand that the bank also sends will show twice.')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(await account('everyday')).toMatchObject({ bankFeed: { state: 'working' }, bankFeedStopped: false });
  });

  it('links an account that has none from the list on Save', async () => {
    const closed = await open({ mode: 'edit', id: 'bills' });
    await waitFor(() => expect(optionTexts()).toContain('Example Bank · Bills Saver · ••4410'));
    choose('Example Bank · Bills Saver · ••4410');
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(await account('bills')).toMatchObject({ bankFeed: { state: 'working' } });
  });

  it('is not shown on a closed account or to a member', async () => {
    await open({ mode: 'edit', id: 'oldsave' });
    expect(await screen.findByLabelText('Name')).toBeTruthy();
    expect(screen.queryByRole('group', { name: 'Bank feed' })).toBeNull();
    cleanup();
    start({}, 'member');
    await open({ mode: 'edit', id: 'card' });
    expect(await screen.findByLabelText('Name')).toBeTruthy();
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(screen.queryByRole('group', { name: 'Bank feed' })).toBeNull();
  });
});
