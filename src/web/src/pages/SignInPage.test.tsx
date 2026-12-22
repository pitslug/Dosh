import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { AuthConfig } from '../api/types';

const config = vi.hoisted(() => ({ current: null as AuthConfig | null }));
const calls = vi.hoisted(() => ({ setup: vi.fn() }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  return {
    ...real,
    useFixtures: false,
    api: { getAuthConfig: () => Promise.resolve(config.current), oidcStartUrl: () => '/', login: vi.fn(), setup: calls.setup },
  };
});

const { SignInPage } = await import('./SignInPage');

function show(c: Partial<AuthConfig>, url = '/login') {
  config.current = { appName: 'Household', passwordEnabled: true, oidcEnabled: false, oidcLabel: 'Company sign-in', needsSetup: false, oidcIconUrl: null, phoneVersion: false, ...c };
  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={[url]}><SignInPage /></MemoryRouter>
    </QueryClientProvider>,
  );
}

afterEach(() => {
  cleanup();
  calls.setup.mockReset();
});

describe('sign-in page', () => {
  it('shows the app name from the server config', async () => {
    show({});
    expect(await screen.findByText('Household')).toBeTruthy();
  });

  it('says only what to do: no lead line when signing in, and the first account’s words when there is none', async () => {
    show({});
    expect(await screen.findByLabelText('Username')).toBeTruthy();
    expect(screen.queryByText(/household budget/)).toBeNull();
    cleanup();
    show({ needsSetup: true });
    expect(await screen.findByText('Create the first account. It will be the administrator.')).toBeTruthy();
  });

  it('password and single sign-on: both, with "or" between', async () => {
    show({ oidcEnabled: true });
    expect(await screen.findByLabelText('Username')).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Sign in' })).toBeTruthy();
    expect(screen.getByText('or')).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Company sign-in' })).toBeTruthy();
  });

  it('shows the uploaded icon before the label on the single sign-on button only, with an empty alt', async () => {
    show({ oidcEnabled: true, oidcIconUrl: '/api/auth/oidc/icon?v=0123456789ab' });
    const sso = await screen.findByRole('button', { name: 'Company sign-in' });
    const img = sso.firstElementChild as HTMLImageElement;
    expect(img.tagName).toBe('IMG');
    expect(img.getAttribute('src')).toBe('/api/auth/oidc/icon?v=0123456789ab');
    expect(img.getAttribute('alt')).toBe('');
    expect(img.getAttribute('width')).toBe('20');
    expect(document.querySelectorAll('img')).toHaveLength(1);
    expect(screen.getByRole('button', { name: 'Sign in' }).querySelector('img')).toBeNull();
  });

  it('with no icon the single sign-on button is as it was', async () => {
    show({ oidcEnabled: true });
    const sso = await screen.findByRole('button', { name: 'Company sign-in' });
    expect(sso.querySelector('img')).toBeNull();
    expect(sso.className).toBe('btn ghost');
  });

  it('password only: no single sign-on button', async () => {
    show({});
    expect(await screen.findByLabelText('Password')).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Company sign-in' })).toBeNull();
  });

  it('single sign-on only: no password fields', async () => {
    show({ passwordEnabled: false, oidcEnabled: true });
    expect(await screen.findByRole('button', { name: 'Company sign-in' })).toBeTruthy();
    expect(screen.queryByLabelText('Password')).toBeNull();
  });

  it('first run: the create-account form', async () => {
    show({ needsSetup: true });
    expect(await screen.findByLabelText('Your name')).toBeTruthy();
    expect(screen.getByLabelText('Password again')).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Create account and sign in' })).toBeTruthy();
  });

  it('says why single sign-on was refused, for each code the server sends', async () => {
    const codes: [string, RegExp][] = [
      ['oidc_no_account', /has no account here/], ['oidc_disabled', /turned off/], ['oidc_failed', /did not complete/], ['oidc_setup_required', /no account yet/],
      ['oidc_settings_changed', /settings changed/], ['oidc_link_in_use', /already connected to another account/],
      ['oidc_session_mismatch', /signed in as someone else/], ['oidc_reauth_mismatch', /different identity/], ['oidc_reauth_not_fresh', /did not ask you to sign in again/],
      ['oidc_needs_https', /^Single sign-on needs HTTPS\. Open this site at its https address; if it is behind a reverse proxy, add the proxy to TRUSTED_PROXIES\.$/],
    ];
    for (const [code, text] of codes) {
      show({ oidcEnabled: true }, `/login?error=${code}`);
      expect((await screen.findByRole('alert')).textContent).toMatch(text);
      cleanup();
    }
  });

  it('shows nothing for an unknown code, so a crafted link cannot put words on the page', async () => {
    for (const code of ['<b>free text</b>', 'constructor', 'toString']) {
      show({ oidcEnabled: true }, `/login?error=${encodeURIComponent(code)}`);
      expect(await screen.findByLabelText('Username')).toBeTruthy();
      expect(screen.queryByRole('alert')).toBeNull();
      cleanup();
    }
  });
  it('first run: passwords that differ only by a space at either end do not match, because the password is sent as typed', async () => {
    show({ needsSetup: true });
    fireEvent.change(await screen.findByLabelText('Your name'), { target: { value: 'Sam' } });
    fireEvent.change(screen.getByLabelText('Username'), { target: { value: 'sam' } });
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'correct horse ' } });
    fireEvent.change(screen.getByLabelText('Password again'), { target: { value: 'correct horse' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create account and sign in' }));
    expect((await screen.findByRole('alert')).textContent).toBe('The two passwords do not match.');
    expect(calls.setup).not.toHaveBeenCalled();
  });

  it('first run: the name and username are trimmed and the password is sent exactly as typed', async () => {
    calls.setup.mockResolvedValue(undefined);
    show({ needsSetup: true });
    fireEvent.change(await screen.findByLabelText('Your name'), { target: { value: '  Sam  ' } });
    fireEvent.change(screen.getByLabelText('Username'), { target: { value: ' sam ' } });
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: ' correct horse ' } });
    fireEvent.change(screen.getByLabelText('Password again'), { target: { value: ' correct horse ' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create account and sign in' }));
    await vi.waitFor(() => expect(calls.setup).toHaveBeenCalledWith({ username: 'sam', displayName: 'Sam', password: ' correct horse ' }));
  });
});
