import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../api/api';
import type { FixtureOptions } from '../api/fixtures';
import type { Account, UpdateAccountRequest } from '../api/types';

// The account dialog's Bank feed box (docs/SPEC.md 4.18, "Web client") against the invented server, fresh for each test.
// Leaving for openfeed is captured: nothing leaves the page. Budget calls are recorded by name, in order, and a test may
// replace one (`server.budget`). Fixtures mode, so the invented server's own-origin address may be followed.
const server = vi.hoisted(() => ({ api: null as unknown as Api, left: [] as string[], calls: [] as string[], budget: {} as Record<string, unknown> }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  const forBudget = (id: string) => {
    const made = server.api.forBudget(id) as unknown as Record<string, unknown>;
    return new Proxy(made, {
      get: (t, key: string) => {
        const fn = key in server.budget ? server.budget[key] : t[key];
        if (typeof fn !== 'function') return fn;
        return (...args: unknown[]) => { server.calls.push(key); return (fn as (...a: unknown[]) => unknown)(...args); };
      },
    });
  };
  const api = new Proxy({}, { get: (_t, key: string) => (key === 'forBudget' ? forBudget : (server.api as unknown as Record<string, unknown>)[key]) }) as Api;
  // The page's day is the invented server's, whatever day the tests run on.
  return { ...real, useFixtures: true, fixtureToday: '2026-12-10', api };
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
const { ApiError } = await import('../api/api');

const B = FIXTURE_BUDGET_ID;
const READY: FixtureOptions['bankFeed'] = { keys: 'ready', clientId: 'app-3f6c2a9e-0b41-4d7a-9c55-1e8f20d4b7a6', appId: '3f6c2a9e-0b41-4d7a-9c55-1e8f20d4b7a6' };
const BUSY = 'This bank feed is already being updated.';
const LOADING = 'Loading bank accounts, please wait…';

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

beforeEach(() => { sessionStorage.clear(); server.left = []; server.calls = []; server.budget = {}; start(); });
/** Payee suggestions, the payee table and a category's latest transactions, read earlier and still fresh in the cache. */
function readEarlier() {
  const read = [keys.payees(B, ''), keys.payeeList(B), keys.categoryTransactions(B, 'groceries')];
  for (const key of read) qc.setQueryData(key, []);
  return () => read.map((key) => qc.getQueryState(key)?.isInvalidated);
}
/** A refusal as the server sends it. */
const refuse = (status: number, message: string, code: string | null = null) => () => Promise.reject(new ApiError(status, message, null, code));
afterEach(cleanup);

describe('the Bank feed box on a new account', () => {
  it('lists the bank accounts as served, None and Connect a bank…', async () => {
    await open({ mode: 'add', budgetId: B });
    await waitFor(() => expect(optionTexts()).toEqual([
      'None', 'Example Bank · Bills Saver · ••4410', 'Example Bank · Low Rate Card · ••9032', 'Connect a bank…',
    ]));
    expect(picker().value).toBe('');
  });

  it('says please wait in the list until openfeed answers, as an option nobody can choose', async () => {
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const served = await server.api.forBudget(B).listBankAccounts();
    server.budget.listBankAccounts = async () => { await held; return served; };
    try {
      await open({ mode: 'add', budgetId: B });
      await waitFor(() => expect(optionTexts()).toEqual(['None', LOADING, 'Connect a bank…']));
      expect(Array.from(picker().options).find((o) => o.textContent === LOADING)?.disabled).toBe(true);
      expect(picker().value).toBe('');
    } finally {
      release();
    }
    await waitFor(() => expect(optionTexts()).toContain('Example Bank · Bills Saver · ••4410'));
    expect(optionTexts()).not.toContain(LOADING);
  });

  it('says please wait, not that there are none, while a list that was empty before is read again', async () => {
    const EMPTY = 'No bank accounts to choose yet. Connect a bank to list its accounts.';
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const served = await server.api.forBudget(B).listBankAccounts();
    let n = 0;
    server.budget.listBankAccounts = async () => { if (n++ === 0) return []; await held; return served; };
    try {
      await open({ mode: 'add', budgetId: B });
      await screen.findByRole('group', { name: 'Bank feed' });
      expect(await box().findByText(EMPTY)).toBeTruthy();
      void qc.invalidateQueries({ queryKey: keys.bankAccounts(B) });
      await waitFor(() => expect(optionTexts()).toEqual(['None', LOADING, 'Connect a bank…']));
      expect(box().queryByText(EMPTY)).toBeNull();
    } finally {
      release();
    }
    await waitFor(() => expect(optionTexts()).toContain('Example Bank · Bills Saver · ••4410'));
    expect(optionTexts()).not.toContain(LOADING);
  });

  it('stops saying please wait when the read is refused', async () => {
    server.budget.listBankAccounts = refuse(409, BUSY, 'bank_feed_busy');
    await open({ mode: 'add', budgetId: B });
    await screen.findByRole('group', { name: 'Bank feed' });
    expect(await box().findByText(BUSY)).toBeTruthy();
    expect(optionTexts()).toEqual(['None', 'Connect a bank…']);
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
    expect(startBox.value).toBe(toIso(today()));
    expect(screen.queryByLabelText('Balance today')).toBeNull();
    expect(screen.queryByLabelText('As at')).toBeNull();
    expect(box().getByText('The starting balance comes from the bank, dated the day before the start date.')).toBeTruthy();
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
    expect(server.calls.filter((c) => c === 'createAccount' || c === 'linkBank')).toEqual(['createAccount']);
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

  it('a refused Connect keeps the bank account chosen before, never falling back to None', async () => {
    server.budget.connectBank = refuse(409, 'Set up the bank feed in Settings first.', 'bank_feed_not_set_up');
    await open({ mode: 'add', budgetId: B });
    await waitFor(() => expect(optionTexts()).toContain('Example Bank · Bills Saver · ••4410'));
    choose('Example Bank · Bills Saver · ••4410');
    const before = picker().value;
    choose('Connect a bank…');
    expect((await box().findByRole('alert')).textContent).toBe('Set up the bank feed in Settings first.');
    expect(picker().value).toBe(before);
  });

  it('while Connect is on its way the box is aria-disabled, not disabled, and keeps the focus', async () => {
    let release: (v: { authorizationUrl: string }) => void = () => undefined;
    server.budget.connectBank = () => new Promise((r) => { release = r; });
    await open({ mode: 'add', budgetId: B });
    await waitFor(() => expect(optionTexts()).toContain('Connect a bank…'));
    picker().focus();
    choose('Connect a bank…');
    try {
      await waitFor(() => expect(picker().getAttribute('aria-disabled')).toBe('true'));
      expect(picker().disabled).toBe(false);
      expect(document.activeElement).toBe(picker());
    } finally {
      release({ authorizationUrl: `/b/${B}/budget?bankFeedFor=new-cash&bankFeed=connected` });
    }
    await waitFor(() => expect(server.left).toHaveLength(1));
  });

  it('never leaves for an address that is not https (outside the invented server’s own origin)', async () => {
    server.budget.connectBank = () => Promise.resolve({ authorizationUrl: 'http://openfeed.example/authorize' });
    await open({ mode: 'add', budgetId: B });
    await waitFor(() => expect(optionTexts()).toContain('Connect a bank…'));
    choose('Connect a bank…');
    expect((await box().findByRole('alert')).textContent).toBe('openfeed’s address was not secure, so nothing was opened. Try again.');
    expect(server.left).toEqual([]);
  });

  it('says on return that the bank was connected, or the callback’s words, and nothing for an unknown code', async () => {
    await open({ mode: 'add', budgetId: B }, { connected: true, error: null });
    expect((await within(await screen.findByRole('group', { name: 'Bank feed' })).findByRole('status')).textContent).toBe('Bank connected. Choose one of its accounts below.');
    cleanup();
    await open({ mode: 'add', budgetId: B }, { connected: false, error: 'declined' });
    expect((await within(await screen.findByRole('group', { name: 'Bank feed' })).findByRole('alert')).textContent).toBe('Bank not connected. Nothing changed.');
    cleanup();
    await open({ mode: 'add', budgetId: B }, { connected: false, error: 'made_up' });
    await waitFor(() => expect(optionTexts()).toContain('Connect a bank…'));
    expect(box().queryByRole('alert')).toBeNull();
    expect(box().queryByRole('status')).toBeNull();
  });

  it('is not shown to a member, or for a tracking account', async () => {
    start({}, 'member');
    await open({ mode: 'add', budgetId: B });
    expect(await screen.findByLabelText('Name')).toBeTruthy();
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(screen.queryByRole('group', { name: 'Bank feed' })).toBeNull();
    cleanup();
    start();
    await open({ mode: 'add', budgetId: B });
    await screen.findByRole('group', { name: 'Bank feed' });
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

  it('Sync now has the payees and the categories’ latest transactions read again, as the rows it brought in may change both', async () => {
    await open({ mode: 'edit', id: 'everyday' });
    const b = within(await screen.findByRole('group', { name: 'Bank feed' }));
    const readAgain = readEarlier();
    expect(readAgain()).toEqual([false, false, false]);
    fireEvent.click(b.getByRole('button', { name: 'Sync now' }));
    expect(await screen.findByText('Bank feed updated')).toBeTruthy();
    expect(readAgain()).toEqual([true, true, true]);
  });

  it('Sync now that answers with no newer sync says it could not update, and toasts nothing', async () => {
    start({ bankFeedLinks: { openfeedDown: true } });
    await open({ mode: 'edit', id: 'everyday' });
    const b = within(await screen.findByRole('group', { name: 'Bank feed' }));
    fireEvent.click(b.getByRole('button', { name: 'Sync now' }));
    expect(await b.findByText('Could not sync just now. Try again in a few minutes.')).toBeTruthy();
    expect(screen.queryByText('Bank feed updated')).toBeNull();
  });

  it('Sync now whose answer is stopped toasts nothing and the box shows the answer’s words', async () => {
    start({ bankFeedLinks: { syncStops: 'sharingStopped' } });
    await open({ mode: 'edit', id: 'everyday' });
    const b = within(await screen.findByRole('group', { name: 'Bank feed' }));
    fireEvent.click(b.getByRole('button', { name: 'Sync now' }));
    expect((await b.findByRole('status')).textContent).toBe('Sharing was stopped at openfeed.');
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(screen.queryByText('Bank feed updated')).toBeNull();
    expect(b.queryByText('Could not sync just now. Try again in a few minutes.')).toBeNull();
  });

  it('a held Enter on Sync now or Reconnect does nothing', async () => {
    await open({ mode: 'edit', id: 'everyday' });
    let b = within(await screen.findByRole('group', { name: 'Bank feed' }));
    expect(fireEvent.keyDown(b.getByRole('button', { name: 'Sync now' }), { key: 'Enter', repeat: true })).toBe(false);
    cleanup();
    await open({ mode: 'edit', id: 'card' });
    b = within(await screen.findByRole('group', { name: 'Bank feed' }));
    expect(fireEvent.keyDown(b.getByRole('button', { name: 'Reconnect' }), { key: 'Enter', repeat: true })).toBe(false);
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
    expect(optionTexts()).toEqual(['Example Bank · Everyday · ••1234', 'None']);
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
    // An existing account reads the bank accounts only once the box is used.
    fireEvent.focus(picker());
    await waitFor(() => expect(optionTexts()).toEqual([
      'Example Bank · Everyday · ••1234 (no longer shared)', 'None', 'Example Bank · Bills Saver · ••4410', 'Example Bank · Low Rate Card · ••9032', 'Connect a bank…',
    ]));
    expect(box().getByText('This account is no longer shared. Choose another bank account, connect the bank again, or choose None to stop the feed.')).toBeTruthy();
    choose('Example Bank · Bills Saver · ••4410');
    expect(box().getByText('No starting balance is added; a reconcile settles any difference. Transactions typed here that the bank also sends will show twice.')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(await account('everyday')).toMatchObject({ bankFeed: { state: 'working' }, bankFeedStopped: false });
  });

  it('links an account that has none from the list on Save', async () => {
    const closed = await open({ mode: 'edit', id: 'bills' });
    await screen.findByRole('group', { name: 'Bank feed' });
    fireEvent.focus(picker());
    await waitFor(() => expect(optionTexts()).toContain('Example Bank · Bills Saver · ••4410'));
    choose('Example Bank · Bills Saver · ••4410');
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(await account('bills')).toMatchObject({ bankFeed: { state: 'working' } });
  });

  it('a link has the payees and the categories’ latest transactions read again, as it brings rows in', async () => {
    const closed = await open({ mode: 'edit', id: 'bills' });
    await screen.findByRole('group', { name: 'Bank feed' });
    fireEvent.focus(picker());
    await waitFor(() => expect(optionTexts()).toContain('Example Bank · Bills Saver · ••4410'));
    const readAgain = readEarlier();
    choose('Example Bank · Bills Saver · ••4410');
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(readAgain()).toEqual([true, true, true]);
  });

  it('is not shown on a closed account or to a member', async () => {
    await open({ mode: 'edit', id: 'oldsave' });
    expect(await screen.findByLabelText('Name')).toBeTruthy();
    // Only once the person's rights are known could a box draw.
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(screen.queryByRole('group', { name: 'Bank feed' })).toBeNull();
    cleanup();
    start({}, 'member');
    await open({ mode: 'edit', id: 'card' });
    expect(await screen.findByLabelText('Name')).toBeTruthy();
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(screen.queryByRole('group', { name: 'Bank feed' })).toBeNull();
  });
});

describe('the Bank feed box on a loan', () => {
  const WAIT_LIST = 'Example Bank · Bills Saver · ••4410';
  const LOAN_NOTE = 'No starting balance is added; a reconcile settles any difference. '
    + "Choose a date after your last transaction here, or the bank's will show twice.";
  const pickFor = async (id: string) => {
    const closed = await open({ mode: 'edit', id });
    await screen.findByRole('group', { name: 'Bank feed' });
    fireEvent.focus(picker());
    await waitFor(() => expect(optionTexts()).toContain(WAIT_LIST));
    choose(WAIT_LIST);
    return closed;
  };

  it('is there for a loan that already exists, saying to start after its last transaction, and links it on Save sending no loan terms', async () => {
    const sent: unknown[] = [];
    const real = server.api.forBudget(B);
    server.budget.updateAccount = (id: string, body: UpdateAccountRequest) => { sent.push(body); return real.updateAccount(id, body); };
    const before = (await account('mortgage'))?.loan;
    const closed = await pickFor('mortgage');
    expect(box().getByText(LOAN_NOTE)).toBeTruthy();
    expect(box().queryByText(/entered by hand/)).toBeNull();
    // Its rows are already here, so the start date begins at today, not at the first of the month.
    expect((box().getByLabelText('Start date') as HTMLInputElement).value).toBe(toIso(today()));
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(sent).toEqual([{ name: 'Home loan' }]);
    expect(await account('mortgage')).toMatchObject({ bankFeed: { state: 'working' }, loan: before });
  });

  /** Add an account, its kind changed to a loan, a bank account chosen for it. */
  const addLoan = async () => {
    const closed = await open({ mode: 'add', budgetId: B });
    await screen.findByRole('group', { name: 'Bank feed' });
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Car loan' } });
    fireEvent.change(screen.getByLabelText('Kind of account'), { target: { value: 'loan' } });
    await waitFor(() => expect(optionTexts()).toContain(WAIT_LIST));
    choose(WAIT_LIST);
    return closed;
  };
  const enter = (label: string, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } });

  it('is there while a loan is being added, and adds it with its terms and its feed in one request', async () => {
    const closed = await addLoan();
    expect(box().getByText(/^The starting balance comes from the bank/)).toBeTruthy();
    expect(screen.queryByLabelText('Amount owing today')).toBeNull();
    enter('Interest rate, % a year', '5.50'); enter('Repayment', '500'); enter('Next repayment', '2026-12-21');
    fireEvent.click(screen.getByRole('button', { name: 'Add account' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(server.calls.filter((c) => ['createAccount', 'updateAccount', 'linkBank'].includes(c))).toEqual(['createAccount']);
    const made = (await server.api.forBudget(B).listAccounts()).find((a) => a.name === 'Car loan');
    expect(made).toMatchObject({ group: 'loan', bankFeed: { state: 'working' }, loan: { rateBasisPoints: 550, repaymentCents: 50000, nextDue: '2026-12-21' } });
    expect(made?.balanceCents).toBeLessThan(0);
  });

  it('asks for the loan’s terms before adding it with a feed', async () => {
    await addLoan();
    fireEvent.click(screen.getByRole('button', { name: 'Add account' }));
    expect(await screen.findByText('Enter the rate, the repayment and the next repayment date')).toBeTruthy();
    expect(server.calls).not.toContain('createAccount');
  });

  it('comes back to adding a loan after connecting a bank from it', async () => {
    await open({ mode: 'add', budgetId: B });
    await screen.findByRole('group', { name: 'Bank feed' });
    fireEvent.change(screen.getByLabelText('Kind of account'), { target: { value: 'loan' } });
    await waitFor(() => expect(optionTexts()).toContain('Connect a bank…'));
    choose('Connect a bank…');
    await waitFor(() => expect(server.left).toEqual([`/b/${B}/budget?bankFeedFor=new-loan&bankFeed=connected`]));
  });

  it('keeps the words for rows entered by hand on a cash account', async () => {
    await pickFor('bills');
    expect(box().getByText(/Transactions typed here that the bank also sends will show twice\.$/)).toBeTruthy();
    expect(box().queryByText(/Choose a date after your last transaction/)).toBeNull();
    // Owner, 19 December 2026: today, not the first of the month, so a new budget starts from what is there now and
    // does not open with a month of transactions to categorise (Move the start date earlier brings history in).
    expect((box().getByLabelText('Start date') as HTMLInputElement).value).toBe(toIso(today()));
  });

  it('says the starting balance comes from the bank on a loan with no rows', async () => {
    const made = await server.api.forBudget(B).createAccount({ name: 'Car loan', group: 'loan', openingCents: 0, asAt: '2026-12-01',
      loan: { rateBasisPoints: 550, repaymentCents: 50000, frequency: 'monthly', nextDue: '2026-12-21', offsetAccountId: null } });
    await pickFor(made.id);
    expect(box().getByText(/^The starting balance comes from the bank/)).toBeTruthy();
    expect(box().queryByText(LOAN_NOTE)).toBeNull();
  });

  it('links an imported loan with no terms yet without asking for them', async () => {
    const real = server.api.forBudget(B);
    server.budget.listAccounts = async () => (await real.listAccounts()).map((a) => (a.id === 'mortgage' ? { ...a, loan: null } : a));
    const sent: unknown[] = [];
    server.budget.updateAccount = (id: string, body: UpdateAccountRequest) => { sent.push(body); return real.updateAccount(id, body); };
    const closed = await pickFor('mortgage');
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect((qc.getQueryData(keys.accounts(B)) as Account[]).find((a) => a.id === 'mortgage')?.loan).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(sent).toEqual([{ name: 'Home loan' }]);
  });

  it('is not there for a member', async () => {
    start({}, 'member');
    await open({ mode: 'edit', id: 'mortgage' });
    expect(await screen.findByLabelText('Name')).toBeTruthy();
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(screen.queryByRole('group', { name: 'Bank feed' })).toBeNull();
  });
});

describe('moving a linked account’s start date earlier', () => {
  const startBox = () => box().queryByLabelText('Start date') as HTMLInputElement | null;
  const ownBox = () => box().getByLabelText('Start date') as HTMLInputElement;
  /** The server's answer to the move, with the link as the account list has it. */
  const answer = (added: number, startDate: string) => async () => {
    const view = (await account('everyday'))?.bankFeed;
    return { link: { ...view, startDate }, added, startingBalance: added ? 'moved' : 'unchanged' };
  };

  it('shows the link’s start date while working or not updating, and not on a stopped feed', async () => {
    await open({ mode: 'edit', id: 'everyday' });
    await screen.findByRole('group', { name: 'Bank feed' });
    expect(startBox()?.value).toBe(`${toIso(today()).slice(0, 8)}01`);
    cleanup();
    start({ bankFeedLinks: { everydayLink: 'notUpdating' } });
    await open({ mode: 'edit', id: 'everyday' });
    await screen.findByRole('group', { name: 'Bank feed' });
    expect(startBox()).not.toBeNull();
    cleanup();
    start({ bankFeedLinks: { everydayConnection: 'reconnectNeeded' } });
    await open({ mode: 'edit', id: 'everyday' });
    await screen.findByRole('group', { name: 'Bank feed' });
    expect(startBox()).toBeNull();
  });

  it('sends the move after the account’s own change when the date was changed, and words the toast from the answer', async () => {
    server.budget.moveBankStart = answer(3, '2026-11-15');
    const closed = await open({ mode: 'edit', id: 'everyday' });
    await screen.findByRole('group', { name: 'Bank feed' });
    fireEvent.change(ownBox(), { target: { value: '2026-11-15' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(server.calls.filter((c) => c === 'updateAccount' || c === 'moveBankStart')).toEqual(['updateAccount', 'moveBankStart']);
    expect((await screen.findByText('3 transactions brought in from 15 November 2026.')).id).toBe('toast');
  });

  it('says when there was nothing to bring in, and one transaction in the singular', async () => {
    server.budget.moveBankStart = answer(0, '2026-11-15');
    const closed = await open({ mode: 'edit', id: 'everyday' });
    await screen.findByRole('group', { name: 'Bank feed' });
    fireEvent.change(ownBox(), { target: { value: '2026-11-15' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(await screen.findByText('No transactions to bring in from 15 November 2026.')).toBeTruthy();
    cleanup();
    server.budget.moveBankStart = answer(1, '2026-11-20');
    await open({ mode: 'edit', id: 'everyday' });
    await screen.findByRole('group', { name: 'Bank feed' });
    fireEvent.change(ownBox(), { target: { value: '2026-11-20' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    expect(await screen.findByText('1 transaction brought in from 20 November 2026.')).toBeTruthy();
  });

  it('sends no move when the date was not changed', async () => {
    const closed = await open({ mode: 'edit', id: 'everyday' });
    await screen.findByRole('group', { name: 'Bank feed' });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(server.calls).not.toContain('moveBankStart');
  });

  it('a refused move says the account was saved, shows the server’s words in the box and keeps the date', async () => {
    const closed = await open({ mode: 'edit', id: 'everyday' });
    await screen.findByRole('group', { name: 'Bank feed' });
    fireEvent.change(ownBox(), { target: { value: '2026-11-15' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    // The household's Everyday holds rows from before its feed started: the invented server refuses as the real one does.
    expect((await box().findByRole('alert')).textContent)
      .toBe('Everyday saved, but the start date was not moved: This account has its own starting balance or transactions from before its bank feed started, so the start date cannot move earlier.');
    expect(closed).not.toHaveBeenCalled();
    expect(startBox()?.value).toBe('2026-11-15');
  });
});

describe('a bank feed step with no answer', () => {
  it('a move that gets no answer says the start date may not have moved, and keeps the dialog open', async () => {
    server.budget.moveBankStart = () => Promise.reject(new TypeError('Failed to fetch'));
    const closed = await open({ mode: 'edit', id: 'everyday' });
    await screen.findByRole('group', { name: 'Bank feed' });
    fireEvent.change(box().getByLabelText('Start date'), { target: { value: '2026-11-15' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    expect((await box().findByRole('alert')).textContent)
      .toBe('Everyday saved, but the start date may not have moved: Could not reach the server. Try again.');
    expect(closed).not.toHaveBeenCalled();
  });

  it('a link that gets no answer says the new bank account may not have been linked', async () => {
    server.budget.linkBank = () => Promise.reject(new TypeError('Failed to fetch'));
    await open({ mode: 'edit', id: 'bills' });
    await screen.findByRole('group', { name: 'Bank feed' });
    fireEvent.focus(picker());
    await waitFor(() => expect(optionTexts()).toContain('Example Bank · Bills Saver · ••4410'));
    choose('Example Bank · Bills Saver · ••4410');
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    expect((await box().findByRole('alert')).textContent)
      .toBe('Bills account saved, but the new bank account may not have been linked: Could not reach the server. Try again.');
  });
});

describe('after a return that says connected, while the bank lists no accounts', () => {
  const WAITING = 'Waiting for the bank to list its accounts…';
  const EMPTY = 'No bank accounts to choose yet. Connect a bank to list its accounts.';
  const reads = () => server.calls.filter((c) => c === 'listBankAccounts').length;
  /** Fake timers that still let the fixture server answer; always run before switching back (AGENTS). */
  async function withFakeTimers(body: () => Promise<void>) {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      await body();
    } finally {
      await vi.advanceTimersByTimeAsync(60_000);
      vi.useRealTimers();
    }
  }

  it('reads the list again every 3 seconds, saying it is waiting, until the accounts come', async () => {
    start({ bankFeedLinks: { emptyListReads: 2 } });
    await withFakeTimers(async () => {
      await open({ mode: 'add', budgetId: B }, { connected: true, error: null });
      await screen.findByRole('group', { name: 'Bank feed' });
      expect(await box().findByText(WAITING)).toBeTruthy();
      expect(box().queryByText(EMPTY)).toBeNull();
      expect(reads()).toBe(1);
      await vi.advanceTimersByTimeAsync(3000);
      await waitFor(() => expect(reads()).toBe(2));
      expect(box().getByText(WAITING)).toBeTruthy();
      await vi.advanceTimersByTimeAsync(3000);
      await waitFor(() => expect(optionTexts()).toContain('Example Bank · Bills Saver · ••4410'));
      expect(box().queryByText(WAITING)).toBeNull();
      const settled = reads();
      await vi.advanceTimersByTimeAsync(9000);
      expect(reads()).toBe(settled);
    });
  });

  it('stops after 30 seconds and shows the empty-list note', async () => {
    start({ bankFeedLinks: { emptyListReads: 1000 } });
    await withFakeTimers(async () => {
      await open({ mode: 'add', budgetId: B }, { connected: true, error: null });
      await screen.findByRole('group', { name: 'Bank feed' });
      expect(await box().findByText(WAITING)).toBeTruthy();
      await vi.advanceTimersByTimeAsync(31_000);
      expect(await box().findByText(EMPTY)).toBeTruthy();
      expect(box().queryByText(WAITING)).toBeNull();
      const atEnd = reads();
      expect(atEnd).toBeGreaterThanOrEqual(10);
      expect(atEnd).toBeLessThanOrEqual(12);
      await vi.advanceTimersByTimeAsync(9000);
      expect(reads()).toBe(atEnd);
    });
  });

  it('a refused read ends the waiting and shows its words', async () => {
    let n = 0;
    server.budget.listBankAccounts = () => (n++ === 0 ? Promise.resolve([]) : Promise.reject(new ApiError(409, BUSY, null, 'bank_feed_busy')));
    await withFakeTimers(async () => {
      await open({ mode: 'add', budgetId: B }, { connected: true, error: null });
      await screen.findByRole('group', { name: 'Bank feed' });
      expect(await box().findByText(WAITING)).toBeTruthy();
      await vi.advanceTimersByTimeAsync(3000);
      expect((await box().findByText(BUSY)).getAttribute('role')).toBe('alert');
      expect(box().queryByText(WAITING)).toBeNull();
      const after = reads();
      await vi.advanceTimersByTimeAsync(9000);
      expect(reads()).toBe(after);
    });
  });

  it('does not read again without a connected return', async () => {
    start({ bankFeedLinks: { emptyListReads: 1000 } });
    await withFakeTimers(async () => {
      await open({ mode: 'add', budgetId: B });
      await screen.findByRole('group', { name: 'Bank feed' });
      expect(await box().findByText(EMPTY)).toBeTruthy();
      await vi.advanceTimersByTimeAsync(9000);
      expect(reads()).toBe(1);
      expect(box().queryByText(WAITING)).toBeNull();
    });
  });
});

describe('saving an edit with a bank feed change', () => {
  /** An account fed from the bank that holds no transactions, so its kind may change. */
  async function linkedAndEmpty(): Promise<string> {
    const b = server.api.forBudget(B);
    const made = await b.createAccount({ name: 'Spare cash', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    const saver = (await b.listBankAccounts()).find((c) => c.name === 'Bills Saver');
    if (!saver) throw new Error('no saver');
    await b.linkBank(made.id, { connectionId: saver.connectionId, bankAccountId: saver.bankAccountId, startDate: '2026-12-01' });
    for (const t of (await b.getRegister(made.id, { includeReconciled: true })).transactions) await b.deleteTransaction(t.id);
    return made.id;
  }

  it('stops the feed first, so None and a change of kind save together', async () => {
    const id = await linkedAndEmpty();
    const closed = await open({ mode: 'edit', id });
    await screen.findByRole('group', { name: 'Bank feed' });
    choose('None');
    fireEvent.change(screen.getByLabelText('Kind of account'), { target: { value: 'credit' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(server.calls.filter((c) => c === 'unlinkBank' || c === 'updateAccount')).toEqual(['unlinkBank', 'updateAccount']);
    expect(await account(id)).toMatchObject({ group: 'credit', bankFeed: null });
  });

  it('a refused stop saves nothing and shows the server’s words in the box', async () => {
    server.budget.unlinkBank = refuse(409, BUSY, 'bank_feed_busy');
    const closed = await open({ mode: 'edit', id: 'everyday' });
    await screen.findByRole('group', { name: 'Bank feed' });
    choose('None');
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    expect((await box().findByRole('alert')).textContent).toBe(BUSY);
    expect(server.calls).not.toContain('updateAccount');
    expect(closed).not.toHaveBeenCalled();
  });

  it('says the feed was stopped when the account’s own change is then refused, and keeps the dialog open', async () => {
    server.budget.updateAccount = refuse(400, 'That name is too long.');
    const closed = await open({ mode: 'edit', id: 'everyday' });
    await screen.findByRole('group', { name: 'Bank feed' });
    choose('None');
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    expect((await screen.findByText('The bank feed was stopped, but Everyday was not saved: That name is too long.')).getAttribute('role')).toBe('alert');
    expect(closed).not.toHaveBeenCalled();
    expect(await account('everyday')).toMatchObject({ bankFeed: null });
  });

  it('says the account was saved when the link is then refused, keeping the choice', async () => {
    server.budget.linkBank = refuse(409, BUSY, 'bank_feed_busy');
    const closed = await open({ mode: 'edit', id: 'bills' });
    await screen.findByRole('group', { name: 'Bank feed' });
    fireEvent.focus(picker());
    await waitFor(() => expect(optionTexts()).toContain('Example Bank · Bills Saver · ••4410'));
    choose('Example Bank · Bills Saver · ••4410');
    const chosen = picker().value;
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    expect((await box().findByRole('alert')).textContent).toBe(`Bills account saved, but the bank feed was not changed: ${BUSY}`);
    expect(closed).not.toHaveBeenCalled();
    expect(picker().value).toBe(chosen);
  });

  it('says the old feed was stopped when a replacement link is refused', async () => {
    start({ bankFeedLinks: { everydayLink: 'noLongerShared' } });
    server.budget.linkBank = refuse(409, BUSY, 'bank_feed_busy');
    await open({ mode: 'edit', id: 'everyday' });
    await screen.findByRole('group', { name: 'Bank feed' });
    fireEvent.focus(picker());
    await waitFor(() => expect(optionTexts()).toContain('Example Bank · Bills Saver · ••4410'));
    choose('Example Bank · Bills Saver · ••4410');
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    expect((await screen.findByText(`Everyday saved and its bank feed stopped, but the new bank account was not linked: ${BUSY}`)).getAttribute('role')).toBe('alert');
  });

  it('an existing account says nothing about loading until the box is used, then says please wait', async () => {
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    server.budget.listBankAccounts = async () => { await held; return []; };
    try {
      await open({ mode: 'edit', id: 'bills' });
      await screen.findByRole('group', { name: 'Bank feed' });
      expect(optionTexts()).toEqual(['None', 'Connect a bank…']);
      fireEvent.mouseDown(picker());
      await waitFor(() => expect(optionTexts()).toEqual(['None', LOADING, 'Connect a bank…']));
    } finally {
      release();
    }
    await waitFor(() => expect(optionTexts()).toEqual(['None', 'Connect a bank…']));
  });

  it('renaming an account with no feed reads no bank accounts', async () => {
    const closed = await open({ mode: 'edit', id: 'bills' });
    await screen.findByRole('group', { name: 'Bank feed' });
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Bills' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(server.calls).not.toContain('listBankAccounts');
  });
});
