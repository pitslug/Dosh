import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, waitFor } from '@testing-library/react';
import { BrowserRouter, Navigate, Route, Routes, useLocation } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { AuthConfig } from '../api/types';

// SPEC 4.44, "Getting phones there": a phone that loads the bare address moves to /phone/, once, before the router.
const server = vi.hoisted(() => ({
  config: (() => Promise.reject(new Error('not set'))) as () => Promise<AuthConfig>,
  signedIn: true,
}));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  return {
    ...real,
    useFixtures: false,
    api: {
      getAuthConfig: () => server.config(),
      getMe: () => (server.signedIn
        ? Promise.resolve({ id: 'u1', username: 'sam', displayName: 'Sam', isAdmin: false, hasPassword: true })
        : Promise.reject(new real.ApiError(401, 'Sign in first.'))),
    },
  };
});

const { PhoneMove } = await import('./PhoneMove');
const { PHONE_SITE_KEY, chooseFullSite, choosePhoneVersion } = await import('../phoneSite');
const { useMe } = await import('../queries');

const config = (c: Partial<AuthConfig> = {}): AuthConfig => ({
  appName: 'Household', passwordEnabled: true, oidcEnabled: false, oidcLabel: 'Company sign-in', needsSetup: false, oidcIconUrl: null, phoneVersion: true, ...c,
});

/** A screen that is a phone (touch, phone width) or not: every query asked of it matches or none does. */
function screenIs(phone: boolean) {
  window.matchMedia = ((query: string) => ({
    matches: phone, media: query, onchange: null,
    addEventListener: () => undefined, removeEventListener: () => undefined, addListener: () => undefined, removeListener: () => undefined, dispatchEvent: () => false,
  })) as unknown as typeof window.matchMedia;
}
/** Only a narrow window: the width query alone matches, the touch screen does not. */
function narrowDesktop() {
  window.matchMedia = ((query: string) => ({
    matches: query === '(max-width: 760px)', media: query, onchange: null,
    addEventListener: () => undefined, removeEventListener: () => undefined, addListener: () => undefined, removeListener: () => undefined, dispatchEvent: () => false,
  })) as unknown as typeof window.matchMedia;
}

function Where() {
  const { pathname } = useLocation();
  return <output data-testid="where">{pathname}</output>;
}
/** Reads who is signed in, as the app does, so a refused /auth/me is part of the page. */
function Page() {
  useMe();
  return <><p>The website</p><Where /></>;
}

function load(address: string) {
  window.history.replaceState(null, '', address);
  const leave = vi.fn();
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <PhoneMove leave={leave}>
        <BrowserRouter>
          <Routes>
            <Route path="/" element={<Page />} />
            <Route path="/login" element={<Page />} />
            <Route path="/join" element={<Page />} />
            <Route path="*" element={<Navigate to="/" replace />} />
          </Routes>
        </BrowserRouter>
      </PhoneMove>
    </QueryClientProvider>,
  );
  return { leave, qc };
}

/** Waits until the auth config has answered and nothing is still being read. */
async function settled(qc: QueryClient) {
  await waitFor(() => expect(qc.isFetching()).toBe(0));
}

beforeEach(() => {
  server.config = () => Promise.resolve(config());
  server.signedIn = true;
  localStorage.clear();
});
afterEach(() => {
  cleanup();
  localStorage.clear();
  window.history.replaceState(null, '', '/');
});

describe('a phone at the bare address', () => {
  it('moves to /phone/ when signed in, replacing the address', async () => {
    screenIs(true);
    const { leave } = load('/');
    await waitFor(() => expect(leave).toHaveBeenCalledWith('/phone/'));
    expect(leave).toHaveBeenCalledTimes(1);
    expect(screen.queryByText('The website')).toBeNull();
  });

  it('moves to /phone/ when signed out too', async () => {
    screenIs(true);
    server.signedIn = false;
    const { leave } = load('/');
    await waitFor(() => expect(leave).toHaveBeenCalledWith('/phone/'));
    expect(screen.queryByText('The website')).toBeNull();
  });

  it('draws nothing of the website while the server has not answered', async () => {
    screenIs(true);
    let answer: (c: AuthConfig) => void = () => undefined;
    server.config = () => new Promise((r) => { answer = r; });
    const { leave, qc } = load('/');
    // The read of /auth/config has begun and is held: nothing of the website is drawn meanwhile.
    await waitFor(() => expect(qc.isFetching()).toBe(1));
    expect(screen.queryByText('The website')).toBeNull();
    expect(leave).not.toHaveBeenCalled();
    answer(config());
    await waitFor(() => expect(leave).toHaveBeenCalledWith('/phone/'));
  });

  it('stays when this browser chose the full site', async () => {
    screenIs(true);
    chooseFullSite(localStorage);
    const { leave, qc } = load('/');
    expect(await screen.findByText('The website')).toBeTruthy();
    await settled(qc);
    expect(leave).not.toHaveBeenCalled();
  });

  it('stays while the server waits for its first account', async () => {
    screenIs(true);
    server.config = () => Promise.resolve(config({ needsSetup: true }));
    const { leave, qc } = load('/');
    expect(await screen.findByText('The website')).toBeTruthy();
    await settled(qc);
    expect(leave).not.toHaveBeenCalled();
  });

  it('stays when the server holds no phone version (the Windows app)', async () => {
    screenIs(true);
    server.config = () => Promise.resolve(config({ phoneVersion: false }));
    const { leave, qc } = load('/');
    expect(await screen.findByText('The website')).toBeTruthy();
    await settled(qc);
    expect(leave).not.toHaveBeenCalled();
  });

  it('stays after the first account is made, since it judges only the first load', async () => {
    screenIs(true);
    server.config = () => Promise.resolve(config({ needsSetup: true }));
    const { leave, qc } = load('/');
    expect(await screen.findByText('The website')).toBeTruthy();
    await settled(qc);
    // Set-up done: the sign-in page reads the config again, which now has an account.
    server.config = () => Promise.resolve(config());
    await qc.invalidateQueries({ queryKey: ['auth-config'] });
    await waitFor(() => expect(qc.getQueryData<AuthConfig>(['auth-config'])?.needsSetup).toBe(false));
    await settled(qc);
    expect(leave).not.toHaveBeenCalled();
    expect(screen.getByText('The website')).toBeTruthy();
  });

  it('stays when the server cannot be read, and draws the website', async () => {
    screenIs(true);
    server.config = () => Promise.reject(new Error('no answer'));
    const { leave } = load('/');
    expect(await screen.findByText('The website')).toBeTruthy();
    expect(leave).not.toHaveBeenCalled();
  });
});

describe('a browser that chose the phone version', () => {
  it('moves from the bare address on a wide screen too', async () => {
    screenIs(false);
    choosePhoneVersion(localStorage);
    const { leave } = load('/');
    await waitFor(() => expect(leave).toHaveBeenCalledWith('/phone/'));
    expect(screen.queryByText('The website')).toBeNull();
  });

  it('stays when the server no longer holds a phone version', async () => {
    screenIs(false);
    choosePhoneVersion(localStorage);
    server.config = () => Promise.resolve(config({ phoneVersion: false }));
    const { leave, qc } = load('/');
    expect(await screen.findByText('The website')).toBeTruthy();
    await settled(qc);
    expect(leave).not.toHaveBeenCalled();
  });
});

describe('nothing else moves', () => {
  it('not a narrow desktop window, which has no touch screen', async () => {
    narrowDesktop();
    const { leave, qc } = load('/');
    expect(await screen.findByText('The website')).toBeTruthy();
    await settled(qc);
    expect(leave).not.toHaveBeenCalled();
  });

  it('not a computer', async () => {
    screenIs(false);
    const { leave, qc } = load('/');
    expect(await screen.findByText('The website')).toBeTruthy();
    await settled(qc);
    expect(leave).not.toHaveBeenCalled();
  });

  it('not an unknown address that the router sends to /', async () => {
    screenIs(true);
    const { leave, qc } = load('/no-such-page');
    await waitFor(() => expect(screen.getByTestId('where').textContent).toBe('/'));
    await settled(qc);
    expect(leave).not.toHaveBeenCalled();
  });

  it.each([['/login?error=oidc_failed'], ['/join'], ['/login'], ['/?month=2027-01']])('not %s', async (address) => {
    screenIs(true);
    const { leave, qc } = load(address);
    expect(await screen.findByText('The website')).toBeTruthy();
    await settled(qc);
    expect(leave).not.toHaveBeenCalled();
  });

  it('any other stored value reads as no choice', async () => {
    screenIs(true);
    localStorage.setItem(PHONE_SITE_KEY, 'something else');
    const { leave } = load('/');
    await waitFor(() => expect(leave).toHaveBeenCalledWith('/phone/'));
  });
});
