import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import App from './App';
import { resetBackForTests } from './src/back';
import { missing, noteSignIn } from './src/contractWatch';
import { page } from './src/fullSite';
import { WebRoot } from './src/WebRoot';

// The phone version on the web (docs/SPEC.md 4.44): the same App, run by React Native for Web.
jest.mock('./src/SignedIn', () => {
  const { Text } = jest.requireActual<typeof import('react-native')>('react-native');
  return { SignedIn: ({ me, onSignOut }: { me: { displayName: string }; onSignOut: (going: () => void) => void }) => (
    <><Text>{`Signed in as ${me.displayName}`}</Text><Text accessibilityRole="button" onPress={() => onSignOut(() => undefined)}>Sign out</Text></>) };
});
jest.mock('expo-font', () => ({ useFonts: jest.fn(() => [true, null]) }));

const ORIGIN = window.location.origin;
const ME = { id: 'u1', username: 'alex', displayName: 'Alex', isAdmin: true, hasPassword: true, hasOidc: true, lastSignedInAt: null };
const CONFIG = { appName: 'Budgie', passwordEnabled: true, oidcEnabled: true, oidcLabel: 'Single sign-on', needsSetup: false, oidcIconUrl: null, appSignIn: true };
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

type SignIn = { username: string; password: string; code?: string };
const server = {
  signedIn: false, config: CONFIG as Partial<typeof CONFIG>, calls: [] as string[],
  me: null as null | (() => Promise<Response>), logout: null as null | (() => Promise<Response>), login: null as null | ((sent: SignIn) => Response | Promise<Response>), sent: [] as SignIn[], configAnswer: null as null | (() => Promise<Response>),
};

beforeEach(() => {
  window.localStorage.clear();
  window.history.replaceState(null, '', '/phone/');
  document.title = '';
  Object.assign(server, { signedIn: false, config: CONFIG, calls: [], me: null, logout: null, login: null, sent: [], configAnswer: null });
  resetBackForTests();
  jest.spyOn(page, 'open').mockImplementation(() => undefined);
  global.fetch = jest.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    server.calls.push(`${init?.method} ${url}`);
    const path = url.replace(`${ORIGIN}/api`, '');
    if (path === '/auth/me') return server.me ? server.me() : server.signedIn ? json(ME) : json({ status: 401 }, 401);
    if (path === '/auth/config') return server.configAnswer ? server.configAnswer() : json(server.config);
    if (path === '/auth/login') {
      return noteSignIn(init?.body, async (sent) => {
        server.sent.push(sent as SignIn);
        if (server.login) return server.login(sent as SignIn);
        server.signedIn = true;
        return new Response(null, { status: 204 });
      });
    }
    if (path === '/auth/logout') { if (server.logout) return server.logout(); server.signedIn = false; return new Response(null, { status: 204 }); }
    throw new Error(`no answer for ${url}`);
  }) as typeof fetch;
});
afterEach(() => jest.restoreAllMocks());

const noAnswer = () => Promise.reject(new TypeError('Failed to fetch'));

describe('opening the phone version', () => {
  it('asks for no address: the server is the page\'s own origin', async () => {
    render(<App />);
    expect(await screen.findByLabelText('Username')).toBeTruthy();
    expect(screen.queryByText('Connect to your Dosh')).toBeNull();
    expect(screen.queryByLabelText('Server address')).toBeNull();
    expect(server.calls).toContain(`GET ${ORIGIN}/api/auth/me`);
    expect(server.calls.every((c) => c.includes(`${ORIGIN}/api/`))).toBe(true);
  });
  it('goes straight in while the browser\'s session works', async () => {
    server.signedIn = true;
    render(<App />);
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
  });
  it('offers no other address when the server cannot be reached', async () => {
    server.me = noAnswer;
    render(<App />);
    expect(await screen.findByText("Can't reach your server.")).toBeTruthy();
    expect(screen.queryByText('Use another address')).toBeNull();
  });
  it('names the page from the server\'s app name before drawing anything', async () => {
    let answer: (r: Response) => void = () => undefined;
    server.configAnswer = () => new Promise<Response>((done) => { answer = done; });
    const { container } = render(<WebRoot />);
    await waitFor(() => expect(server.calls).toContain(`GET ${ORIGIN}/api/auth/config`));
    expect(container.textContent).toBe('');
    server.configAnswer = null; // the sign-in page reads it again
    await act(async () => { answer(json(CONFIG)); });
    expect(await screen.findByLabelText('Username')).toBeTruthy();
    expect(document.title).toBe('Budgie');
    expect(document.querySelector('meta[name="apple-mobile-web-app-title"]')?.getAttribute('content')).toBe('Budgie');
  });
  it('still opens when the server\'s name cannot be read, and leaves the title empty', async () => {
    server.configAnswer = noAnswer; server.me = noAnswer;
    render(<WebRoot />);
    expect(await screen.findByText("Can't reach your server.")).toBeTruthy();
    expect(document.title).toBe('');
  });
});

describe('signing in on the web', () => {
  it('takes a password, with no single sign-on button while the server has none', async () => {
    server.config = { ...CONFIG, oidcEnabled: false };
    render(<App />);
    expect(await screen.findByLabelText('Password')).toBeTruthy();
    expect(screen.queryByText('Single sign-on')).toBeNull();
    fireEvent.change(screen.getByLabelText('Username'), { target: { value: 'alex' } });
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'pw' } });
    fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
  });
  it('leaves for the provider through the server, to come back to the phone version, and can be pressed again', async () => {
    // `appSignIn` is the Android app's: the web version's trip is the website's own, so it makes no difference here
    server.config = { ...CONFIG, oidcLabel: 'Hill Sign-in', appSignIn: false };
    render(<App />);
    const button = await screen.findByRole('button', { name: 'Hill Sign-in' });
    fireEvent.click(button);
    expect(page.open).toHaveBeenCalledWith('/api/auth/oidc/start?returnUrl=/phone/');
    fireEvent.click(button); // the browser brought the page back (Back, or an iPhone's Done)
    expect(page.open).toHaveBeenCalledTimes(2);
    expect(screen.queryByText('Update your server to use single sign-on here.')).toBeNull();
    expect(screen.queryByText("Sign-in isn't finished")).toBeNull();
  });
  it('asks again who is signed in when the browser brings the page back as it was, and only then', async () => {
    const back = (persisted: boolean) => act(async () => { window.dispatchEvent(Object.assign(new Event('pageshow'), { persisted })); });
    render(<App />);
    await screen.findByLabelText('Username');
    server.signedIn = true; // signed in on the full site, or at the provider, then Back
    const asked = server.calls.length;
    await back(false);
    expect(server.calls.length).toBe(asked);
    await back(true);
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    server.signedIn = false; // and signed out there
    await back(true);
    expect(await screen.findByLabelText('Username')).toBeTruthy();
    expect(screen.queryByText('Signed in as Alex')).toBeNull();
  });
  it('does not leave for the full site while a password is being checked', async () => {
    let answer: (r: Response) => void = () => undefined;
    server.login = () => new Promise((done) => { answer = done; });
    render(<App />);
    fireEvent.change(await screen.findByLabelText('Password'), { target: { value: 'pw' } });
    act(() => { fireEvent.click(screen.getByRole('button', { name: 'Sign in' })); fireEvent.click(screen.getByRole('button', { name: 'Full site' })); });
    expect(page.open).not.toHaveBeenCalled();
    expect(screen.getByRole('button', { name: 'Full site' }).getAttribute('aria-disabled')).toBe('true');
    await act(async () => { answer(new Response('{}', { status: 401 })); });
    await waitFor(() => expect(screen.getByRole('button', { name: 'Full site' }).getAttribute('aria-disabled')).not.toBe('true'));
  });
  it('does not leave while a password is being checked', async () => {
    const real = global.fetch;
    let answer: () => void = () => undefined;
    global.fetch = jest.fn((input: RequestInfo | URL, init?: RequestInit) => (String(input).endsWith('/auth/login')
      ? new Promise<Response>((done) => { answer = () => { server.signedIn = true; done(new Response(null, { status: 204 })); }; }) : real(input, init))) as typeof fetch;
    render(<App />);
    fireEvent.change(await screen.findByLabelText('Password'), { target: { value: 'pw' } });
    fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));
    fireEvent.click(screen.getByRole('button', { name: 'Single sign-on' }));
    expect(page.open).not.toHaveBeenCalled();
    await act(async () => { answer(); });
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
  });
  it('says a refused single sign-on once, and takes its code out of the address', async () => {
    window.history.replaceState(null, '', '/phone/?error=oidc_no_account');
    const { unmount } = render(<App />);
    expect(await screen.findByText('Your single sign-on identity has no account here. Ask the administrator to add you.')).toBeTruthy();
    expect(window.location.pathname + window.location.search).toBe('/phone/');
    unmount();
    render(<App />);
    await screen.findByLabelText('Password');
    expect(screen.queryByRole('alert')).toBeNull();
  });
  it('keeps a refusal\'s words until a sign-in page can say them, when the first read gets no answer', async () => {
    server.me = noAnswer;
    window.history.replaceState(null, '', '/phone/?error=oidc_no_account');
    render(<App />);
    expect(await screen.findByText("Can't reach your server.")).toBeTruthy();
    server.me = null;
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('Your single sign-on identity has no account here. Ask the administrator to add you.')).toBeTruthy();
  });
  it('says nothing for a code it does not know', async () => {
    window.history.replaceState(null, '', '/phone/?error=call%20this%20number');
    render(<App />);
    await screen.findByLabelText('Password');
    expect(screen.queryByRole('alert')).toBeNull();
    expect(window.location.search).toBe('');
  });
  it('goes straight in, saying nothing, when a refusal comes back to someone signed in', async () => {
    server.signedIn = true;
    window.history.replaceState(null, '', '/phone/?error=oidc_failed');
    render(<App />);
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    expect(window.location.search).toBe('');
  });
  it('with passwords off offers single sign-on and the full site, with no form', async () => {
    server.config = { ...CONFIG, passwordEnabled: false, oidcLabel: 'Hill Sign-in' };
    render(<App />);
    expect(await screen.findByRole('button', { name: 'Hill Sign-in' })).toBeTruthy();
    expect(screen.queryByLabelText('Username')).toBeNull();
    expect(screen.queryByLabelText('Password')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Sign in' })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Full site' }));
    expect(window.localStorage.getItem('phone-site')).toBe('full');
    expect(page.open).toHaveBeenCalledWith('/budget'); // never `/`, which would move a phone straight back
  });
  it('hides the password again when the sign-in is sent, even when it is refused', async () => {
    const real = global.fetch;
    global.fetch = jest.fn(async (input: RequestInfo | URL, init?: RequestInit) => (String(input).endsWith('/auth/login')
      ? json({ status: 401, detail: 'That username and password did not match an account.' }, 401) : real(input, init))) as typeof fetch;
    render(<App />);
    fireEvent.change(await screen.findByLabelText('Username'), { target: { value: 'alex' } });
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'pw' } });
    fireEvent.click(screen.getByRole('button', { name: 'Show password' }));
    const box = screen.getByLabelText('Password') as HTMLInputElement;
    expect(box.type).toBe('text');
    fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));
    expect(await screen.findByText('That username and password did not match an account.')).toBeTruthy();
    expect(box.type).toBe('password');
    expect(screen.getByLabelText('Password')).toBe(box); // the same box, so the focus and the keyboard stay
    expect(screen.getByRole('button', { name: 'Show password' })).toBeTruthy();
  });
  it('offers the full site beneath the form', async () => {
    render(<App />);
    await screen.findByLabelText('Password');
    fireEvent.click(screen.getByRole('button', { name: 'Full site' }));
    expect(window.localStorage.getItem('phone-site')).toBe('full');
    expect(page.open).toHaveBeenCalledWith('/budget'); // never `/`, which would move a phone straight back
  });
  it('shows the password only while its eye is pressed, and starts hidden on a fresh draw', async () => {
    const { unmount } = render(<App />);
    const box = await screen.findByLabelText('Password') as HTMLInputElement;
    expect(box.type).toBe('password');
    box.focus();
    expect(fireEvent.mouseDown(screen.getByRole('button', { name: 'Show password' }))).toBe(false); // the focus stays in the box
    fireEvent.click(screen.getByRole('button', { name: 'Show password' }));
    expect(box.type).toBe('text');
    const eye = screen.getByRole('button', { name: 'Hide password' });
    expect(eye.getAttribute('aria-pressed')).toBe('true');
    fireEvent.click(eye);
    expect(box.type).toBe('password');
    expect(screen.getByRole('button', { name: 'Show password' }).getAttribute('aria-pressed')).toBe('false');
    fireEvent.click(screen.getByRole('button', { name: 'Show password' }));
    expect(box.type).toBe('text');
    unmount();
    render(<App />);
    expect((await screen.findByLabelText('Password') as HTMLInputElement).type).toBe('password');
  });
});

// docs/SPEC.md 4.45: the same second step, here with the box as the browser sees it.
describe('two-step sign-in on the web', () => {
  const WRONG = 'That code is not right. Codes change every 30 seconds and work once.';
  const APP = 'Code from your authenticator app';
  const refuse = (code: string, detail: string) => json({ status: 401, code, detail }, 401);
  const box = (name = APP) => screen.getByLabelText(name) as HTMLInputElement;
  const type = (value: string, name = APP) => fireEvent.change(box(name), { target: { value } });
  const settle = () => act(async () => { await new Promise((done) => setTimeout(done, 50)); });
  beforeEach(settle); // the last test's page gives its history entry back as it goes, which is not this one's Back
  /** The browser's own Back or Forward, done once the page has heard of it. */
  const move = (way: 'back' | 'forward') => act(async () => {
    const heard = new Promise((done) => { window.addEventListener('popstate', done, { once: true }); });
    window.history[way]();
    await heard;
  });
  async function atCode(right = '481516') {
    server.login = ({ code }) => {
      if (code === undefined) return refuse('second_factor_needed', 'Enter the code from your authenticator app. If this app has no box for it, update the app.');
      if (code !== right) return refuse('second_factor_wrong', WRONG);
      server.signedIn = true;
      return new Response(null, { status: 204 });
    };
    render(<App />);
    fireEvent.change(await screen.findByLabelText('Username'), { target: { value: 'alex' } });
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'pw' } });
    box('Password').focus();
    fireEvent.keyDown(box('Password'), { key: 'Enter' });
    await screen.findByLabelText(APP);
  }
  it('is one real box, seen by the browser and by a password manager, with the focus', async () => {
    await atCode();
    await settle(); // the password box's own leaving, which Enter asks for
    expect(document.querySelectorAll('input')).toHaveLength(1);
    expect(document.activeElement).toBe(box());
    expect([box().type, box().inputMode || box().getAttribute('inputmode'), box().getAttribute('autocomplete'), box().readOnly]).toEqual(['text', 'numeric', 'one-time-code', false]);
    expect(box().hasAttribute('maxlength')).toBe(false);
    expect(box().style.opacity).toBe('');
    expect(box().getAttribute('style')).toContain('caret-color: transparent'); // the drawn boxes say where the next digit goes
    expect(box().getAttribute('aria-invalid')).toBeNull();
    const drawn = screen.getAllByTestId('code-cell');
    expect(drawn).toHaveLength(6);
    expect(drawn.every((d) => d.closest('[aria-hidden="true"]') !== null)).toBe(true);
  });
  it('signs in with the sixth digit, once, and never sends a code first', async () => {
    await atCode();
    type('481 516');
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
    expect(server.sent).toEqual([{ username: 'alex', password: 'pw' }, { username: 'alex', password: 'pw', code: '481516' }]);
    expect(window.location.pathname + window.location.search).toBe('/phone/');
    expect(Object.keys(window.localStorage)).toEqual([]);
    expect(Object.keys(window.sessionStorage)).toEqual([]);
  });
  it('refused, is marked wrong, says why, and takes the focus back empty', async () => {
    await atCode();
    type('111111');
    const said = await screen.findByRole('alert');
    expect(said.textContent).toBe(WRONG);
    expect(box().value).toBe('');
    expect(box().getAttribute('aria-invalid')).toBe('true');
    expect(box().getAttribute('aria-describedby')).toBe(said.id);
    expect(said.id).not.toBe('');
    expect(document.activeElement).toBe(box());
    type('4');
    expect(box().getAttribute('aria-invalid')).toBeNull();
  });
  it('sends a backup code with Enter in its box, which has the focus and keeps it when refused', async () => {
    await atCode('7kqm-x2dp-94tr-b6hn');
    fireEvent.click(screen.getByRole('button', { name: 'Use a backup code' }));
    expect(document.activeElement).toBe(box('Backup code'));
    type('nope', 'Backup code');
    fireEvent.keyDown(box('Backup code'), { key: 'Enter' });
    expect((await screen.findByRole('alert')).textContent).toBe(WRONG);
    await settle();
    expect(box('Backup code').value).toBe('');
    expect(box('Backup code').getAttribute('aria-invalid')).toBe('true');
    expect(document.activeElement).toBe(box('Backup code'));
    type('7kqm-x2dp-94tr-b6hn', 'Backup code');
    fireEvent.keyDown(box('Backup code'), { key: 'Enter' });
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
  });
  it('keeps the focus while Enter\'s code is on its way, and takes it back from the button after a refusal', async () => {
    await atCode();
    fireEvent.click(screen.getByRole('button', { name: 'Use a backup code' }));
    let answer: (r: Response) => void = () => undefined;
    server.login = () => new Promise((done) => { answer = done; });
    type('nope', 'Backup code');
    fireEvent.keyDown(box('Backup code'), { key: 'Enter' });
    await settle();
    expect(document.activeElement).toBe(box('Backup code'));
    await act(async () => { answer(refuse('second_factor_wrong', WRONG)); });
    await screen.findByRole('alert');
    type('nope again', 'Backup code');
    const button = screen.getByRole('button', { name: 'Sign in' });
    button.focus();
    expect(document.activeElement).toBe(button);
    fireEvent.click(button);
    await settle();
    await act(async () => { answer(refuse('second_factor_wrong', WRONG)); });
    await settle();
    expect(document.activeElement).toBe(box('Backup code'));
  });
  it('has the focus back after a press with no code to send', async () => {
    await atCode();
    const button = screen.getByRole('button', { name: 'Sign in' });
    button.focus();
    fireEvent.click(button);
    expect(await screen.findByText('Enter the code.')).toBeTruthy();
    expect(document.activeElement).toBe(box());
  });
  it('stays through the browser\'s Back while a code is on its way, and Back works once it is answered', async () => {
    await atCode();
    let answer: (r: Response) => void = () => undefined;
    server.login = () => new Promise((done) => { answer = done; });
    type('111111');
    await move('back'); await move('back'); // each takes the entry, and the step takes another
    expect(box().value).toBe('111111');
    await act(async () => { answer(refuse('second_factor_wrong', WRONG)); });
    await screen.findByText(WRONG);
    await move('back');
    expect(box('Password')).toBeTruthy();
    expect(server.signedIn).toBe(false);
    expect(window.location.pathname).toBe('/phone/');
  });
  it('signs in after a Back that was refused', async () => {
    await atCode();
    let answer: () => void = () => undefined;
    server.login = () => new Promise((done) => { answer = () => { server.signedIn = true; done(new Response(null, { status: 204 })); }; });
    type('481516');
    await move('back');
    await act(async () => { answer(); });
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
  });
  it('taken, with no answer to who is signed in, ends at the page that asks again, not at a sign-in page', async () => {
    await atCode();
    server.me = noAnswer;
    type('481516');
    expect(await screen.findByText("Can't reach your server.")).toBeTruthy();
    await settle(); // the step gives its history entry back
    expect(screen.queryByLabelText(APP)).toBeNull();
    expect(screen.queryByLabelText('Password')).toBeNull();
    expect(server.signedIn).toBe(true);
    server.me = null;
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
  });
  it('the page made again while a code is on its way waits for its answer', async () => {
    await atCode();
    let answer: () => void = () => undefined;
    server.login = () => new Promise((done) => { answer = () => { server.signedIn = true; done(new Response(null, { status: 204 })); }; });
    type('481516');
    await settle();
    cleanup();
    render(<App />);
    await settle();
    expect(screen.queryByLabelText('Password')).toBeNull();
    await act(async () => { answer(); });
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
  });
  it('is left by the browser\'s Back, and Forward does not bring it back', async () => {
    await atCode();
    await move('back');
    expect(box('Password').value).toBe('');
    expect(box('Username').value).toBe('');
    await move('forward');
    expect(screen.queryByLabelText(APP)).toBeNull();
    expect(box('Password')).toBeTruthy();
    expect(server.sent).toHaveLength(1);
  });
  it('keeps the caret at the end, and leaves a selection alone', async () => {
    await atCode();
    await settle(); // the password box's own leaving, which Enter asks for
    fireEvent.mouseUp(box()); // React tells of no selection while an earlier test's mouse button is down
    type('4815');
    box().setSelectionRange(1, 1);
    fireEvent.select(box());
    expect(box().selectionStart).toBe(4);
    box().setSelectionRange(0, 4);
    fireEvent.select(box());
    expect([box().selectionStart, box().selectionEnd]).toEqual([0, 4]);
  });
});

describe('the page\'s name', () => {
  it('draws the app after a short wait when the server\'s name is slow, and names the page when it comes', async () => {
    let answer: (r: Response) => void = () => undefined;
    let first = true;
    server.configAnswer = () => { if (!first) return Promise.resolve(json(CONFIG)); first = false; return new Promise<Response>((done) => { answer = done; }); };
    server.signedIn = true; // so nothing else reads the name meanwhile
    render(<WebRoot />);
    expect(await screen.findByText('Signed in as Alex', undefined, { timeout: 6000 })).toBeTruthy();
    expect(document.title).toBe('');
    await act(async () => { answer(json(CONFIG)); });
    await waitFor(() => expect(document.title).toBe('Budgie'));
    expect(document.querySelector('meta[name="apple-mobile-web-app-title"]')?.getAttribute('content')).toBe('Budgie');
  });
});

describe('signing out on the web', () => {
  async function signedIn() { server.signedIn = true; render(<App />); await screen.findByText('Signed in as Alex'); }
  it('tells the server and shows the sign-in page, keeping no mark', async () => {
    await signedIn();
    fireEvent.click(screen.getByText('Sign out'));
    expect(await screen.findByLabelText('Username')).toBeTruthy();
    expect(server.calls).toContain(`POST ${ORIGIN}/api/auth/logout`);
    expect(Object.keys(window.localStorage)).toEqual([]);
  });
  it('with no answer reads who is signed in, and shows the sign-in page on a 401', async () => {
    await signedIn();
    server.logout = () => { server.signedIn = false; return noAnswer(); };
    fireEvent.click(screen.getByText('Sign out'));
    expect(await screen.findByLabelText('Username')).toBeTruthy();
  });
  it('with no answer and the server still knowing the person, says so and tries again', async () => {
    await signedIn();
    server.logout = noAnswer;
    fireEvent.click(screen.getByText('Sign out'));
    expect(await screen.findByText("Your server didn't answer. You may still be signed in.")).toBeTruthy();
    expect(screen.queryByText('Signed in as Alex')).toBeNull();
    server.logout = null;
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByLabelText('Username')).toBeTruthy();
    expect(server.signedIn).toBe(false);
  });
  it('with the server still knowing the person, offers the way back to the budget', async () => {
    await signedIn();
    server.logout = noAnswer;
    fireEvent.click(screen.getByText('Sign out'));
    fireEvent.click(await screen.findByRole('button', { name: 'Back to the budget' }));
    expect(await screen.findByText('Signed in as Alex')).toBeTruthy();
  });
  it('goes nowhere on Back to the budget while a second sign-out is on its way', async () => {
    await signedIn();
    server.logout = noAnswer;
    fireEvent.click(screen.getByText('Sign out'));
    await screen.findByRole('button', { name: 'Back to the budget' });
    let answer: () => void = () => undefined;
    server.logout = () => new Promise<Response>((done) => { answer = () => { server.signedIn = false; done(new Response(null, { status: 204 })); }; });
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    fireEvent.click(screen.getByRole('button', { name: 'Back to the budget' }));
    expect(screen.queryByText('Signed in as Alex')).toBeNull();
    await act(async () => { answer(); });
    expect(await screen.findByLabelText('Username')).toBeTruthy();
  });
  it('refused by the server while it still knows the person, says the server\'s words and never draws the budget again silently', async () => {
    await signedIn();
    server.logout = async () => json({ status: 500, title: 'Something went wrong', detail: 'The server could not sign you out.' }, 500);
    fireEvent.click(screen.getByText('Sign out'));
    expect(await screen.findByText('The server could not sign you out. You may still be signed in.')).toBeTruthy();
    expect(screen.queryByText(/didn't answer/)).toBeNull(); // it did answer
    expect(screen.queryByText('Signed in as Alex')).toBeNull();
    server.logout = null;
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByLabelText('Username')).toBeTruthy();
  });
  it('refused by the server, with nobody signed in after, shows the sign-in page', async () => {
    await signedIn();
    server.logout = async () => { server.signedIn = false; return json({ status: 500, detail: 'Something went wrong.' }, 500); };
    fireEvent.click(screen.getByText('Sign out'));
    expect(await screen.findByLabelText('Username')).toBeTruthy();
  });
  it('with no answer at all, not even to who is signed in, says the same', async () => {
    await signedIn();
    server.logout = noAnswer; server.me = noAnswer;
    fireEvent.click(screen.getByText('Sign out'));
    expect(await screen.findByText("Your server didn't answer. You may still be signed in.")).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Back to the budget' })).toBeNull(); // nobody is known to be signed in
  });
});

it('asks its server to sign in as contract.json lists, the code included', () => expect(missing()).toEqual([]));
