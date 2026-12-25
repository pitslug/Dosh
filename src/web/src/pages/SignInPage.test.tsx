import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { AuthConfig } from '../api/types';

const config = vi.hoisted(() => ({ current: null as AuthConfig | null }));
const calls = vi.hoisted(() => ({ setup: vi.fn(), login: vi.fn() }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  return {
    ...real,
    useFixtures: false,
    api: { getAuthConfig: () => Promise.resolve(config.current), oidcStartUrl: () => '/', login: calls.login, setup: calls.setup },
  };
});

const { SignInPage } = await import('./SignInPage');
const { ApiError } = await import('../api');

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
  calls.login.mockReset();
  vi.unstubAllGlobals();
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

describe('the second step of signing in (SPEC 4.45)', () => {
  const NEEDED = 'Enter the code from your authenticator app. If this app has no box for it, update the app.';
  const WRONG = 'That code is not right. Codes change every 30 seconds and work once.';
  const refuse = (status: number, words: string, code: string | null = null) => () => Promise.reject(new ApiError(status, words, null, code));
  const codeBox = () => screen.findByLabelText('Code from your authenticator app') as Promise<HTMLInputElement>;
  const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } });
  const signIn = () => fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));

  async function toStepTwo() {
    calls.login.mockImplementationOnce(refuse(401, NEEDED, 'second_factor_needed'));
    show({});
    type(await screen.findByLabelText('Username'), ' sam ');
    type(screen.getByLabelText('Password'), ' pass word ');
    signIn();
    return codeBox();
  }

  it('takes the place of both boxes once the password is right, with the focus in the code box and no error', async () => {
    const box = await toStepTwo();
    expect(document.activeElement).toBe(box);
    expect(screen.queryByLabelText('Username')).toBeNull();
    expect(screen.queryByLabelText('Password')).toBeNull();
    expect(screen.queryByRole('alert')).toBeNull();
    expect(calls.login.mock.calls).toEqual([[{ username: 'sam', password: ' pass word ' }]]);
  });

  it('sends on the sixth digit, a paste with a space included, once', async () => {
    const box = await toStepTwo();
    let answer: () => void = () => undefined;
    calls.login.mockImplementationOnce(() => new Promise<void>((r) => { answer = r; }));
    type(box, '12345');
    expect(calls.login).toHaveBeenCalledTimes(1);
    const form = box.form as HTMLFormElement;
    act(() => { type(box, '123 456'); fireEvent.submit(form); }); // Enter pressed as well, before the page is drawn again
    fireEvent.submit(form);
    type(box, '654321'); // a filler that ignores a box that takes no typing
    expect(box.value).toBe('123456');
    await act(async () => { answer(); await Promise.resolve(); });
    expect(calls.login.mock.calls.slice(1)).toEqual([[{ username: 'sam', password: ' pass word ', code: '123456' }]]);
  });

  it('a wrong code empties only the code, marks it, and waits for another before sending again', async () => {
    const box = await toStepTwo();
    calls.login.mockImplementation(refuse(401, WRONG, 'second_factor_wrong'));
    type(box, '000000');
    expect((await screen.findByRole('alert')).textContent).toBe(WRONG);
    expect(box.value).toBe('');
    expect(box.getAttribute('aria-invalid')).toBe('true');
    expect(document.getElementById(box.getAttribute('aria-describedby') ?? '')?.textContent).toBe(WRONG);
    await waitFor(() => expect(document.activeElement).toBe(box));
    expect(calls.login).toHaveBeenCalledTimes(2);
    type(box, '1');
    expect(box.getAttribute('aria-invalid')).toBeNull();
    type(box, '111111');
    await waitFor(() => expect(calls.login).toHaveBeenCalledTimes(3));
    expect(calls.login).toHaveBeenLastCalledWith({ username: 'sam', password: ' pass word ', code: '111111' });
  });

  it('puts the focus back in the box when the refusal lands after a press on Sign in', async () => {
    const box = await toStepTwo();
    fireEvent.click(screen.getByRole('button', { name: 'Use a backup code' }));
    const backup = screen.getByLabelText('Backup code') as HTMLInputElement;
    expect(box.isConnected).toBe(false);
    let fail: () => void = () => undefined;
    calls.login.mockImplementationOnce(() => new Promise<void>((_, r) => { fail = () => r(new ApiError(401, WRONG, null, 'second_factor_wrong')); }));
    type(backup, 'abcd-efgh-jkmn-pqrs');
    const button = screen.getByRole('button', { name: 'Sign in' });
    button.focus();
    fireEvent.click(button);
    vi.stubGlobal('event', undefined); // jsdom keeps the click as window.event, which makes React commit at once
    fail();
    await waitFor(() => expect(document.activeElement).toBe(backup));
    expect(backup.value).toBe('');
  });

  it('a backup code goes in one plain box, sent only by the button, and the link swaps back', async () => {
    const box = await toStepTwo();
    type(box, '123');
    fireEvent.click(screen.getByRole('button', { name: 'Use a backup code' }));
    const backup = screen.getByLabelText('Backup code') as HTMLInputElement;
    await waitFor(() => expect(document.activeElement).toBe(backup));
    expect(backup.value).toBe('');
    type(backup, '123456');
    expect(calls.login).toHaveBeenCalledTimes(1);
    type(backup, 'abcd-efgh-jkmn-pqrs');
    calls.login.mockResolvedValueOnce(undefined);
    signIn();
    await waitFor(() => expect(calls.login).toHaveBeenLastCalledWith({ username: 'sam', password: ' pass word ', code: 'abcd-efgh-jkmn-pqrs' }));
  });

  it('an empty code is asked for, not sent', async () => {
    await toStepTwo();
    signIn();
    expect((await screen.findByRole('alert')).textContent).toBe('Enter the code.');
    expect(calls.login).toHaveBeenCalledTimes(1);
  });

  it('Back forgets what was typed', async () => {
    await toStepTwo();
    fireEvent.click(screen.getByRole('button', { name: 'Back' }));
    expect(((await screen.findByLabelText('Username')) as HTMLInputElement).value).toBe('');
    expect((screen.getByLabelText('Password') as HTMLInputElement).value).toBe('');
    await waitFor(() => expect(document.activeElement).toBe(screen.getByLabelText('Username')));
  });

  it.each([
    ['too many wrong codes', 429, 'second_factor_tries'], ['lost keys', 401, 'second_factor_unreadable'],
  ])('%s: stays on this step with the words, the code emptied and a backup code in reach', async (_, status, code) => {
    const box = await toStepTwo();
    calls.login.mockImplementationOnce(refuse(status, 'Use a backup code, please.', code));
    type(box, '123456');
    expect((await screen.findByRole('alert')).textContent).toBe('Use a backup code, please.');
    expect(box.value).toBe('');
    expect(box.getAttribute('aria-invalid')).toBe('true');
    fireEvent.click(screen.getByRole('button', { name: 'Use a backup code' }));
    type(screen.getByLabelText('Backup code'), 'abcd-efgh-jkmn-pqrs');
    calls.login.mockResolvedValueOnce(undefined);
    signIn();
    await waitFor(() => expect(calls.login).toHaveBeenLastCalledWith({ username: 'sam', password: ' pass word ', code: 'abcd-efgh-jkmn-pqrs' }));
  });

  it('any other refusal goes back to the first step in the server’s words, the password emptied', async () => {
    const box = await toStepTwo();
    calls.login.mockImplementationOnce(refuse(401, 'That username and password did not match an account.'));
    type(box, '123456');
    expect((await screen.findByRole('alert')).textContent).toBe('That username and password did not match an account.');
    expect((screen.getByLabelText('Username') as HTMLInputElement).value).toBe('sam');
    expect((screen.getByLabelText('Password') as HTMLInputElement).value).toBe('');
    await waitFor(() => expect(document.activeElement).toBe(screen.getByLabelText('Password')));
  });

  it('with no answer the step and the code stay, and the button sends the same again', async () => {
    const box = await toStepTwo();
    calls.login.mockImplementationOnce(() => Promise.reject(new TypeError('Failed to fetch')));
    type(box, '123456');
    expect((await screen.findByRole('alert')).textContent).toBe('Could not reach the server. Try again.');
    expect(box.value).toBe('123456');
    expect(box.getAttribute('aria-invalid')).toBeNull();
    calls.login.mockResolvedValueOnce(undefined);
    signIn();
    await waitFor(() => expect(calls.login).toHaveBeenCalledTimes(3));
  });
});
