import { act, fireEvent, render, screen, waitFor } from '@testing-library/react-native';
import { Networking } from 'react-native';
import * as Linking from 'expo-linking';
import * as SecureStore from 'expo-secure-store';
import * as WebBrowser from 'expo-web-browser';
import App from './App';
import { SIGNED_IN_ADDRESS } from './src/appId';

jest.mock('./src/SignedIn', () => {
  const { Text } = jest.requireActual<typeof import('react-native')>('react-native');
  const { useState } = jest.requireActual<typeof import('react')>('react');
  let visits = 0;
  const Visit = () => { const [n] = useState(() => ++visits); return <Text testID="visit">{n}</Text>; };
  return { SignedIn: ({ me, onSignOut, onEnded }: { me: { displayName: string }; onSignOut: (going: () => void) => void; onEnded: () => void }) => (
    <><Text>{`Signed in as ${me.displayName}`}</Text><Text onPress={() => onSignOut(() => mockGoing())}>Sign out</Text><Text onPress={onEnded}>the server says 401</Text><Visit /></>) };
});

/** Told by the app when a press of Sign out goes ahead, which is when the page drops what it was still to send. */
const mockGoing = jest.fn();
const mockStore = new Map<string, string>();
jest.mock('expo-secure-store', () => ({
  getItemAsync: jest.fn(async (k: string) => mockStore.get(k) ?? null),
  setItemAsync: async (k: string, v: string) => { mockStore.set(k, v); },
  deleteItemAsync: jest.fn(async (k: string) => { mockStore.delete(k); }),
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
const server = { signedIn: false, config: CONFIG as Partial<typeof CONFIG>, calls: [] as string[], sent: [] as unknown[], swap: (): Response => { server.signedIn = true; phone.jar = true; return new Response(null, { status: 204 }); }, logout: (): Response => { server.signedIn = false; return new Response(null, { status: 204 }); }, login: (): Response => server.swap(), me: null as null | (() => Promise<Response>) };
/** The phone's cookies: cleared in memory at once, and back from disk when the app is closed before Android writes that down. */
const phone = { jar: true };
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

beforeEach(() => {
  mockStore.clear();
  mockHeard.length = 0;
  jest.mocked(WebBrowser.openBrowserAsync).mockClear();
  jest.mocked(Linking.getInitialURL).mockResolvedValue(null);
  jest.mocked(SecureStore.getItemAsync).mockImplementation(async (k) => mockStore.get(k) ?? null);
  jest.mocked(SecureStore.deleteItemAsync).mockImplementation(async (k) => { mockStore.delete(k); });
  jest.mocked(WebBrowser.openBrowserAsync).mockResolvedValue({ type: 'opened' } as never);
  phone.jar = true;
  jest.restoreAllMocks();
  jest.spyOn(Networking, 'clearCookies').mockImplementation((done) => { phone.jar = false; done(true); });
  Object.assign(server, { signedIn: false, config: CONFIG, calls: [], sent: [], me: null, login: () => server.swap(), logout: () => { server.signedIn = false; return new Response(null, { status: 204 }); }, swap: () => { server.signedIn = true; phone.jar = true; return new Response(null, { status: 204 }); } });
  global.fetch = jest.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input).replace(`${SERVER}/api`, '');
    server.calls.push(`${init?.method} ${path}`);
    if (typeof init?.body === 'string') server.sent.push(JSON.parse(init.body));
    if (path === '/auth/me') return server.me ? server.me() : server.signedIn && phone.jar ? json(ME) : json({ status: 401 }, 401);
    if (path === '/auth/config') return json(server.config);
    if (path === '/auth/app/session') return server.swap();
    if (path === '/auth/logout') return server.logout();
    if (path === '/auth/login') return server.login();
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

const lost = (): Response => { throw new TypeError('Network request failed'); };

describe('signing out', () => {
  it('tells the page it is going only when a press goes ahead, not when it is turned away while busy', async () => {
    mockStore.set('server', SERVER); server.signedIn = true;
    mockGoing.mockClear();
    await render(<App />);
    let answer = (_: Response) => undefined as void;
    server.logout = () => new Promise<Response>((go) => { answer = go; }) as never;
    await fireEvent.press(await screen.findByText('Sign out'));
    expect(mockGoing).toHaveBeenCalledTimes(1);
    await waitFor(() => expect(server.calls).toContain('POST /auth/logout'));
    await fireEvent.press(screen.getByText('Sign out'));
    expect(mockGoing).toHaveBeenCalledTimes(1);
    await act(async () => { answer(new Response(null, { status: 204 })); });
  });
  it('holds when there is no signal and the app is closed before Android writes the cleared cookies down', async () => {
    mockStore.set('server', SERVER); server.signedIn = true;
    const first = await render(<App />);
    server.logout = lost;
    await fireEvent.press(await screen.findByText('Sign out'));
    await screen.findByText('Single sign-on');
    await first.unmount();
    phone.jar = true; // the cookie, read back from disk
    await render(<App />);
    expect(await screen.findByText('Single sign-on')).toBeTruthy();
    expect(screen.queryByText('Signed in as Alex')).toBeNull();
  });
  it('holds when the app is closed while the server is still being told', async () => {
    mockStore.set('server', SERVER); server.signedIn = true;
    const first = await render(<App />);
    let answer = (_: Response) => undefined as void;
    server.logout = () => new Promise<Response>((go) => { answer = go; }) as never;
    await fireEvent.press(await screen.findByText('Sign out'));
    await waitFor(() => expect(server.calls).toContain('POST /auth/logout'));
    await first.unmount();
    await render(<App />);
    expect(await screen.findByText('Single sign-on')).toBeTruthy();
    await act(async () => { answer(new Response(null, { status: 204 })); }); // nothing is left to finish after the test
  });
  it.each(['Sign out', 'the server says 401'])('starts afresh when the server still knows the person after "%s"', async (words) => {
    mockStore.set('server', SERVER); server.signedIn = true;
    await render(<App />);
    const visit = () => screen.getByTestId('visit').props.children as number;
    await screen.findByText('Signed in as Alex');
    const before = visit();
    server.logout = lost;
    // A read on its way as the cookies went brings back a renewed one.
    jest.mocked(Networking.clearCookies).mockImplementationOnce((done) => { phone.jar = true; done(true); });
    await fireEvent.press(screen.getByText(words));
    await waitFor(() => expect(visit()).toBe(before + 1));
    expect(screen.getByText('Signed in as Alex')).toBeTruthy();
  });
  it('is done for the person when the server no longer knows the session, its cookie included', async () => {
    mockStore.set('server', SERVER); server.signedIn = true;
    await render(<App />);
    await screen.findByText('Signed in as Alex');
    server.signedIn = false;
    await fireEvent.press(screen.getByText('the server says 401'));
    expect(await screen.findByText('Single sign-on')).toBeTruthy();
    expect(phone.jar).toBe(false);
  });
  it('does not outlive the next sign-in', async () => {
    mockStore.set('server', SERVER); mockStore.set('signedOut', '1');
    const first = await render(<App />);
    await fireEvent.changeText(await screen.findByLabelText('Username'), ' alex ');
    await fireEvent.changeText(screen.getByLabelText('Password'), 'secret');
    await fireEvent.press(screen.getAllByText('Sign in').at(-1)!);
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    expect(server.sent).toEqual([{ username: 'alex', password: 'secret' }]);
    await first.unmount();
    await render(<App />);
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
  });
});

describe('a password', () => {
  const fill = async () => { await atSignIn(); await fireEvent.changeText(screen.getByLabelText('Username'), 'alex'); await fireEvent.changeText(screen.getByLabelText('Password'), 'secret'); };
  const press = () => fireEvent.press(screen.getAllByText('Sign in').at(-1)!);
  it('that worked is not asked for again when only its answer was lost', async () => {
    server.login = () => { server.signedIn = true; return lost(); };
    await fill(); await press();
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    expect(server.calls.filter((c) => c === 'POST /auth/login')).toHaveLength(1);
  });
  it('shown, is hidden again when the sign-in is sent, even when it is refused (docs/SPEC.md 4.44)', async () => {
    server.login = () => json({ status: 401, detail: 'That username and password did not match an account.' }, 401);
    await fill();
    await fireEvent.press(screen.getByRole('button', { name: 'Show password' }));
    expect(screen.getByLabelText('Password').props.secureTextEntry).toBe(false);
    await press();
    expect(await screen.findByText('That username and password did not match an account.')).toBeTruthy();
    expect(screen.getByLabelText('Password').props.secureTextEntry).toBe(true);
    expect(screen.getByRole('button', { name: 'Show password' })).toBeTruthy();
  });
  it('refused shows the server\'s words, and is emptied from the box', async () => {
    server.login = () => json({ status: 401, detail: 'That username and password did not match an account.' }, 401);
    await fill(); await press();
    expect(await screen.findByText('That username and password did not match an account.')).toBeTruthy();
    expect(screen.getByLabelText('Password').props.value).toBe('');
  });
  it('is shown only while its eye is pressed, and is hidden again on a fresh draw (docs/SPEC.md 4.44)', async () => {
    await fill();
    expect(screen.getByLabelText('Password').props.secureTextEntry).toBe(true);
    await fireEvent.press(screen.getByRole('button', { name: 'Show password' }));
    expect(screen.getByLabelText('Password').props.secureTextEntry).toBe(false);
    expect(screen.getByRole('button', { name: 'Hide password' }).props.accessibilityState).toMatchObject({ checked: true });
    await fireEvent.press(screen.getByRole('button', { name: 'Hide password' }));
    expect(screen.getByLabelText('Password').props.secureTextEntry).toBe(true);
    expect(screen.getByRole('button', { name: 'Show password' }).props.accessibilityState).toMatchObject({ checked: false });
    await fireEvent.press(screen.getByRole('button', { name: 'Show password' }));
    await fireEvent.press(screen.getByText('a.example')); // to the address page and back: the box is drawn afresh
    await fireEvent.changeText(screen.getByLabelText('Server address'), 'a.example');
    await fireEvent.press(screen.getByText('Continue'));
    expect((await screen.findByLabelText('Password')).props.secureTextEntry).toBe(true);
  });
  it('sent twice in one moment is sent once', async () => {
    await fill();
    await act(async () => { const box = screen.getByLabelText('Password'); box.props.onSubmitEditing(); box.props.onSubmitEditing(); });
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    expect(server.calls.filter((c) => c === 'POST /auth/login')).toHaveLength(1);
  });
  it('answered after the person moved to another address changes nothing', async () => {
    let late: (r: Response) => void = () => undefined;
    server.login = () => new Promise<Response>((done) => { late = done; }) as never;
    await fill(); await press();
    await fireEvent.press(screen.getByText('a.example'));
    expect(await screen.findByText('Connect to your Dosh')).toBeTruthy();
    await act(async () => { server.signedIn = true; late(new Response(null, { status: 204 })); await new Promise((done) => setTimeout(done, 20)); });
    expect(screen.getByText('Connect to your Dosh')).toBeTruthy();
  });
});

describe('an address', () => {
  const connect = async (text = 'a.example') => { await render(<App />); await fireEvent.changeText(await screen.findByLabelText('Server address'), text); await fireEvent.press(screen.getByText('Continue')); };
  it.each([['nothing at all', () => new Response(null, { status: 204 })], ['an empty page', () => new Response('', { status: 200 })], ['null', () => json(null)], ['a list', () => json([])],
    ['words where a name goes', () => json({ ...CONFIG, oidcLabel: {} })], ['a web page', () => new Response('<html>', { status: 200 })]])('that answers with %s is refused and not kept', async (_, answer) => {
    const real = global.fetch;
    global.fetch = jest.fn(async () => answer()) as typeof fetch;
    await connect();
    expect(await screen.findByText('No Dosh server answered at that address.')).toBeTruthy();
    expect(mockStore.has('server')).toBe(false);
    global.fetch = real;
  });
  it('kept from before that now answers nonsense offers another, and never draws it', async () => {
    mockStore.set('server', SERVER); global.fetch = jest.fn(async () => json({})) as typeof fetch;
    await render(<App />);
    expect(await screen.findByText('Use another address')).toBeTruthy();
  });
  it('that is another server leaves the old one\'s cookies and half-made trip behind', async () => {
    mockStore.set('trip', JSON.stringify({ server: 'https://old.example', verifier: 'v'.repeat(43) }));
    await connect();
    expect(await screen.findByText('Single sign-on')).toBeTruthy();
    expect(mockStore.get('server')).toBe(SERVER);
    expect(mockStore.has('trip')).toBe(false);
    expect(Networking.clearCookies).toHaveBeenCalledTimes(1);
  });
});

describe('a phone that lets the app down', () => {
  it('asks for the address again when it can no longer read what was kept', async () => {
    jest.mocked(SecureStore.getItemAsync).mockRejectedValue(new Error('DecryptException'));
    await render(<App />);
    expect(await screen.findByText('Connect to your Dosh')).toBeTruthy();
  });
  it('takes an unreadable trip for none', async () => {
    mockStore.set('server', SERVER); mockStore.set('trip', '{not json');
    jest.mocked(Linking.getInitialURL).mockResolvedValue(`${SIGNED_IN_ADDRESS}?code=${CODE}`);
    await render(<App />);
    expect(await screen.findByText('Single sign-on')).toBeTruthy();
  });
  it('says so when there is no browser to open', async () => {
    await atSignIn();
    jest.mocked(WebBrowser.openBrowserAsync).mockRejectedValue(new Error('NoMatchingActivityException'));
    await fireEvent.press(screen.getByText('Single sign-on'));
    expect(await screen.findByText('This phone could not open a browser to sign in with.')).toBeTruthy();
    expect(mockStore.has('trip')).toBe(false);
  });
  it('swaps a code once when the same address comes twice at once', async () => {
    await onATrip();
    await act(async () => { for (let n = 0; n < 2; n++) for (const f of [...mockHeard]) f({ url: `${SIGNED_IN_ADDRESS}?code=${CODE}` }); });
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    expect(server.calls.filter((c) => c === 'POST /auth/app/session')).toHaveLength(1);
  });
  it('uses no trip whose secret it could not put away, and is not left waiting', async () => {
    mockStore.set('server', SERVER); mockStore.set('trip', JSON.stringify({ server: SERVER, verifier: 'v'.repeat(43) }));
    jest.mocked(SecureStore.deleteItemAsync).mockRejectedValue(new Error('no space left'));
    jest.mocked(Linking.getInitialURL).mockResolvedValue(`${SIGNED_IN_ADDRESS}?code=${CODE}`);
    await render(<App />);
    expect(await screen.findByText('Single sign-on')).toBeTruthy();
    expect(server.calls).not.toContain('POST /auth/app/session');
  });
  it('keeps a swap under way when the app\'s first look reads the same address after it', async () => {
    let first: (url: string) => void = () => undefined;
    jest.mocked(Linking.getInitialURL).mockReturnValue(new Promise((done) => { first = done; }));
    mockStore.set('server', SERVER); mockStore.set('trip', JSON.stringify({ server: SERVER, verifier: 'v'.repeat(43) }));
    let late: () => void = () => undefined;
    server.swap = () => new Promise<Response>((done) => { late = () => { server.signedIn = true; done(new Response(null, { status: 204 })); }; }) as never;
    await render(<App />);
    await arrive(`code=${CODE}`);
    await waitFor(() => expect(server.calls).toContain('POST /auth/app/session'));
    await act(async () => { first(`${SIGNED_IN_ADDRESS}?code=${CODE}`); await new Promise((done) => setTimeout(done, 20)); });
    await act(async () => { late(); await new Promise((done) => setTimeout(done, 20)); });
    expect(screen.getByText('Signed in as Alex')).toBeTruthy();
  });
  it('does not keep an address the person is no longer waiting for', async () => {
    await render(<App />);
    await fireEvent.changeText(await screen.findByLabelText('Server address'), 'b.example');
    mockStore.set('server', SERVER); mockStore.set('trip', JSON.stringify({ server: SERVER, verifier: 'v'.repeat(43) }));
    const real = global.fetch;
    let late: () => void = () => undefined;
    global.fetch = jest.fn((input: RequestInfo | URL, init?: RequestInit) => (String(input).startsWith('https://b.example') ? new Promise<Response>((done) => { late = () => done(json(CONFIG)); }) : real(input, init))) as typeof fetch;
    await fireEvent.press(screen.getByText('Continue'));
    await arrive(`code=${CODE}`);
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    await act(async () => { late(); await new Promise((done) => setTimeout(done, 20)); });
    expect(mockStore.get('server')).toBe(SERVER);
    expect(Networking.clearCookies).not.toHaveBeenCalled();
    expect(screen.getByText('Signed in as Alex')).toBeTruthy();
  });
});
