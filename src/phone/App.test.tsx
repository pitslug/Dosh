import { act, fireEvent, render, screen, waitFor } from '@testing-library/react-native';
import * as Linking from 'expo-linking';
import * as WebBrowser from 'expo-web-browser';
import App from './App';
import { SIGNED_IN_ADDRESS } from './src/appId';

const mockStore = new Map<string, string>();
jest.mock('expo-secure-store', () => ({
  getItemAsync: async (k: string) => mockStore.get(k) ?? null,
  setItemAsync: async (k: string, v: string) => { mockStore.set(k, v); },
  deleteItemAsync: async (k: string) => { mockStore.delete(k); },
}));
jest.mock('expo-crypto', () => {
  const { createHash, randomBytes } = jest.requireActual<typeof import('node:crypto')>('node:crypto');
  return { CryptoDigestAlgorithm: { SHA256: 'SHA-256' }, getRandomBytesAsync: async (n: number) => new Uint8Array(randomBytes(n)),
    digest: async (_: string, bytes: Uint8Array) => new Uint8Array(createHash('sha256').update(bytes).digest()).buffer };
});
jest.mock('expo-web-browser', () => ({ openBrowserAsync: jest.fn(async () => ({ type: 'opened' })) }));
const mockHeard: ((e: { url: string }) => void)[] = [];
jest.mock('expo-linking', () => ({
  getInitialURL: jest.fn(async () => null),
  addEventListener: (_: string, f: (e: { url: string }) => void) => { mockHeard.push(f); return { remove: () => { mockHeard.splice(mockHeard.indexOf(f), 1); } }; },
}));

const SERVER = 'https://a.example';
const CODE = 'c'.repeat(43);
const ME = { id: 'u1', username: 'alex', displayName: 'Alex', isAdmin: true, hasPassword: true, hasOidc: true, lastSignedInAt: null };
const CONFIG = { appName: 'Dosh', passwordEnabled: true, oidcEnabled: true, oidcLabel: 'Single sign-on', needsSetup: false, oidcIconUrl: null, appSignIn: true };

/** A server that knows whether the cookie it gave works. `swap` stands in for what the swap answers. */
const server = { signedIn: false, config: CONFIG as Partial<typeof CONFIG>, calls: [] as string[], sent: [] as unknown[], swap: (): Response => { server.signedIn = true; return new Response(null, { status: 204 }); }, me: null as null | (() => Promise<Response>) };
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

beforeEach(() => {
  mockStore.clear();
  mockHeard.length = 0;
  jest.mocked(WebBrowser.openBrowserAsync).mockClear();
  jest.mocked(Linking.getInitialURL).mockResolvedValue(null);
  Object.assign(server, { signedIn: false, config: CONFIG, calls: [], sent: [], me: null, swap: () => { server.signedIn = true; return new Response(null, { status: 204 }); } });
  global.fetch = jest.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input).replace(`${SERVER}/api`, '');
    server.calls.push(`${init?.method} ${path}`);
    if (typeof init?.body === 'string') server.sent.push(JSON.parse(init.body));
    if (path === '/auth/me') return server.me ? server.me() : server.signedIn ? json(ME) : json({ status: 401 }, 401);
    if (path === '/auth/config') return json(server.config);
    if (path === '/auth/app/session') return server.swap();
    if (path === '/auth/logout') { server.signedIn = false; return new Response(null, { status: 204 }); }
    throw new Error(`no answer for ${path}`);
  }) as typeof fetch;
});

const arrive = (query: string) => act(async () => { for (const f of [...mockHeard]) f({ url: `${SIGNED_IN_ADDRESS}?${query}` }); });
async function atSignIn() { mockStore.set('server', SERVER); await render(<App />); await screen.findByText('Single sign-on'); }
async function onATrip() { await atSignIn(); await fireEvent.press(screen.getByText('Single sign-on')); await waitFor(() => expect(WebBrowser.openBrowserAsync).toHaveBeenCalledTimes(1)); }

describe('opening the app', () => {
  it('goes straight in while the session works', async () => {
    mockStore.set('server', SERVER); server.signedIn = true;
    await render(<App />);
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
  });
  it('says the server cannot be reached, and tries again', async () => {
    mockStore.set('server', SERVER); server.me = () => Promise.reject(new TypeError('Network request failed'));
    await render(<App />);
    expect(await screen.findByText("Can't reach your server.")).toBeTruthy();
    server.me = null; server.signedIn = true;
    await fireEvent.press(screen.getByText('Try again'));
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
  });
  it('tells someone on an older server to update it, and starts no trip there', async () => {
    const { appSignIn: _, ...older } = CONFIG;
    server.config = older; mockStore.set('server', SERVER);
    await render(<App />);
    expect(await screen.findByText('Update your server to use single sign-on here.')).toBeTruthy();
    expect(screen.queryByText('Single sign-on')).toBeNull();
  });
});

describe('single sign-on', () => {
  it('opens the browser in the app\'s own window and swaps the code with the secret it started with', async () => {
    await onATrip();
    const [address, options] = jest.mocked(WebBrowser.openBrowserAsync).mock.calls[0]!;
    expect(address).toMatch(/^https:\/\/a\.example\/api\/auth\/oidc\/start\?app=[A-Za-z0-9_-]{43}$/);
    expect(options).toEqual({ createTask: false }); // its own window would bring back the last trip's spent page
    await arrive(`code=${CODE}`);
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    const sent = server.sent[0] as { code: string; verifier: string };
    const { createHash } = jest.requireActual<typeof import('node:crypto')>('node:crypto');
    expect(sent.code).toBe(CODE);
    expect(createHash('sha256').update(sent.verifier).digest('base64url')).toBe(address.split('app=')[1]);
    expect(mockStore.has('trip')).toBe(false);
  });
  it('finishes a trip when Android closed the app meanwhile and opens it again at the address', async () => {
    mockStore.set('server', SERVER); mockStore.set('trip', JSON.stringify({ server: SERVER, verifier: 'v'.repeat(43) }));
    jest.mocked(Linking.getInitialURL).mockResolvedValue(`${SIGNED_IN_ADDRESS}?code=${CODE}`);
    await render(<App />);
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    expect(server.sent).toEqual([{ code: CODE, verifier: 'v'.repeat(43) }]);
  });
  it('says the server\'s reason in plain words when it refuses', async () => {
    await onATrip();
    await arrive('error=oidc_no_account');
    expect(await screen.findByText('Your single sign-on identity has no account here. Ask the administrator to add you.')).toBeTruthy();
    expect(server.calls).not.toContain('POST /auth/app/session');
  });
  it('is signed in when the swap\'s answer was lost but the server has the session', async () => {
    server.swap = () => { server.signedIn = true; throw new TypeError('Network request failed'); };
    await onATrip();
    await arrive(`code=${CODE}`);
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    expect(server.calls.filter((c) => c === 'POST /auth/app/session')).toHaveLength(1);
  });
  it('asks to start again when the answer was lost and there is no session', async () => {
    server.swap = () => { throw new TypeError('Network request failed'); };
    await onATrip();
    await arrive(`code=${CODE}`);
    expect(await screen.findByText('That sign-in did not finish. Start again.')).toBeTruthy();
  });
  it('ignores an address it started nothing for, and one that comes after Cancel', async () => {
    await atSignIn();
    await arrive(`code=${CODE}`);
    await fireEvent.press(screen.getByText('Single sign-on'));
    await fireEvent.press(await screen.findByText('Cancel'));
    await waitFor(() => expect(mockStore.has('trip')).toBe(false));
    await arrive(`code=${CODE}`);
    expect(server.calls).not.toContain('POST /auth/app/session');
    expect(screen.getByText('Single sign-on')).toBeTruthy();
  });
  it('is not put back on the sign-in page by an older look at who is signed in', async () => {
    let late: (r: Response) => void = () => undefined;
    mockStore.set('server', SERVER); mockStore.set('trip', JSON.stringify({ server: SERVER, verifier: 'v'.repeat(43) }));
    server.me = () => new Promise((done) => { late = done; });
    await render(<App />);
    await waitFor(() => expect(server.calls).toContain('GET /auth/me'));
    server.me = null;
    await arrive(`code=${CODE}`);
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    await act(async () => { late(json({ status: 401 }, 401)); await new Promise((done) => setTimeout(done, 20)); });
    expect(screen.getByText('Signed in as Alex')).toBeTruthy();
  });
});
