import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import type { Api } from '../api/api';
import type { FixtureOptions } from '../api/fixtures';
import type { CreateAccountRequest, UpdateAccountRequest } from '../api/types';

// What was typed in the account dialog survives the trip to openfeed (docs/SPEC.md 4.18, "Web client"): the whole app against
// the invented server, left by Connect a bank… and opened again at the address openfeed sends the browser back to. Leaving is
// captured, and each opening of the app is a fresh page; only the browser's session storage lives from one to the next.
const server = vi.hoisted(() => ({ api: null as unknown as Api, left: [] as string[], budget: {} as Record<string, unknown> }));
vi.mock('../api', async (importOriginal) => (await import('../testApi')).servedApi(importOriginal, server));
vi.mock('../bankFeed/leave', () => ({ leaveFor: (url: string) => { server.left.push(url); } }));

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../api/fixtures');
const { openApp } = await import('../testApp');
const { ApiError } = await import('../api/api');
const { today } = await import('../clock');
const { toIso } = await import('../dates');

const B = FIXTURE_BUDGET_ID;
const PAGE = `/b/${B}/accounts/bills`;
const KEY = `account-form:${B}`;
const OPENFEED = 'https://openfeed.example/authorize';
const SAVER = 'Example Bank · Bills Saver · ••4410';
const READY: FixtureOptions['bankFeed'] = { keys: 'ready', clientId: 'app-3f6c2a9e-0b41-4d7a-9c55-1e8f20d4b7a6', appId: '3f6c2a9e-0b41-4d7a-9c55-1e8f20d4b7a6' };

let returnTo = '';
let created: CreateAccountRequest[] = [];
let updated: UpdateAccountRequest[] = [];
const home = () => server.api.forBudget(B);

beforeEach(() => {
  sessionStorage.clear();
  server.api = createFixtureApi({ signedIn: true, viewer: 'admin', bankFeed: READY });
  server.left = [];
  returnTo = '';
  created = [];
  updated = [];
  server.budget = {
    connectBank: (body: { returnTo: string }) => { returnTo = body.returnTo; return Promise.resolve({ authorizationUrl: OPENFEED }); },
    createAccount: (body: CreateAccountRequest) => { created.push(body); return home().createAccount(body); },
    updateAccount: (id: string, body: UpdateAccountRequest) => { updated.push(body); return home().updateAccount(id, body); },
  };
});
afterEach(() => { cleanup(); vi.restoreAllMocks(); localStorage.clear(); });

const box = (label: string) => screen.getByLabelText(label) as HTMLInputElement;
const enter = (label: string, value: string) => fireEvent.change(box(label), { target: { value } });
const feed = () => within(screen.getByRole('group', { name: 'Bank feed' }));
const picker = () => feed().getByLabelText('Bank account') as HTMLSelectElement;
const optionTexts = () => Array.from(picker().options).map((o) => o.textContent);
function choose(text: string) {
  const option = Array.from(picker().options).find((o) => o.textContent === text);
  if (!option) throw new Error(`no option ${text}`);
  fireEvent.change(picker(), { target: { value: option.value } });
}
/** Add account, from the side panel. */
async function add() {
  const button = await screen.findByRole('button', { name: '+ Add account' }) as HTMLButtonElement;
  await waitFor(() => expect(button.disabled).toBe(false));
  fireEvent.click(button);
  await screen.findByRole('group', { name: 'Bank feed' });
}
/** An account's dialog, from its row in the side panel. */
async function edit(name: RegExp, dialog: string) {
  fireEvent.contextMenu(await screen.findByRole('link', { name }));
  await screen.findByRole('dialog', { name: dialog });
  await screen.findByRole('group', { name: 'Bank feed' });
}
/** The page goes as a browser takes one away: whole, with nothing in it told, so what it kept stays. */
function gone() {
  const copy = Object.entries(sessionStorage) as [string, string][];
  cleanup();
  for (const [key, value] of copy) sessionStorage.setItem(key, value);
}
/** Connect a bank…, and the page is gone. */
async function leave() {
  const before = server.left.length;
  choose('Connect a bank…');
  await waitFor(() => expect(server.left).toHaveLength(before + 1));
  gone();
}
/** The page openfeed sends the browser back to. */
async function comeBack(said = 'bankFeed=connected', dialog = 'Add an account') {
  openApp(`${returnTo}&${said}`);
  await screen.findByRole('dialog', { name: dialog });
  await screen.findByRole('group', { name: 'Bank feed' });
}
/** The offset accounts are listed once the budget's accounts have been read. */
const offsetListed = () => waitFor(() => expect(Array.from((screen.getByLabelText('Linked offset account') as HTMLSelectElement).options, (o) => o.value)).toContain('offset'));
const press = (name: string) => fireEvent.click(screen.getByRole('button', { name }));

describe('what was typed in the account dialog, after connecting a bank from it', () => {
  it('is all there on a new cash account, stays when a bank account is picked, and is saved', async () => {
    openApp(PAGE);
    await add();
    enter('Name', 'Holiday money');
    enter('Balance today', '120.50');
    enter('As at', '2026-12-03');
    expect(sessionStorage.getItem(KEY)).toBeNull(); // Kept only on leaving, never while typing.
    await leave();

    await comeBack();
    expect(box('Name').value).toBe('Holiday money');
    expect(box('Kind of account').value).toBe('cash');
    expect(box('Balance today').value).toBe('120.50');
    expect(box('As at').value).toBe('2026-12-03');
    expect(feed().getByRole('status').textContent).toBe('Bank connected. Choose one of its accounts below.');
    await waitFor(() => expect(document.activeElement).toBe(picker()));
    await waitFor(() => expect(optionTexts()).toContain(SAVER));
    choose(SAVER);
    expect(box('Name').value).toBe('Holiday money');
    // None again: the figure typed before leaving is still there, as it would be without the trip.
    choose('None');
    expect(box('Balance today').value).toBe('120.50');
    choose(SAVER);
    press('Add account');
    await waitFor(() => expect(created).toHaveLength(1));
    expect(created[0]).toMatchObject({ name: 'Holiday money', group: 'cash', asAt: '2026-12-03', bankLink: { startDate: toIso(today()) } });
  });

  it('is kept with the kind and the tick of a card in credit', async () => {
    openApp(PAGE);
    await add();
    enter('Name', 'New card');
    enter('Kind of account', 'credit');
    fireEvent.click(screen.getByLabelText(/^The card is in credit/));
    enter('Amount in credit', '15');
    await leave();
    await comeBack();
    expect(box('Kind of account').value).toBe('credit');
    expect(box('Name').value).toBe('New card');
    expect((screen.getByLabelText(/^The card is in credit/) as HTMLInputElement).checked).toBe(true);
    expect(box('Amount in credit').value).toBe('15');
  });

  it('is all there on a new loan, its terms included, and adds it with its feed', async () => {
    openApp(PAGE);
    await add();
    enter('Name', 'Car loan');
    enter('Kind of account', 'loan');
    enter('Interest rate, % a year', '6.25');
    enter('Repayment', '500');
    enter('How often', 'fortnightly');
    enter('Next repayment', '2026-12-21');
    await offsetListed();
    enter('Linked offset account', 'offset');
    await leave();
    expect(returnTo).toBe(`${PAGE}?bankFeedFor=new-loan`);

    await comeBack();
    expect(box('Name').value).toBe('Car loan');
    expect(box('Kind of account').value).toBe('loan');
    expect(box('Interest rate, % a year').value).toBe('6.25');
    expect(box('Repayment').value).toBe('500');
    expect(box('How often').value).toBe('fortnightly');
    expect(box('Next repayment').value).toBe('2026-12-21');
    await waitFor(() => expect(box('Linked offset account').value).toBe('offset'));
    await waitFor(() => expect(optionTexts()).toContain(SAVER));
    choose(SAVER);
    press('Add account');
    await waitFor(() => expect(created).toHaveLength(1));
    expect(created[0]).toMatchObject({
      name: 'Car loan', group: 'loan', loan: { rateBasisPoints: 625, repaymentCents: 50000, frequency: 'fortnightly', nextDue: '2026-12-21', offsetAccountId: 'offset' },
    });
  });

  it('shows and sends no offset account that was closed meanwhile', async () => {
    openApp(PAGE);
    await add();
    enter('Name', 'Car loan');
    enter('Kind of account', 'loan');
    enter('Interest rate, % a year', '6.25'); enter('Repayment', '500'); enter('Next repayment', '2026-12-21');
    await offsetListed();
    enter('Linked offset account', 'offset');
    await leave();
    const real = home();
    server.budget.listAccounts = async () => (await real.listAccounts()).map((a) => (a.id === 'offset' ? { ...a, isClosed: true } : a));
    await comeBack();
    await waitFor(() => expect(Array.from((screen.getByLabelText('Linked offset account') as HTMLSelectElement).options)).toHaveLength(3));
    expect(box('Linked offset account').value).toBe('');
    press('Add account');
    await waitFor(() => expect(created).toHaveLength(1));
    expect(created[0]?.loan?.offsetAccountId).toBeNull();
  });

  it('keeps an existing account’s changed name and the start date chosen for its feed', async () => {
    openApp(PAGE);
    await edit(/^Bills account/, 'Edit Bills account');
    enter('Name', 'Bills and rent');
    fireEvent.focus(picker());
    await waitFor(() => expect(optionTexts()).toContain(SAVER));
    choose(SAVER);
    enter('Start date', '2026-12-05');
    await leave();
    await comeBack('bankFeed=connected', 'Edit Bills account');
    expect(box('Name').value).toBe('Bills and rent');
    // The bank account itself is never kept: it is chosen again from the list.
    expect(picker().value).toBe('');
    await waitFor(() => expect(optionTexts()).toContain(SAVER));
    choose(SAVER);
    expect(box('Start date').value).toBe('2026-12-05');
  });

  it('keeps a linked account’s own changed start date when its feed stops while the dialog is open', async () => {
    server.api = createFixtureApi({ signedIn: true, viewer: 'admin', bankFeed: READY, bankFeedLinks: { syncStops: 'reconnectNeeded' } });
    openApp(PAGE);
    await edit(/^Everyday/, 'Edit Everyday');
    const was = box('Start date').value;
    expect(was).not.toBe('2026-10-01');
    enter('Start date', '2026-10-01');
    fireEvent.click(screen.getByRole('button', { name: 'Sync now' }));
    const reconnect = await screen.findByRole('button', { name: 'Reconnect' });
    expect(screen.queryByLabelText('Start date')).toBeNull();
    fireEvent.click(reconnect);
    await waitFor(() => expect(server.left).toHaveLength(1));
    gone();
    // The bank is connected again, so the feed works when the browser comes back.
    server.api = createFixtureApi({ signedIn: true, viewer: 'admin', bankFeed: READY });
    await comeBack('bankFeed=connected', 'Edit Everyday');
    expect(box('Start date').value).toBe('2026-10-01');
  });

  it('never sends a name changed elsewhere meanwhile back to what it was, when only another field was changed here', async () => {
    const spare = await home().createAccount({ name: 'Spare cash', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    for (const t of (await home().getRegister(spare.id, { includeReconciled: true })).transactions) await home().deleteTransaction(t.id);
    openApp(PAGE);
    await edit(/^Spare cash/, 'Edit Spare cash');
    enter('Kind of account', 'credit');
    await leave();
    await home().updateAccount(spare.id, { name: 'Renamed elsewhere' });

    await comeBack('bankFeed=connected', 'Edit Renamed elsewhere');
    expect(box('Name').value).toBe('Renamed elsewhere');
    expect(box('Kind of account').value).toBe('credit');
    press('Save changes');
    await waitFor(() => expect(updated).toHaveLength(1));
    expect(updated[0]).toEqual({ name: 'Renamed elsewhere', group: 'credit' });
  });

  it('leaves the kind alone when the account gained transactions meanwhile, as it can no longer change', async () => {
    const spare = await home().createAccount({ name: 'Spare cash', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    for (const t of (await home().getRegister(spare.id, { includeReconciled: true })).transactions) await home().deleteTransaction(t.id);
    openApp(PAGE);
    await edit(/^Spare cash/, 'Edit Spare cash');
    enter('Name', 'Spare');
    enter('Kind of account', 'loan');
    await leave();
    const real = home();
    server.budget.listAccounts = async () => (await real.listAccounts()).map((a) => (a.id === spare.id ? { ...a, hasTransactions: true } : a));
    await comeBack('bankFeed=connected', 'Edit Spare cash');
    expect(box('Name').value).toBe('Spare');
    expect(box('Kind of account').value).toBe('cash');
    press('Save changes');
    await waitFor(() => expect(updated).toHaveLength(1));
    expect(updated[0]).toEqual({ name: 'Spare' });
  });

  it('is there after a return that says the bank was not connected', async () => {
    openApp(PAGE);
    await add();
    enter('Name', 'Holiday money');
    await leave();
    await comeBack('bankFeedError=declined');
    expect(feed().getByRole('alert').textContent).toBe('Bank not connected. Nothing changed.');
    expect(box('Name').value).toBe('Holiday money');
    expect(sessionStorage.getItem(KEY)).toBeNull();
  });

  it('is there after a second trip from the dialog the first one reopened', async () => {
    openApp(PAGE);
    await add();
    enter('Name', 'Holiday money');
    await leave();
    await comeBack('bankFeedError=declined');
    enter('Balance today', '80');
    await leave();
    await comeBack();
    expect(box('Name').value).toBe('Holiday money');
    expect(box('Balance today').value).toBe('80');
  });

  it('holds what was typed while Connect was on its way, and the kind of the address it left with', async () => {
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    server.budget.connectBank = async (body: { returnTo: string }) => { returnTo = body.returnTo; await held; return { authorizationUrl: OPENFEED }; };
    openApp(PAGE);
    await add();
    enter('Kind of account', 'credit');
    try {
      choose('Connect a bank…');
      enter('Name', 'Typed late');
      enter('Kind of account', 'loan');
    } finally { release(); }
    await waitFor(() => expect(server.left).toHaveLength(1));
    gone();
    await comeBack();
    expect(box('Name').value).toBe('Typed late');
    expect(box('Kind of account').value).toBe('credit');
  });

  it.each(['Add account', 'Cancel'])('is not kept, and the page not left, when %s was pressed before Connect answered', async (press) => {
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    server.budget.connectBank = async () => { await held; return { authorizationUrl: OPENFEED }; };
    openApp(PAGE);
    await add();
    enter('Name', 'Holiday money');
    enter('Balance today', '120.50');
    try {
      choose('Connect a bank…');
      fireEvent.click(screen.getByRole('button', { name: press }));
      await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    } finally { await act(async () => { release(); await held; }); }
    expect(server.left).toEqual([]);
    expect(sessionStorage.getItem(KEY)).toBeNull();
    expect(created).toHaveLength(press === 'Cancel' ? 0 : 1);
  });

  it.each(['Add account', 'Cancel'])('is dropped when %s is pressed after Connect answered, before the page has gone', async (press) => {
    openApp(PAGE);
    await add();
    enter('Name', 'Holiday money');
    enter('Balance today', '120.50');
    choose('Connect a bank…');
    await waitFor(() => expect(server.left).toHaveLength(1));
    expect(sessionStorage.getItem(KEY)).not.toBeNull();
    fireEvent.click(screen.getByRole('button', { name: press }));
    expect(sessionStorage.getItem(KEY)).toBeNull();
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(sessionStorage.getItem(KEY)).toBeNull();
  });

  it('is not kept while a save is on its way, and a refused save leaves the dialog able to connect', async () => {
    let refuse: () => void = () => undefined, release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    server.budget.connectBank = async () => { await held; return { authorizationUrl: OPENFEED }; };
    server.budget.createAccount = () => new Promise((_, no) => { refuse = () => no(new ApiError(409, 'No.')); });
    openApp(PAGE);
    await add();
    enter('Name', 'Holiday money');
    choose('Connect a bank…');
    fireEvent.click(screen.getByRole('button', { name: 'Add account' }));
    await act(async () => { release(); await held; });
    expect(server.left).toEqual([]);
    expect(sessionStorage.getItem(KEY)).toBeNull();
    act(() => refuse());
    await waitFor(() => expect((screen.getByRole('button', { name: 'Add account' }) as HTMLButtonElement).disabled).toBe(false));
    choose('Connect a bank…');
    await waitFor(() => expect(server.left).toHaveLength(1));
  });
});

describe('the kept copy of the account dialog', () => {
  /** Leaves from a new cash account named Holiday money. */
  async function trip() {
    openApp(PAGE);
    await add();
    enter('Name', 'Holiday money');
    await leave();
    expect(sessionStorage.getItem(KEY)).not.toBeNull();
  }

  it('holds only the fields that were changed: nothing of the server’s, no bank account and no address', async () => {
    openApp(PAGE);
    await add();
    await waitFor(() => expect(optionTexts()).toContain(SAVER));
    enter('Name', 'Holiday money');
    choose(SAVER);
    await leave();
    const { savedAt, ...rest } = JSON.parse(sessionStorage.getItem(KEY) ?? '{}') as Record<string, unknown>;
    expect(typeof savedAt).toBe('number');
    expect(rest).toEqual({ v: 1, target: 'new-cash', form: { name: 'Holiday money' } });
  });

  it('is used once: a reload shows no dialog, and Add account starts empty', async () => {
    await trip();
    await comeBack();
    expect(box('Name').value).toBe('Holiday money');
    expect(sessionStorage.getItem(KEY)).toBeNull();
    press('Cancel');
    await add();
    expect(box('Name').value).toBe('');
    cleanup();
    openApp(PAGE);
    await add();
    expect(box('Name').value).toBe('');
  });

  it('is dropped, never shown, when the person came back by another road', async () => {
    await trip();
    openApp(PAGE);
    await screen.findByRole('button', { name: '+ Add account' });
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(sessionStorage.getItem(KEY)).toBeNull();
    cleanup();
    await comeBack();
    expect(box('Name').value).toBe('');
  });

  it('is dropped by a return for another dialog, or for none', async () => {
    await trip();
    openApp(`${PAGE}?bankFeedFor=bills&bankFeed=connected`);
    await screen.findByRole('dialog', { name: 'Edit Bills account' });
    expect(box('Name').value).toBe('Bills account');
    expect(sessionStorage.getItem(KEY)).toBeNull();
    cleanup();
    await trip();
    openApp(`${PAGE}?bankFeedError=state_invalid`);
    expect(await screen.findByText('That connection attempt expired or was already used. Connect again.')).toBeTruthy();
    expect(sessionStorage.getItem(KEY)).toBeNull();
  });

  it('is dropped once it is more than an hour old', async () => {
    await trip();
    const copy = JSON.parse(sessionStorage.getItem(KEY) ?? '{}') as { savedAt: number };
    sessionStorage.setItem(KEY, JSON.stringify({ ...copy, savedAt: copy.savedAt - 3_600_001 }));
    await comeBack();
    expect(box('Name').value).toBe('');
    expect(sessionStorage.getItem(KEY)).toBeNull();
  });

  it('is not made when connecting is refused or the address is not one to go to', async () => {
    openApp(PAGE);
    await add();
    enter('Name', 'Holiday money');
    server.budget.connectBank = () => Promise.resolve({ authorizationUrl: 'http://openfeed.example/authorize' });
    choose('Connect a bank…');
    expect((await feed().findByRole('alert')).textContent).toBe('openfeed’s address was not secure, so nothing was opened. Try again.');
    expect(sessionStorage.getItem(KEY)).toBeNull();
    server.budget.connectBank = () => Promise.reject(new ApiError(409, 'Set up the bank feed in Settings first.', null, 'bank_feed_not_set_up'));
    choose('Connect a bank…');
    expect(await feed().findByText('Set up the bank feed in Settings first.')).toBeTruthy();
    expect(sessionStorage.getItem(KEY)).toBeNull();
    expect(server.left).toEqual([]);
  });

  it('a browser that refuses storage still leaves and comes back, to an empty dialog', async () => {
    const refuse = (real: (this: Storage, key: string, ...rest: never[]) => unknown) => function (this: Storage, key: string, ...rest: never[]) {
      if (key.startsWith('account-form:')) throw new DOMException('refused', 'SecurityError');
      return real.call(this, key, ...rest);
    };
    for (const method of ['getItem', 'setItem', 'removeItem'] as const) {
      vi.spyOn(Storage.prototype, method).mockImplementation(refuse(Storage.prototype[method] as never) as never);
    }
    openApp(PAGE);
    await add();
    enter('Name', 'Holiday money');
    enter('Kind of account', 'credit');
    await leave();
    await comeBack();
    expect(box('Name').value).toBe('');
    expect(box('Kind of account').value).toBe('credit');
  });

  it('a page the browser kept whole and shows again drops the copy, keeps the dialog as it was and can connect again', async () => {
    openApp(PAGE);
    await add();
    enter('Name', 'Holiday money');
    choose('Connect a bank…');
    await waitFor(() => expect(server.left).toHaveLength(1));
    expect(sessionStorage.getItem(KEY)).not.toBeNull();
    act(() => { window.dispatchEvent(new PageTransitionEvent('pageshow', { persisted: true })); });
    expect(sessionStorage.getItem(KEY)).toBeNull();
    expect(box('Name').value).toBe('Holiday money');
    choose('Connect a bank…');
    await waitFor(() => expect(server.left).toHaveLength(2));
  });
});
