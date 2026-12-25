import { act, fireEvent, render, screen, waitFor } from '@testing-library/react-native';
import { BackHandler, Networking, StyleSheet, TextInput } from 'react-native';
import * as Linking from 'expo-linking';
import * as SecureStore from 'expo-secure-store';
import * as WebBrowser from 'expo-web-browser';
import App from './App';
import { SIGNED_IN_ADDRESS } from './src/appId';
import { missing, noteSignIn } from './src/contractWatch';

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

type SignIn = { username: string; password: string; code?: string };
/** A server that knows whether the cookie it gave works. `swap` stands in for what the swap answers. */
const server = { signedIn: false, config: CONFIG as Partial<typeof CONFIG>, calls: [] as string[], sent: [] as unknown[], swap: (): Response => { server.signedIn = true; phone.jar = true; return new Response(null, { status: 204 }); }, logout: (): Response => { server.signedIn = false; return new Response(null, { status: 204 }); }, login: (_: SignIn): Response | Promise<Response> => server.swap(), me: null as null | (() => Promise<Response>) };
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
    if (path === '/auth/login') return noteSignIn(init?.body, async (sent) => server.login(sent as SignIn));
    throw new Error(`no answer for ${path}`);
  }) as typeof fetch;
});

const arrive = (query: string) => act(async () => { for (const f of [...mockHeard]) f({ url: `${SIGNED_IN_ADDRESS}?${query}` }); });
async function atSignIn() { mockStore.set('server', SERVER); await render(<App />); await screen.findByText('Single sign-on'); }
async function onATrip() { await atSignIn(); await fireEvent.press(screen.getByText('Single sign-on')); await waitFor(() => expect(WebBrowser.openBrowserAsync).toHaveBeenCalledTimes(1)); }

/** The page and the server never disagree on who is signed in: one that shows a sign-in page over a session goes straight in next time. */
const agree = () => expect(screen.queryByText('Signed in as Alex') !== null).toBe(server.signedIn);
/** An answer the test holds back. */
const late = () => {
  let answer: (r: Response) => void = () => undefined;
  return { judge: () => new Promise<Response>((done) => { answer = done; }), land: (r: () => Response) => act(async () => { answer(r()); await new Promise((done) => setTimeout(done, 20)); }) };
};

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
  it('still says the reason when the server cannot be reached in between, once, and not for another address', async () => {
    const why = 'Your single sign-on identity has no account here. Ask the administrator to add you.';
    const noAnswer = () => Promise.reject(new TypeError('Network request failed'));
    await onATrip();
    server.me = noAnswer;
    await arrive('error=oidc_no_account');
    await screen.findByText("Can't reach your server.");
    server.me = null;
    await fireEvent.press(screen.getByText('Try again'));
    expect(await screen.findByText(why)).toBeTruthy();
    await fireEvent.press(screen.getByText('Single sign-on'));
    await screen.findByText("Sign-in isn't finished");
    server.me = noAnswer;
    await arrive('error=oidc_no_account');
    await screen.findByText("Can't reach your server.");
    await fireEvent.press(screen.getByText('Use another address'));
    await fireEvent.changeText(screen.getByLabelText('Server address'), SERVER);
    await fireEvent.press(screen.getByText('Continue'));
    await screen.findByText("Can't reach your server.");
    server.me = null;
    await fireEvent.press(screen.getByText('Try again'));
    expect(await screen.findByLabelText('Username')).toBeTruthy();
    expect(screen.queryByText(why)).toBeNull();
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
  it('is not left while its code is being swapped', async () => {
    const slow = late();
    await onATrip();
    server.swap = slow.judge as never;
    await arrive(`code=${CODE}`);
    await act(async () => { await new Promise((done) => setTimeout(done, 20)); });
    for (const name of ['Try again', 'Cancel']) expect(screen.getByRole('button', { name })).toBeDisabled();
    await fireEvent.press(screen.getByText('Cancel'));
    await slow.land(() => { server.signedIn = true; return new Response(null, { status: 204 }); });
    agree();
    expect(server.signedIn).toBe(true);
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
  it.each([['taken', true], ['refused', false]])('on its way holds the page, busy, until it is %s, so page and session agree', async (_, right) => {
    const slow = late();
    server.login = slow.judge as never;
    await fill();
    // In one moment, before the page is drawn busy: the guard itself, not only the button's state.
    await act(async () => { screen.getByLabelText('Password').props.onSubmitEditing(); void fireEvent.press(screen.getByText('a.example')); });
    expect(screen.queryByText('Connect to your Dosh')).toBeNull();
    for (const name of ['Sign in', 'Single sign-on', 'a.example']) expect(screen.getByRole('button', { name })).toBeDisabled();
    await fireEvent.press(screen.getByText('a.example'));
    await fireEvent.press(screen.getByText('Single sign-on'));
    expect(WebBrowser.openBrowserAsync).not.toHaveBeenCalled();
    await slow.land(() => { server.signedIn = right; return right ? new Response(null, { status: 204 }) : json({ status: 401, detail: 'No match.' }, 401); });
    expect(screen.queryByText('Connect to your Dosh')).toBeNull();
    agree();
    if (right) return;
    await fireEvent.press(screen.getByText('a.example'));
    expect(screen.getByText('Connect to your Dosh')).toBeTruthy();
  });
  it('on its way is answered before a browser that comes back is heard', async () => {
    await onATrip(); // Android then closes the app: the trip is kept, and the sign-in page shows
    await screen.unmount();
    await atSignIn();
    const slow = late();
    server.login = slow.judge as never;
    server.swap = () => json({ status: 400, detail: 'No.' }, 400);
    await fireEvent.changeText(screen.getByLabelText('Password'), 'secret'); await press();
    await arrive(`code=${CODE}`);
    await act(async () => { await new Promise((done) => setTimeout(done, 20)); });
    await slow.land(() => { server.signedIn = true; return new Response(null, { status: 204 }); });
    expect(server.calls).toContain('POST /auth/app/session');
    agree();
  });
});

// docs/SPEC.md 4.45. The code box is one text box; the words are the server's own.
describe('two-step sign-in', () => {
  const NEEDED = 'Enter the code from your authenticator app. If this app has no box for it, update the app.';
  const WRONG = 'That code is not right. Codes change every 30 seconds and work once.';
  const TRIES = 'Too many wrong codes. Use a backup code, or try again later. If you did not enter them, someone knows your password: change it.';
  const UNREADABLE = 'Codes from your authenticator app cannot be checked: this server has lost the key that protects them. Use a backup code, or ask an administrator to turn two-step sign-in off.';
  const APP = 'Code from your authenticator app', BACKUP = 'Backup code';
  const refuse = (status: number, code: string | undefined, detail: string) => json({ status, code, detail }, status);
  const inNow = () => { server.signedIn = true; return new Response(null, { status: 204 }); };
  /** A person with two-step sign-in on: the password alone is answered with the question, and the code by `judge`. */
  const asks = (judge: (code: string) => Response | Promise<Response> = inNow) => { server.login = ({ code }) => (code === undefined ? refuse(401, 'second_factor_needed', NEEDED) : judge(code)); };
  const box = (name = APP) => screen.getByLabelText(name);
  const type = (text: string, name = APP) => fireEvent.changeText(box(name), text);
  const press = (label: string) => fireEvent.press(screen.getByRole('button', { name: label }));
  const logins = () => server.sent as SignIn[];
  const wordsIn = (x: unknown): string => (typeof x === 'string' ? x : (x as { children: unknown[] }).children.map(wordsIn).join(''));
  const cells = () => screen.getAllByTestId('code-cell', { includeHiddenElements: true });
  const borders = () => cells().map((c) => StyleSheet.flatten(c.props.style).borderColor as string);
  async function atCode(judge?: Parameters<typeof asks>[0]) {
    asks(judge);
    await atSignIn();
    await fireEvent.changeText(box('Username'), 'alex');
    await fireEvent.changeText(box('Password'), 'secret');
    await press('Sign in');
    await screen.findByLabelText(APP);
  }

  it('asks for the code in place of both boxes, with nothing refused, and signs in with its sixth digit', async () => {
    await atCode();
    expect(screen.queryByLabelText('Username')).toBeNull();
    expect(screen.queryByLabelText('Password')).toBeNull();
    expect(screen.queryByText('Single sign-on')).toBeNull();
    expect(screen.queryByRole('alert')).toBeNull();
    for (const text of ['4', '48', '481', '4815', '48151']) await type(text);
    expect(logins()).toEqual([{ username: 'alex', password: 'secret' }]); // no code with a first attempt
    await type('481516');
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    expect(logins()).toEqual([{ username: 'alex', password: 'secret' }, { username: 'alex', password: 'secret', code: '481516' }]);
  });
  it('never sends a code with a first attempt, even after an earlier one was typed', async () => {
    await atCode(() => refuse(401, undefined, 'That username and password did not match an account.'));
    await type('481516');
    await screen.findByLabelText('Password');
    await fireEvent.changeText(box('Password'), 'secret');
    await press('Sign in');
    await screen.findByLabelText(APP);
    expect(logins().map((s) => 'code' in s)).toEqual([false, true, false]);
  });
  it('is one box a phone can fill in and paste into, over six drawn ones that are not read out', async () => {
    await atCode();
    const { props } = box(), style = StyleSheet.flatten(props.style);
    expect(props).toMatchObject({ autoComplete: 'one-time-code', textContentType: 'oneTimeCode', inputMode: 'numeric', autoFocus: true });
    expect(style.color).toMatch(/^#[0-9a-f]{6}01$/); // not 'transparent': Android draws that black, between the drawn boxes
    expect(style.opacity).toBeUndefined(); // at 0 a phone may pass over it as hidden, and offer no Paste
    expect(props.caretHidden).toBeFalsy(); // Android offers no Paste on a box whose caret is hidden
    expect(props.maxLength).toBeUndefined(); // it would cut a pasted "123 456" short
    expect(screen.queryAllByTestId('code-cell')).toHaveLength(0);
    expect(cells()).toHaveLength(6);
    await type('481');
    expect(cells().map(wordsIn)).toEqual(['4', '8', '1', '', '', '']);
    const plain = borders();
    expect(new Set(plain).size).toBe(1);
    await fireEvent(box(), 'focus');
    expect(borders().map((b, i) => b !== plain[i])).toEqual([false, false, false, true, false, false]);
    await type('48151'); await fireEvent(box(), 'blur');
    expect(new Set(borders()).size).toBe(1);
  });
  it('sends a pasted code once, and one typed while it is on its way not at all', async () => {
    const slow = late();
    await atCode(slow.judge);
    await act(async () => { const { onChangeText } = box().props; onChangeText('481 516'); onChangeText('481516'); onChangeText('999999'); });
    expect(box().props.value).toBe('481516');
    await type('123456');
    await fireEvent(box(), 'submitEditing'); // the keyboard's own Enter, which no button's state stops
    expect(box().props.value).toBe('481516');
    await slow.land(inNow);
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    expect(logins().map((s) => s.code)).toEqual([undefined, '481516']);
  });
  it.each([[401, 'second_factor_wrong', WRONG], [429, 'second_factor_tries', TRIES], [401, 'second_factor_unreadable', UNREADABLE]])('refused with %s %s, empties the code and stays, saying why', async (status, code, words) => {
    await atCode((typed) => (typed === '481516' ? refuse(status, code, words) : inNow()));
    const plain = borders()[0];
    await type('481516');
    expect((await screen.findByRole('alert')).props.children).toBe(words);
    expect(box().props.value).toBe('');
    expect(box().props.accessibilityHint).toBe(words);
    expect(screen.getByRole('alert').props.accessibilityLiveRegion).toBe('assertive'); // the focus is in the box, so TalkBack is told
    expect(new Set(borders()).size).toBe(1);
    expect(borders()[0]).not.toBe(plain);
    await type('9');
    expect(borders()[0]).toBe(plain);
    await press('Use a backup code'); // the way on is in reach, with nothing typed again
    await type('7kqm-x2dp-94tr-b6hn', BACKUP);
    expect(logins()).toHaveLength(2); // a backup code waits for the button
    await press('Sign in');
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    expect(logins().at(-1)).toEqual({ username: 'alex', password: 'secret', code: '7kqm-x2dp-94tr-b6hn' });
  });
  it('sends the same digits again when they are typed again after a refusal', async () => {
    await atCode(() => refuse(401, 'second_factor_wrong', WRONG));
    await type('481516'); await screen.findByText(WRONG);
    await type('481516');
    await waitFor(() => expect(logins()).toHaveLength(3));
  });
  it('takes a backup code in one plain box, and swapping empties what was typed and what was said', async () => {
    await atCode(() => refuse(401, 'second_factor_wrong', WRONG));
    await type('481516'); await screen.findByText(WRONG);
    await type('12');
    await press('Use a backup code');
    expect(screen.queryByText(WRONG)).toBeNull();
    expect(screen.queryByLabelText(APP)).toBeNull();
    expect(box(BACKUP).props).toMatchObject({ value: '', autoComplete: 'off', autoCapitalize: 'none', autoCorrect: false, spellCheck: false, autoFocus: true, keyboardType: 'visible-password' });
    expect(box(BACKUP).props.secureTextEntry).toBeUndefined(); // false would take the keyboard type's own bits off again
    await type('123456', BACKUP);
    await act(async () => { box(BACKUP).props.onSubmitEditing(); });
    expect((await screen.findByRole('alert')).props.children).toBe(WRONG);
    expect(box(BACKUP).props.value).toBe('');
    await type('7kqm', BACKUP);
    await press('Use your authenticator app');
    expect(box().props.value).toBe('');
    expect(screen.queryByText(WRONG)).toBeNull();
  });
  it('draws its six boxes so that every press goes through to the real one', async () => {
    await atCode();
    type Drawn = { props: { pointerEvents?: string }; parent: Drawn | null };
    for (const c of cells()) {
      let over: Drawn | null = c as unknown as Drawn;
      while (over && over.props.pointerEvents !== 'none') over = over.parent;
      expect(over).not.toBeNull();
    }
  });
  it('asks for a code when there is none to send', async () => {
    await atCode();
    await press('Sign in');
    expect(await screen.findByText('Enter the code.')).toBeTruthy();
    expect(logins()).toHaveLength(1);
  });
  it.each([[401, 'That username and password did not match an account.'], [429, 'Too many sign-in attempts. Wait a few minutes and try again.']])('any other refusal (%s) goes back to the first step, its password emptied', async (status, words) => {
    await atCode(() => refuse(status, undefined, words));
    await type('481516');
    expect(await screen.findByText(words)).toBeTruthy();
    expect(box('Password').props.value).toBe('');
    expect(box('Username').props.value).toBe('alex');
    expect(screen.queryByLabelText(APP)).toBeNull();
  });
  it('goes in when the code did its work and only the answer was lost', async () => {
    await atCode(() => { server.signedIn = true; return lost(); });
    await type('481516');
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
  });
  it('starts again when the answer was lost and nobody is signed in, since the code may be spent', async () => {
    await atCode(lost);
    await type('481516');
    expect(await screen.findByText('That sign-in did not finish. Start again.')).toBeTruthy();
    expect(box('Password').props.value).toBe('');
  });
  it('Back forgets what was typed on both steps', async () => {
    await atCode();
    await type('48');
    await press('Back');
    expect(box('Username').props.value).toBe('');
    expect(box('Password').props.value).toBe('');
    expect(screen.getByText('Single sign-on')).toBeTruthy();
    expect(logins()).toHaveLength(1);
  });
  it('is left by Android\'s Back as by its own, and Back is Android\'s again after', async () => {
    const back: Parameters<typeof BackHandler.addEventListener>[1][] = [];
    jest.spyOn(BackHandler, 'addEventListener').mockImplementation((_, f) => { back.push(f); return { remove: () => { back.splice(back.indexOf(f), 1); } }; });
    await atCode();
    expect(back).toHaveLength(1);
    await act(async () => { back.at(-1)!({} as never); });
    expect(box('Password').props.value).toBe('');
    expect(back).toHaveLength(0);
  });
  it.each([['is right', inNow], ['is wrong', () => refuse(401, 'second_factor_wrong', WRONG)]])('nothing leaves the step while a code is on its way, which %s', async (_, answer) => {
    const back: Parameters<typeof BackHandler.addEventListener>[1][] = [];
    jest.spyOn(BackHandler, 'addEventListener').mockImplementation((_, f) => { back.push(f); return { remove: () => { back.splice(back.indexOf(f), 1); } }; });
    const slow = late();
    await atCode(slow.judge);
    // In one moment, before the page is drawn busy.
    await act(async () => { box().props.onChangeText('481516'); void fireEvent.press(screen.getByText('Use a backup code')); });
    for (const name of ['Sign in', 'Use a backup code', 'Back']) expect(screen.getByRole('button', { name })).toBeDisabled();
    await press('Back');
    await press('Use a backup code');
    await act(async () => { expect(back.at(-1)!({} as never)).toBe(true); }); // taken, or Android would close the app
    expect(box().props.value).toBe('481516');
    await slow.land(answer);
    expect(screen.queryByText(WRONG) !== null).toBe(!server.signedIn);
    agree();
    if (server.signedIn) return;
    await act(async () => { back.at(-1)!({} as never); });
    expect(box('Password')).toBeTruthy();
    agree();
  });
  it('a Back pressed while a code is on its way forgets nothing', async () => {
    const back: Parameters<typeof BackHandler.addEventListener>[1][] = [];
    jest.spyOn(BackHandler, 'addEventListener').mockImplementation((_, f) => { back.push(f); return { remove: () => { back.splice(back.indexOf(f), 1); } }; });
    const slow = late();
    await atCode(slow.judge);
    await type('481516');
    await act(async () => { back.at(-1)!({} as never); });
    await slow.land(() => refuse(429, undefined, 'Too many sign-in attempts. Wait a few minutes and try again.'));
    expect(box('Username').props.value).toBe('alex');
    agree();
  });
  it('the question itself, landing late, is asked where the person still is', async () => {
    const slow = late();
    server.login = slow.judge;
    await atSignIn();
    await fireEvent.changeText(box('Password'), 'secret');
    await press('Sign in');
    await fireEvent.press(screen.getByText('a.example'));
    await slow.land(() => refuse(401, 'second_factor_needed', NEEDED));
    expect(box()).toBeTruthy();
    agree();
  });
  it('keeps the name and the password nowhere but in memory, and logs nothing', async () => {
    const said = (['log', 'info', 'warn', 'error', 'debug'] as const).map((k) => jest.spyOn(console, k));
    await atCode((typed) => (typed === '481516' ? refuse(401, 'second_factor_wrong', WRONG) : inNow()));
    await type('481516'); await screen.findByText(WRONG);
    const kept = () => JSON.stringify([...mockStore]);
    expect(kept()).toBe(JSON.stringify([['server', SERVER]]));
    await type('111111'); await screen.findByText('Signed in as Alex');
    expect(kept()).toBe(JSON.stringify([['server', SERVER]]));
    expect(said.flatMap((s) => s.mock.calls).join()).not.toMatch(/alex|secret|481516/);
    expect(server.calls.join()).not.toMatch(/alex|secret|481516/);
  });
  it('keeps its caret at the end, where a paste is told from what was there, and leaves a selection alone', async () => {
    await atCode();
    await type('4815');
    const caret = jest.fn();
    Object.assign((TextInput as unknown as { prototype: object }).prototype, { setSelection: caret }); // the test's own TextInput has none
    await fireEvent(box(), 'selectionChange', { nativeEvent: { selection: { start: 1, end: 1 } } });
    expect(caret).toHaveBeenCalledWith(4, 4);
    caret.mockClear();
    await fireEvent(box(), 'selectionChange', { nativeEvent: { selection: { start: 0, end: 4 } } });
    await fireEvent(box(), 'selectionChange', { nativeEvent: { selection: { start: 4, end: 4 } } });
    expect(caret).not.toHaveBeenCalled();
  });
});

// docs/SPEC.md 4.45: a sign-in page shows only once the server has said, after the last sign-in sent, that nobody is signed in.
describe('while nobody knows who is signed in', () => {
  const REACH = "Can't reach your server.";
  const inNow = () => { server.signedIn = true; phone.jar = true; return new Response(null, { status: 204 }); };
  const noMe = () => { server.me = () => Promise.reject(new TypeError('Network request failed')); };
  const tick = () => act(async () => { await new Promise((done) => setTimeout(done, 20)); });
  const press = (name: string) => fireEvent.press(screen.getByRole('button', { name }));
  /** Neither step of signing in is on the page. */
  const noSignIn = () => { expect(screen.queryByRole('button', { name: 'Sign in' })).toBeNull(); expect(screen.queryByText('Single sign-on')).toBeNull(); };
  const trip = () => mockStore.set('trip', JSON.stringify({ server: SERVER, verifier: 'v'.repeat(43) }));

  async function password() {
    await fireEvent.changeText(await screen.findByLabelText('Username'), 'alex');
    await fireEvent.changeText(screen.getByLabelText('Password'), 'secret');
    await press('Sign in');
  }
  async function code() {
    const judge = server.login;
    server.login = (sent) => (sent.code === undefined ? json({ status: 401, code: 'second_factor_needed', detail: 'Enter the code.' }, 401) : judge(sent));
    await password();
    await fireEvent.changeText(await screen.findByLabelText('Code from your authenticator app'), '481516');
  }
  async function swapped() { trip(); server.swap = () => server.login({} as SignIn) as Response; await arrive(`code=${CODE}`); }
  const ways: [string, () => Promise<void>][] = [['password', password], ['code', code], ['single sign-on code', swapped]];

  it.each(ways)('a %s taken, with no answer to who is signed in, ends at the page that asks again, not at a sign-in page', async (_, signIn) => {
    await atSignIn();
    server.login = () => { noMe(); return inNow(); };
    await signIn();
    expect(await screen.findByText(REACH)).toBeTruthy();
    noSignIn();
    expect(server.signedIn).toBe(true);
    server.me = null;
    await press('Try again');
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    agree();
  });
  it.each(ways)('a %s with no answer to anything ends there too, and Try again shows the sign-in page once nobody is signed in', async (_, signIn) => {
    await atSignIn();
    server.login = () => { noMe(); return lost(); };
    await signIn();
    expect(await screen.findByText(REACH)).toBeTruthy();
    noSignIn();
    server.me = null;
    await press('Try again');
    expect((await screen.findByLabelText('Password')).props.value).toBe('');
    expect(screen.queryByRole('alert')).toBeNull();
    agree();
  });
  it('the same address typed again goes in, where the session is, and reads the server\'s sign-in once', async () => {
    await atSignIn();
    server.login = () => { noMe(); return inNow(); };
    await password();
    await screen.findByText(REACH);
    await press('Use another address');
    expect(screen.getByText('Connect to your Dosh')).toBeTruthy();
    server.me = null; server.calls.length = 0;
    await fireEvent.changeText(screen.getByLabelText('Server address'), 'a.example');
    await press('Continue');
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    agree();
    expect(server.calls.filter((c) => c === 'GET /auth/config')).toHaveLength(1);
  });
  it('an address whose server does not say who is signed in is kept, and asked again', async () => {
    server.signedIn = true; noMe();
    await render(<App />);
    await fireEvent.changeText(await screen.findByLabelText('Server address'), 'a.example');
    await press('Continue');
    expect(await screen.findByText(REACH)).toBeTruthy();
    expect(mockStore.get('server')).toBe(SERVER);
    noSignIn();
  });
  it('an address with nobody signed in shows its sign-in page, its sign-in read once', async () => {
    await render(<App />);
    await fireEvent.changeText(await screen.findByLabelText('Server address'), 'a.example');
    await press('Continue');
    expect(await screen.findByLabelText('Password')).toBeTruthy();
    agree();
    expect(server.calls.filter((c) => c === 'GET /auth/config')).toHaveLength(1);
  });
  it.each(ways)('the page made again while a %s is on its way waits for its answer', async (_, signIn) => {
    await atSignIn();
    const slow = late();
    server.login = slow.judge;
    await signIn();
    await tick();
    await screen.unmount();
    await render(<App />);
    await tick();
    expect(screen.getByLabelText('Connecting')).toBeTruthy();
    noSignIn();
    await slow.land(inNow);
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    agree();
  });
  it('the page made again after a refused sign-in shows the sign-in page', async () => {
    await atSignIn();
    const slow = late();
    server.login = slow.judge;
    await password();
    await screen.unmount();
    await render(<App />);
    await slow.land(() => json({ status: 401, detail: 'No match.' }, 401));
    expect(await screen.findByLabelText('Password')).toBeTruthy();
    agree();
  });
  it('the page made again clears no cookie a sign-in on its way has brought, though the last sign-out left its mark', async () => {
    mockStore.set('signedOut', '1');
    await atSignIn();
    let me: () => void = () => undefined;
    server.login = () => { inNow(); server.me = () => new Promise((done) => { me = () => done(json(ME)); }); return lost(); };
    await password();
    await tick();
    await screen.unmount();
    await render(<App />);
    await tick();
    server.me = null;
    await act(async () => { me(); });
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    expect(phone.jar).toBe(true);
    agree();
  });
  it('a sign-in that ended with nobody signed in leaves the last sign-out\'s mark', async () => {
    mockStore.set('signedOut', '1');
    await atSignIn();
    server.login = () => lost();
    await password();
    await screen.findByText('That sign-in did not finish. Start again.');
    expect(mockStore.get('signedOut')).toBe('1');
    agree();
  });
  it('a password taken takes the last sign-out\'s mark away, whoever answers after', async () => {
    mockStore.set('signedOut', '1');
    await atSignIn();
    server.login = () => { noMe(); return inNow(); };
    await password();
    await screen.findByText(REACH);
    server.me = null;
    await screen.unmount();
    await render(<App />);
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
  });
  it('a browser that would not open does not put the sign-in page over a code being swapped', async () => {
    let fail: () => void = () => undefined;
    jest.mocked(WebBrowser.openBrowserAsync).mockReturnValue(new Promise((_, no) => { fail = () => no(new Error('gone')); }));
    await atSignIn();
    await press('Single sign-on');
    await screen.findByText("Sign-in isn't finished");
    const slow = late();
    server.swap = slow.judge as never;
    await arrive(`code=${CODE}`);
    await waitFor(() => expect(server.calls).toContain('POST /auth/app/session'));
    await act(async () => { fail(); });
    await slow.land(inNow);
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    agree();
  });
  it('the page that asks again is busy while a browser\'s code is being swapped', async () => {
    noMe();
    mockStore.set('server', SERVER);
    await render(<App />);
    await screen.findByText(REACH);
    trip();
    const slow = late();
    server.swap = slow.judge as never;
    await arrive(`code=${CODE}`);
    await waitFor(() => expect(server.calls).toContain('POST /auth/app/session'));
    for (const name of ['Try again', 'Use another address']) expect(screen.getByRole('button', { name })).toBeDisabled();
    await press('Use another address');
    expect(screen.queryByText('Connect to your Dosh')).toBeNull();
    server.me = null;
    await slow.land(inNow);
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    agree();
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

it('asks its server to sign in as contract.json lists, the code included', () => expect(missing()).toEqual([]));
