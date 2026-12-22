import { act, fireEvent, render, screen } from '@testing-library/react';
import type { Api, BudgetApi } from '../../web/src/api/api';
import { createFixtureApi } from '../../web/src/api/fixtures';
import type { Me, VersionView } from '../../web/src/api/types';
import { resetBackForTests } from './back';
import { missing, watched } from './contractWatch';
import { page } from './fullSite';
import { namePage } from './pageName';
import { SignedIn } from './SignedIn';
import * as session from './session';
import { WebRoot } from './WebRoot';

// The phone version on the web (docs/SPEC.md 4.44), on the website's invented server. The app as released, 1.3.3: on the web
// none of the app's own version rules apply.
jest.mock('../app.json', () => ({ expo: { version: '1.3.3' } }));
jest.mock('./session', () => ({ ...jest.requireActual<object>('./session'), apiFor: jest.fn(), lastBudget: jest.fn(async () => null), rememberBudget: jest.fn(async () => undefined) }));
jest.mock('react-native-safe-area-context', () => ({ SafeAreaProvider: ({ children }: { children: React.ReactNode }) => children, useSafeAreaInsets: () => ({ top: 0, right: 0, bottom: 0, left: 0 }) }));
jest.mock('expo-font', () => ({ useFonts: jest.fn(() => [true, null]) }));

const ME: Me = { id: 'u1', username: 'alex', displayName: 'Alex', isAdmin: true, hasPassword: true, hasOidc: false, lastSignedInAt: null };
let api: Api;

async function open(version: Partial<VersionView> = {}) {
  api = createFixtureApi({ signedIn: true });
  const real = api.forBudget.bind(api), made = new Map<string, BudgetApi>();
  api.forBudget = (id) => { if (!made.has(id)) made.set(id, { ...real(id) }); return made.get(id)!; };
  const read = await api.getVersion();
  api.getVersion = jest.fn(async () => ({ ...read, ...version }));
  jest.mocked(session.apiFor).mockImplementation(() => watched(api));
  render(<SignedIn server={window.location.origin} me={ME} onEnded={() => undefined} onSignOut={() => undefined} />);
  await screen.findByText('Groceries');
}
const button = (name: string | RegExp) => screen.getByRole('button', { name });
const menu = () => fireEvent.click(button(/budgets and signing out/));
const back = () => act(async () => { window.history.back(); await new Promise((done) => setTimeout(done, 50)); });

beforeEach(() => {
  jest.useFakeTimers({ now: new Date(2026, 11, 10, 9, 14), doNotFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'setImmediate', 'clearImmediate', 'queueMicrotask', 'nextTick', 'performance', 'requestAnimationFrame', 'cancelAnimationFrame'] });
  window.localStorage.clear();
  resetBackForTests();
  namePage('Budgie');
  jest.spyOn(page, 'open').mockImplementation(() => undefined);
});
afterEach(() => { jest.useRealTimers(); jest.restoreAllMocks(); });

describe('the menu on the web', () => {
  it('shows the server\'s version, with nothing about updating an app', async () => {
    await open({ version: '1.5.0', latest: null, oldestApp: '1.4.0' }); // an app 1.3.3 would stop here on Android
    expect(screen.queryByRole('button', { name: /new version available/ })).toBeNull();
    await menu();
    expect(screen.getByText('Version 1.5.0')).toBeTruthy();
    expect(screen.queryByText(/^App /)).toBeNull();
    expect(screen.queryByText(/^Connected to/)).toBeNull();
    expect(screen.queryByText('Update')).toBeNull();
    expect(button('Check for updates')).toBeTruthy();
  });
  it('goes on with a server older than the app needs on Android', async () => {
    await open({ version: '1.2.0', oldestApp: undefined });
    expect(screen.queryByText(/This app needs/)).toBeNull();
  });
  it('says when the server has an update waiting, in the server\'s own name', async () => {
    await open({ version: '1.5.0', latest: '1.5.1' });
    await menu();
    expect(screen.getByText('Budgie 1.5.1 is out. Update your server.')).toBeTruthy();
  });
  it('has the server check for updates, and says what it found', async () => {
    await open({ version: '1.5.0', latest: null });
    const real = api.getVersion, since = '2026-12-10T09:00:00.000+00:00';
    let asked = false;
    api.checkForUpdates = jest.fn(async () => { asked = true; return { since }; });
    api.getVersion = jest.fn(async () => ({ ...(await real()), canCheck: true, lastCheck: asked ? { at: '2026-12-10T09:00:01.000+00:00', outcome: 'found' as const } : null, latest: asked ? '1.5.1' : null }));
    await menu();
    fireEvent.click(button('Check for updates'));
    expect(await screen.findByText('Budgie 1.5.1 is out. Update your server.')).toBeTruthy();
    expect(api.checkForUpdates).toHaveBeenCalledTimes(1);
  });
  it('opens the full site, remembering the choice', async () => {
    await open();
    await menu();
    fireEvent.click(button('Full site'));
    expect(window.localStorage.getItem('phone-site')).toBe('full');
    expect(page.open).toHaveBeenCalledWith('/budget'); // never `/`, which would move a phone straight back
  });
});

describe('Back on the web', () => {
  async function toList() {
    fireEvent.click(screen.getByRole('tab', { name: /^Accounts/ }));
    fireEvent.click(await screen.findByText('All transactions'));
    await screen.findByLabelText('Search transactions');
  }
  const aRow = async () => fireEvent.click((await screen.findAllByText(/Harvest Lane Grocer/))[0]!);
  it('closes a sheet over the transactions and leaves them open, then closes them, then Accounts', async () => {
    await open();
    await toList();
    await aRow();
    expect(button('Close')).toBeTruthy();
    await back();
    expect(screen.queryByRole('button', { name: 'Close' })).toBeNull();
    expect(screen.getByLabelText('Search transactions')).toBeTruthy();
    await back();
    expect(screen.queryByLabelText('Search transactions')).toBeNull();
    expect(await screen.findByText('All transactions')).toBeTruthy();
    await back();
    expect(await screen.findByText('Groceries')).toBeTruthy();
  });
  it('leaves the transactions open when a sheet is closed by its X, and the next Back closes them', async () => {
    await open();
    await toList();
    await aRow();
    fireEvent.click(button('Close'));
    await act(async () => { await new Promise((done) => setTimeout(done, 50)); });
    expect(screen.queryByRole('button', { name: 'Close' })).toBeNull();
    expect(screen.getByLabelText('Search transactions')).toBeTruthy(); // the X's own going back closed nothing
    await back();
    expect(screen.queryByLabelText('Search transactions')).toBeNull();
    expect(screen.getByText('All transactions')).toBeTruthy();
  });
  it('closes nothing going back over the entries a reload left', async () => {
    window.history.pushState({ left: 1 }, '');
    window.history.pushState({ left: 2 }, ''); // what the page held before it was loaded again
    const replaced = jest.spyOn(window.history, 'replaceState');
    await open();
    fireEvent.click(screen.getByRole('tab', { name: /^Accounts/ }));
    await screen.findByText('All transactions');
    await back();
    expect(await screen.findByText('Groceries')).toBeTruthy();
    await back();
    await back();
    expect(screen.getByText('Groceries')).toBeTruthy();
    expect(screen.queryByText('All transactions')).toBeNull();
    expect(replaced).not.toHaveBeenCalled(); // nothing reads an entry's state: only how many layers are open counts
  });
});

describe('the page', () => {
  it('draws nothing until the app\'s fonts are loaded', async () => {
    const fonts = jest.mocked(jest.requireMock<typeof import('expo-font')>('expo-font').useFonts);
    fonts.mockReturnValue([false, null]);
    api = createFixtureApi({ signedIn: false });
    jest.mocked(session.apiFor).mockImplementation(() => watched(api));
    const { container, rerender } = render(<WebRoot />);
    await act(async () => { await new Promise((done) => setTimeout(done, 100)); });
    expect(container.textContent).toBe('');
    fonts.mockReturnValue([true, null]);
    rerender(<WebRoot />);
    expect(await screen.findByLabelText('Username')).toBeTruthy();
    expect(document.title).toBe('Dosh'); // the invented server's name
  });
});

it('asks its server for nothing, and reads nothing, that contract.json does not list', () => expect(missing()).toEqual([]));
