import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { ApiError } from '../api/api';
import type { InviteLookup, Me } from '../api/types';

const state = vi.hoisted(() => ({
  lookup: null as InviteLookup | null,
  me: null as Me | null,
  hashAtLookup: 'unset',
  sentTokens: [] as string[],
}));
const accept = vi.hoisted(() => vi.fn((body: unknown) => Promise.resolve(void body)));
const startOidc = vi.hoisted(() => vi.fn((body: unknown) => Promise.resolve({ url: 'https://id.example.test/authorize', body })));
const logout = vi.hoisted(() => vi.fn(() => Promise.resolve()));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  return {
    ...real,
    useFixtures: false,
    api: {
      getAuthConfig: () => Promise.resolve({ appName: 'Household', passwordEnabled: true, oidcEnabled: true, oidcLabel: 'Household sign-in', needsSetup: false, oidcIconUrl: null }),
      getMe: () => (state.me ? Promise.resolve(state.me) : Promise.reject(new real.ApiError(401, 'Sign in first.'))),
      lookupInvite: (token: string) => {
        state.hashAtLookup = window.location.hash;
        state.sentTokens.push(token);
        return state.lookup ? Promise.resolve(state.lookup) : Promise.reject(new real.ApiError(404, 'This invite link is not valid. Ask for a new one.'));
      },
      acceptInvite: accept,
      startInviteOidc: startOidc,
      logout,
    },
  };
});

const { JoinPage } = await import('./JoinPage');

function open(url: string) {
  window.history.replaceState(null, '', url);
  const path = url.split('#')[0] ?? url;
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter initialEntries={[path]}>
        <Routes>
          <Route path="/join" element={<JoinPage />} />
          <Route path="/budget" element={<p>Budget page</p>} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  state.lookup = { displayName: 'Sam', suggestedUsername: 'sam', passwordEnabled: true, oidcEnabled: true, oidcLabel: 'Household sign-in', oidcIconUrl: null };
  state.me = null;
  state.hashAtLookup = 'unset';
  state.sentTokens = [];
  accept.mockClear();
  startOidc.mockClear();
  logout.mockReset();
  logout.mockResolvedValue(undefined);
  sessionStorage.clear();
  localStorage.clear();
});
afterEach(cleanup);

describe('invite landing page', () => {
  it('shows the icon from the invite lookup on the single sign-on button', async () => {
    state.lookup = { ...(state.lookup as InviteLookup), oidcIconUrl: '/api/auth/oidc/icon?v=0123456789ab' };
    open('/join#tok_icon');
    const sso = await screen.findByRole('button', { name: 'Continue with Household sign-in' });
    expect(sso.querySelector('img')?.getAttribute('src')).toBe('/api/auth/oidc/icon?v=0123456789ab');
    expect(sso.querySelector('img')?.getAttribute('alt')).toBe('');
    expect(screen.getByRole('button', { name: 'Create my sign-in' }).querySelector('img')).toBeNull();
  });

  it('takes the token out of the address before asking the server, and keeps it out of browser storage', async () => {
    open('/join#tok_ABC-123');
    expect(await screen.findByLabelText('Your name')).toBeTruthy();
    expect(state.hashAtLookup).toBe('');
    expect(state.sentTokens).toContain('tok_ABC-123');
    expect(window.location.href).not.toContain('tok_ABC-123');
    expect(JSON.stringify({ ...sessionStorage })).not.toContain('tok_ABC-123');
    expect(JSON.stringify({ ...localStorage })).not.toContain('tok_ABC-123');
  });

  it('fills the name and username from the invite, and offers both ways in without naming who sent it', async () => {
    open('/join#tok');
    expect(((await screen.findByLabelText('Your name')) as HTMLInputElement).value).toBe('Sam');
    expect((screen.getByLabelText('Choose a username') as HTMLInputElement).value).toBe('sam');
    expect(screen.getByRole('button', { name: 'Continue with Household sign-in' })).toBeTruthy();
    expect(screen.getByLabelText('Choose a password')).toBeTruthy();
    expect(screen.getByText('Check your name, choose a username, then choose how to sign in.')).toBeTruthy();
    expect(screen.getByText('This link works once.')).toBeTruthy();
  });

  it('shows only single sign-on when passwords are off, keeping the username field', async () => {
    state.lookup = { displayName: 'Sam', suggestedUsername: 'sam', passwordEnabled: false, oidcEnabled: true, oidcLabel: 'Household sign-in', oidcIconUrl: null };
    open('/join#tok');
    expect(await screen.findByRole('button', { name: 'Continue with Household sign-in' })).toBeTruthy();
    expect(screen.getByLabelText('Choose a username')).toBeTruthy();
    expect(screen.queryByLabelText('Choose a password')).toBeNull();
  });

  it('shows the server’s one message for a dead link', async () => {
    state.lookup = null;
    open('/join#tok');
    expect((await screen.findByRole('alert')).textContent).toBe('This invite link is not valid. Ask for a new one.');
    expect(screen.queryByLabelText('Your name')).toBeNull();
  });

  it('accepts with a password and goes on to the budget', async () => {
    open('/join#tok_1');
    fireEvent.change(await screen.findByLabelText('Choose a username'), { target: { value: 'sammy' } });
    fireEvent.change(screen.getByLabelText('Choose a password'), { target: { value: 'long-enough-1' } });
    fireEvent.change(screen.getByLabelText('Password again'), { target: { value: 'long-enough-1' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create my sign-in' }));
    expect(await screen.findByText('Budget page')).toBeTruthy();
    expect(accept).toHaveBeenCalledWith({ token: 'tok_1', username: 'sammy', displayName: 'Sam', password: 'long-enough-1' });
  });

  it('shows the server’s refusal and empties the password boxes after a refused request', async () => {
    accept.mockRejectedValueOnce(new ApiError(409, 'That username is already in use. Choose another.'));
    open('/join#tok_1');
    fireEvent.change(await screen.findByLabelText('Choose a password'), { target: { value: 'long-enough-1' } });
    fireEvent.change(screen.getByLabelText('Password again'), { target: { value: 'long-enough-1' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create my sign-in' }));
    expect((await screen.findByRole('alert')).textContent).toMatch(/already in use/);
    expect((screen.getByLabelText('Choose a password') as HTMLInputElement).value).toBe('');
    expect((screen.getByLabelText('Password again') as HTMLInputElement).value).toBe('');
  });

  it('tells a signed-in visitor to sign out first', async () => {
    state.me = { id: 'u1', username: 'alex', displayName: 'Alex', isAdmin: true, hasPassword: true, hasOidc: false, lastSignedInAt: null };
    open('/join#tok');
    expect(await screen.findByText('Signed in as Alex. Sign out to use this invite.')).toBeTruthy();
    expect(screen.queryByLabelText('Choose a password')).toBeNull();
  });

  it('says why a single-sign-on join was refused and to open the link again; nothing for an unknown code', async () => {
    open('/join?error=invite_username_taken');
    expect((await screen.findByRole('alert')).textContent).toMatch(/choose another username.*open the invite link again/i);
    cleanup();
    open('/join?error=%3Cb%3Efree%3C%2Fb%3E');
    await waitFor(() => expect(screen.getByText(/Open the invite link again/)).toBeTruthy());
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('goes on to the budget when a single-sign-on join comes back signed in, with no fragment and no error', async () => {
    state.me = { id: 'u9', username: 'sam', displayName: 'Sam', isAdmin: false, hasPassword: false, hasOidc: true, lastSignedInAt: null };
    open('/join');
    expect(await screen.findByText('Budget page')).toBeTruthy();
    expect(screen.queryByText(/Open your invite link/)).toBeNull();
  });

  it('asks a visitor who is not signed in, with no fragment, to open the link again', async () => {
    open('/join');
    expect(await screen.findByText('Open your invite link')).toBeTruthy();
  });

  it('starts the single-sign-on join when Enter is pressed and passwords are off', async () => {
    state.lookup = { displayName: 'Sam', suggestedUsername: 'sam', passwordEnabled: false, oidcEnabled: true, oidcLabel: 'Household sign-in', oidcIconUrl: null };
    open('/join#tok_2');
    fireEvent.submit(await screen.findByLabelText('Choose a username'));
    await waitFor(() => expect(startOidc).toHaveBeenCalledWith({ token: 'tok_2', username: 'sam', displayName: 'Sam' }));
    expect(accept).not.toHaveBeenCalled();
    expect(screen.queryByText('Choose a password.')).toBeNull();
  });

  it('joins with a password when Enter is pressed and passwords are on', async () => {
    open('/join#tok_3');
    fireEvent.change(await screen.findByLabelText('Choose a password'), { target: { value: 'long-enough-1' } });
    fireEvent.change(screen.getByLabelText('Password again'), { target: { value: 'long-enough-1' } });
    fireEvent.submit(screen.getByLabelText('Password again'));
    await waitFor(() => expect(accept).toHaveBeenCalledOnce());
    expect(startOidc).not.toHaveBeenCalled();
  });

  it('reads a new token when another invite link is opened on the same page', async () => {
    open('/join');
    expect(await screen.findByText('Open your invite link')).toBeTruthy();
    act(() => {
      window.history.replaceState(null, '', '/join#tok_new');
      window.dispatchEvent(new HashChangeEvent('hashchange'));
    });
    expect(await screen.findByLabelText('Your name')).toBeTruthy();
    expect(state.sentTokens).toEqual(['tok_new']);
    expect(window.location.hash).toBe('');
  });

  it('carries on with the invite when signing out finds the session had already ended', async () => {
    state.me = { id: 'u1', username: 'alex', displayName: 'Alex', isAdmin: true, hasPassword: true, hasOidc: false, lastSignedInAt: null };
    logout.mockRejectedValueOnce(new ApiError(401, 'Your session has ended. Sign in again.'));
    open('/join#tok_4');
    fireEvent.click(await screen.findByRole('button', { name: 'Sign out' }));
    state.me = null;
    expect(await screen.findByLabelText('Choose a username')).toBeTruthy();
    expect(state.sentTokens).toContain('tok_4');
  });
});
