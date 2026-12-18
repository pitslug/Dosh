import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import type { BankFeed } from '../../api/types';
import type { FixtureOptions } from '../../api/fixtures';

// The section runs against the invented server, fresh for each test.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi } = await import('../../api/fixtures');
const { ToastProvider } = await import('../../ui/Toast');
const { UndoProvider } = await import('../../shell/UndoProvider');
const { SettingsPage } = await import('./SettingsPage');

function start(bankFeed?: FixtureOptions['bankFeed'], viewer: 'admin' | 'member' = 'admin') {
  server.api = createFixtureApi({ signedIn: true, viewer, bankFeed });
}
/** The server's own answer for this state, read before the page is drawn, so the words and addresses are the server's. */
const served = (): Promise<BankFeed> => server.api.getBankFeed();

function open(url = '/settings?section=bankfeed') {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <ToastProvider><UndoProvider>
        <MemoryRouter initialEntries={[url]}>
          <Routes><Route path="/settings" element={<SettingsPage />} /></Routes>
        </MemoryRouter>
      </UndoProvider></ToastProvider>
    </QueryClientProvider>,
  );
  return qc;
}
const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } });
const section = () => within(screen.getByRole('region', { name: /^Bank feed/ }));
const PRIVACY_URL = 'https://github.com/pitslug/Dosh/blob/main/docs/PRIVACY.md';
const PROXY_NOTE = 'If a proxy asks for its own sign-in in front of this app, let /.well-known/jwks.json through, or openfeed cannot read the key.';
const keysCard = () => within(screen.getByRole('heading', { name: /^Public key/ }).closest('.card') as HTMLElement);

beforeEach(() => { sessionStorage.clear(); start(); });
afterEach(cleanup);

describe('bank feed section', () => {
  it('not set up: the set-up button, the privacy policy address, no key yet, and no operator', async () => {
    open();
    expect(await screen.findByRole('heading', { level: 1, name: /^Bank feed/ })).toBeTruthy();
    expect(await screen.findByRole('button', { name: 'Set up bank feed' })).toBeTruthy();
    // The set-up notes are behind an i each: the headings stay, the words are one press away.
    const tip = (label: string) => document.getElementById(screen.getByRole('button', { name: label }).getAttribute('aria-controls') ?? '')?.textContent;
    expect(tip('About setting up the bank feed')).toBe('Register this instance as an app in openfeed’s developer portal: give it the privacy policy address and the public key below, then save here the two IDs it gives you.');
    expect(tip('About the privacy policy')).toBe('One notice for every self-run copy, naming no one, so there is nothing to fill in.');
    expect(tip('About the public key')).toBe('Makes this instance’s keys and publishes the public one for openfeed.');
    expect(tip('About the App IDs')).toBe('Once this instance is registered, copy both from openfeed’s developer portal.');
    // The privacy notice is docs/PRIVACY.md on GitHub (owner, 17 December 2026): its address is given, with Copy, before
    // any key, because openfeed's portal asks for both (owner, 18 December 2026); nothing here names an operator.
    expect((screen.getByLabelText('Privacy policy address') as HTMLInputElement).value).toBe(PRIVACY_URL);
    expect(screen.getByRole('button', { name: 'Copy privacy policy address' })).toBeTruthy();
    const read = screen.getByRole('link', { name: 'Read it' });
    expect(read.getAttribute('href')).toBe(PRIVACY_URL);
    expect(read.closest('p')?.textContent).toBe('Read it: you are responsible for it being true of this copy.');
    expect(screen.queryByLabelText('Name')).toBeNull();
    expect(screen.queryByLabelText('Contact email')).toBeNull();
    expect(screen.queryByLabelText('Public key address')).toBeNull();
    expect(screen.queryByLabelText('Public key')).toBeNull();
  });

  it('set up: the key address and the key to paste, each from the server with Copy, and Replace keys', async () => {
    start({ keys: 'ready' });
    const s = await served();
    expect(s.jwksText).toBeTruthy();
    open();
    expect((await screen.findByLabelText('Public key address') as HTMLInputElement).value).toBe(s.jwksUrl);
    expect((screen.getByLabelText('Public key') as HTMLInputElement).value).toBe(s.jwksText);
    expect(screen.getByRole('button', { name: 'Copy public key address' })).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Copy public key' })).toBeTruthy();
    // On a public address, the one thing left to say: a proxy's own sign-in must let the key through.
    expect(keysCard().getByText((_, el) => el?.tagName === 'P' && el.textContent === PROXY_NOTE)).toBeTruthy();
    expect(keysCard().getByText('/.well-known/jwks.json')).toBeTruthy();
    expect(keysCard().getByText('Or paste the public key into openfeed instead of giving it the address. Nothing then needs to reach this server.')).toBeTruthy();
    const keyTip = screen.getByRole('button', { name: 'About the public key' }).getAttribute('aria-controls') ?? '';
    expect(document.getElementById(keyTip)?.textContent).toBe('The other key, which proves each request is this instance’s own, is never published.');
    expect(screen.getByRole('button', { name: 'Replace keys' })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Set up bank feed' })).toBeNull();
    expect((screen.getByLabelText('Privacy policy address') as HTMLInputElement).value).toBe(PRIVACY_URL);
  });

  it('keys unreadable: the server’s words and the set-up button', async () => {
    start({ keys: 'unreadable' });
    const s = await served();
    open();
    await screen.findByRole('heading', { name: /^Public key/ });
    expect(await keysCard().findByRole('alert')).toHaveProperty('textContent', s.keysUnreadableText);
    expect(keysCard().getByRole('button', { name: 'Set up bank feed' })).toBeTruthy();
    expect(screen.queryByLabelText('Public key address')).toBeNull();
    expect(screen.queryByLabelText('Public key')).toBeNull();
  });

  it('keys not kept: the server’s words instead of the set-up button', async () => {
    start({ keysInDataDir: false });
    const s = await served();
    open();
    await screen.findByRole('heading', { name: /^Public key/ });
    expect(await keysCard().findByRole('alert')).toHaveProperty('textContent', s.keysNotKeptText);
    expect(screen.queryByRole('button', { name: 'Set up bank feed' })).toBeNull();
  });

  it('shows the server’s address warning beside the key address, and none when the address is public', async () => {
    start({ address: 'notPublic', keys: 'ready' });
    const s = await served();
    expect(s.addressWarning).toBeTruthy();
    open();
    await screen.findByLabelText('Public key address');
    expect(keysCard().getByText(s.addressWarning ?? '')).toBeTruthy();
    // The warning already says openfeed cannot reach the address, so the proxy note would only repeat it.
    expect(keysCard().queryByText((_, el) => el?.tagName === 'P' && el.textContent === PROXY_NOTE)).toBeNull();
    expect(keysCard().queryByText('/.well-known/jwks.json')).toBeNull();
    // The key to paste is still offered: it is what the warning points to.
    expect((screen.getByLabelText('Public key') as HTMLInputElement).value).toBe(s.jwksText);
    cleanup();
    start({ keys: 'ready' });
    open();
    await screen.findByLabelText('Public key address');
    expect(section().queryByRole('note')).toBeNull();
  });

  it('Set up asks for a fresh sign-in and Confirm resends the same request with the password', async () => {
    const post = vi.spyOn(server.api, 'makeBankFeedKeys');
    const s = await served();
    open();
    fireEvent.click(await screen.findByRole('button', { name: 'Set up bank feed' }));
    const pw = await screen.findByLabelText('Your current password');
    expect(post).toHaveBeenLastCalledWith({ replace: false });
    type(pw, 'right');
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    const jwks = await screen.findByLabelText('Public key address') as HTMLInputElement;
    expect(jwks.value).toBe(s.jwksUrl);
    expect(post).toHaveBeenCalledTimes(2);
    expect(post).toHaveBeenLastCalledWith({ replace: false, currentPassword: 'right' });
    expect((screen.getByLabelText('Public key') as HTMLInputElement).value).toBe((await served()).jwksText);
    expect(await screen.findByText('Bank feed keys made. Give openfeed the key address or paste the key.')).toBeTruthy();
  });

  it('Cancel in the fresh sign-in closes the proof box and sends nothing more', async () => {
    const post = vi.spyOn(server.api, 'makeBankFeedKeys');
    open();
    fireEvent.click(await screen.findByRole('button', { name: 'Set up bank feed' }));
    await screen.findByLabelText('Your current password');
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByLabelText('Your current password')).toBeNull();
    expect(post).toHaveBeenCalledTimes(1);
  });

  it('Replace keys asks first with the server’s question, in a confirm of its own, and sends replace: true', async () => {
    start({ keys: 'ready' });
    const s = await served();
    const post = vi.spyOn(server.api, 'makeBankFeedKeys');
    open();
    fireEvent.click(await screen.findByRole('button', { name: 'Replace keys' }));
    const ask = within(await screen.findByRole('group', { name: /^Replace the keys\?/ }));
    expect(ask.getByText(s.keysExistQuestion)).toBeTruthy();
    await waitFor(() => expect(document.activeElement?.id).toBe('bf-rq'));
    const confirm = ask.getByRole('button', { name: 'Replace keys' });
    // The second click of a double click on the link lands on the confirm: it does nothing.
    fireEvent.click(confirm, { detail: 2 });
    expect(post).not.toHaveBeenCalled();
    fireEvent.click(confirm);
    type(await screen.findByLabelText('Your current password'), 'right');
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    expect(await screen.findByText('Bank feed keys replaced')).toBeTruthy();
    expect(post.mock.calls).toEqual([[{ replace: true }], [{ replace: true, currentPassword: 'right' }]]);
    // The new key to paste is the server's new one.
    const after = await served();
    expect(after.jwksText).not.toBe(s.jwksText);
    await waitFor(() => expect((screen.getByLabelText('Public key') as HTMLInputElement).value).toBe(after.jwksText));
    expect(screen.queryByRole('group', { name: /^Replace the keys\?/ })).toBeNull();
    // The answer reads as the old one did, so nothing above re-renders: the focus still goes to the address.
    await waitFor(() => expect(document.activeElement?.id).toBe('bf-jurl'));
  });

  it('Keep them closes the question and drops a request held for a fresh sign-in', async () => {
    start({ keys: 'ready' });
    const post = vi.spyOn(server.api, 'makeBankFeedKeys');
    open();
    fireEvent.click(await screen.findByRole('button', { name: 'Replace keys' }));
    fireEvent.click(within(await screen.findByRole('group', { name: /^Replace the keys\?/ })).getByRole('button', { name: 'Replace keys' }));
    await screen.findByLabelText('Your current password');
    fireEvent.click(screen.getByRole('button', { name: 'Keep them' }));
    expect(screen.queryByLabelText('Your current password')).toBeNull();
    expect(screen.queryByRole('group', { name: /^Replace the keys\?/ })).toBeNull();
    await waitFor(() => expect(document.activeElement?.id).toBe('bf-keys'));
    // Asking again starts afresh: no password box until the confirm is pressed, so Confirm never resends the old request.
    fireEvent.click(screen.getByRole('button', { name: 'Replace keys' }));
    await screen.findByRole('group', { name: /^Replace the keys\?/ });
    expect(screen.queryByLabelText('Your current password')).toBeNull();
    expect(post).toHaveBeenCalledTimes(1);
  });

  it('Set up refused because another tab made keys: the words, then the read again, offering Replace keys', async () => {
    open();
    await screen.findByRole('button', { name: 'Set up bank feed' });
    server.api = createFixtureApi({ signedIn: true, viewer: 'admin', bankFeed: { keys: 'ready' } });
    const s = await served();
    fireEvent.click(screen.getByRole('button', { name: 'Set up bank feed' }));
    expect(await screen.findByRole('button', { name: 'Replace keys' })).toBeTruthy();
    expect(screen.getByText(s.keysExistQuestion)).toBeTruthy();
    expect((screen.getByLabelText('Public key address') as HTMLInputElement).value).toBe(s.jwksUrl);
  });

  it('a held request for a fresh sign-in is dropped when the keys change underneath, so Confirm never sends it', async () => {
    const qc = open();
    fireEvent.click(await screen.findByRole('button', { name: 'Set up bank feed' }));
    await screen.findByLabelText('Your current password');
    server.api = createFixtureApi({ signedIn: true, viewer: 'admin', bankFeed: { keys: 'ready' } });
    const post = vi.spyOn(server.api, 'makeBankFeedKeys');
    await qc.invalidateQueries({ queryKey: ['bank-feed'] });
    expect(await screen.findByRole('button', { name: 'Replace keys' })).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Replace keys' }));
    await screen.findByRole('group', { name: /^Replace the keys\?/ });
    expect(screen.queryByLabelText('Your current password')).toBeNull();
    expect(post).not.toHaveBeenCalled();
  });

  it('a refusal of the keys shows the server’s detail', async () => {
    start({ keys: 'ready' });
    open();
    await screen.findByRole('button', { name: 'Replace keys' });
    // Another administrator made the store unkept in the meantime: the server's words come back.
    server.api = createFixtureApi({ signedIn: true, viewer: 'admin', bankFeed: { keys: 'ready', keysInDataDir: false } });
    const s = await served();
    fireEvent.click(screen.getByRole('button', { name: 'Replace keys' }));
    fireEvent.click(within(await screen.findByRole('group', { name: /^Replace the keys\?/ })).getByRole('button', { name: 'Replace keys' }));
    expect(await keysCard().findByText(s.keysNotKeptText)).toBeTruthy();
  });

  it('Copy copies the privacy policy address, the server’s key address, and the server’s key text exactly', async () => {
    start({ keys: 'ready' });
    const s = await served();
    const writeText = vi.fn(() => Promise.resolve());
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    open();
    fireEvent.click(await screen.findByRole('button', { name: 'Copy privacy policy address' }));
    expect(await screen.findByText('Privacy policy address copied')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Copy public key address' }));
    expect(await screen.findByText('Public key address copied')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Copy public key' }));
    await waitFor(() => expect(writeText).toHaveBeenCalledTimes(3));
    expect(writeText.mock.calls).toEqual([[PRIVACY_URL], [s.jwksUrl], [s.jwksText]]);
    expect(await screen.findByText('Public key copied')).toBeTruthy();
  });

  it('a member does not get the section: not listed, and its address opens their own account without asking the server', async () => {
    start(undefined, 'member');
    const get = vi.spyOn(server.api, 'getBankFeed');
    open();
    expect(await screen.findByRole('button', { name: /^Your account/ })).toBeTruthy();
    expect(screen.queryByRole('button', { name: /^Bank feed/ })).toBeNull();
    expect(screen.queryByRole('heading', { name: /^Bank feed/ })).toBeNull();
    expect(get).not.toHaveBeenCalled();
  });

  it('an administrator finds it in the section list, after Budgets', async () => {
    open('/settings?section=people');
    const nav = within(await screen.findByRole('navigation', { name: 'Settings sections' }));
    const names = nav.getAllByRole('button').map((b) => b.textContent);
    expect(names.at(-1)).toBe('Bank feed');
    fireEvent.click(nav.getByRole('button', { name: /^Bank feed/ }));
    expect(await screen.findByRole('heading', { level: 1, name: /^Bank feed/ })).toBeTruthy();
  });
});

describe('the app IDs from openfeed (docs/SPEC.md 4.18, Set-up)', () => {
  const CLIENT_ID = 'app-3f6c2a9e-0b41-4d7a-9c55-1e8f20d4b7a6';
  const APP_ID = '3f6c2a9e-0b41-4d7a-9c55-1e8f20d4b7a6';
  const appCard = async () => within((await screen.findByRole('heading', { name: /^App IDs from openfeed/ })).closest('.card') as HTMLElement);

  it('saves both IDs as typed and says connecting is ready only when the server says so', async () => {
    start({ keys: 'ready' });
    open();
    const c = await appCard();
    expect(c.getByText('Banks can be connected once the public key is set up and both IDs are saved.')).toBeTruthy();
    const save = c.getByRole('button', { name: 'Save' }) as HTMLButtonElement;
    expect(save.disabled).toBe(true);
    type(c.getByLabelText('Client ID'), ` ${CLIENT_ID.toUpperCase()} `);
    type(c.getByLabelText('App ID'), APP_ID);
    expect(save.disabled).toBe(false);
    fireEvent.click(save);
    expect(await c.findByText('Ready. An administrator can now connect a bank from any budget.')).toBeTruthy();
    expect((c.getByLabelText('Client ID') as HTMLInputElement).value).toBe(CLIENT_ID);
    expect(await server.api.getBankFeed()).toMatchObject({ clientId: CLIENT_ID, appId: APP_ID, connectReady: true });
  });

  it('shows the server’s refusal words and keeps what was typed', async () => {
    start({ keys: 'ready' });
    open();
    const c = await appCard();
    type(c.getByLabelText('Client ID'), 'app-nope');
    type(c.getByLabelText('App ID'), APP_ID);
    fireEvent.click(c.getByRole('button', { name: 'Save' }));
    expect((await c.findByRole('alert')).textContent)
      .toBe("The client ID starts with app- and the App ID is the plain ID openfeed showed beside it. Copy both from openfeed's developer portal.");
    expect((c.getByLabelText('Client ID') as HTMLInputElement).value).toBe('app-nope');
  });

  it('a refused Save reads the bank feed again, so a page left stale by another tab catches up', async () => {
    open();
    const c = await appCard();
    type(c.getByLabelText('Client ID'), 'app-nope');
    // Another administrator made keys in the meantime.
    server.api = createFixtureApi({ signedIn: true, viewer: 'admin', bankFeed: { keys: 'ready' } });
    fireEvent.click(c.getByRole('button', { name: 'Save' }));
    expect(await c.findByRole('alert')).toBeTruthy();
    expect(await screen.findByLabelText('Public key address')).toBeTruthy();
  });
});
