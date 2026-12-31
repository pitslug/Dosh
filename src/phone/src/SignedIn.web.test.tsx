import { readFileSync } from 'node:fs';
import { join } from 'node:path';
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
import { F } from './ui/theme';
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
  async function toForm() {
    fireEvent.click(await screen.findByRole('button', { name: 'Add transaction' }));
    await screen.findByLabelText('Note');
  }
  it('takes Back from the account list to the form, and only the next Back closes the form', async () => {
    await open();
    await toForm();
    fireEvent.click(button(/^Account, /));
    expect(screen.queryByLabelText('Note')).toBeNull();
    await back();
    expect(screen.getByLabelText('Note')).toBeTruthy();
    await back();
    expect(screen.queryByLabelText('Note')).toBeNull(); // the form still had its own entry: Back never left the page over it
    expect(screen.getByText('Groceries')).toBeTruthy();
  });
  it('keeps the form open going forward after a choice made for it', async () => {
    await open();
    await toForm();
    fireEvent.click(button(/^Date, /));
    await act(async () => { await new Promise((done) => setTimeout(done, 50)); }); // the browser has moved before the next press
    fireEvent.click(await screen.findByRole('button', { name: '9 December 2026' }));
    await screen.findByLabelText('Note');
    await act(async () => { await new Promise((done) => setTimeout(done, 50)); });
    await act(async () => { window.history.forward(); await new Promise((done) => setTimeout(done, 50)); });
    expect(screen.getByLabelText('Note')).toBeTruthy();
    await back();
    expect(screen.queryByLabelText('Note')).toBeNull();
  });
  it('stays where it is going forward to a place already closed', async () => {
    const forward = () => act(async () => { window.history.forward(); await new Promise((done) => setTimeout(done, 80)); });
    await open();
    await toList();
    await aRow();
    fireEvent.click(button('Close'));
    await act(async () => { await new Promise((done) => setTimeout(done, 50)); });
    await forward();
    expect(screen.getByLabelText('Search transactions')).toBeTruthy(); // Forward is not Back
    await forward();
    expect(screen.getByLabelText('Search transactions')).toBeTruthy();
    await back();
    expect(screen.queryByLabelText('Search transactions')).toBeNull(); // and the next Back still closes what is open
    expect(screen.getByText('All transactions')).toBeTruthy();
    await back();
    expect(await screen.findByText('Groceries')).toBeTruthy();
    await forward();
    expect(screen.getByText('Groceries')).toBeTruthy();
  });
  it('goes from a category\'s transactions to its allocation, what is typed kept, and only the next Back closes that', async () => {
    await open();
    fireEvent.click(screen.getByText('Groceries'));
    fireEvent.click(button('5'));
    fireEvent.click(button('Transactions'));
    expect(await screen.findByText('Recent')).toBeTruthy();
    expect(screen.queryByTestId('allocation')).toBeNull();
    await back();
    expect(screen.getByTestId('allocation').textContent).toBe('$0.05');
    await back();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(screen.getByText('Groceries')).toBeTruthy();
  });
  it('closes every place a jump back passes over', async () => {
    await open();
    await toList();
    await act(async () => { window.history.go(-2); await new Promise((done) => setTimeout(done, 50)); });
    expect(await screen.findByText('Groceries')).toBeTruthy();
    expect(screen.queryByText('All transactions')).toBeNull();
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
    expect(replaced).not.toHaveBeenCalled(); // another load's entries are left as they are
  });
});

describe('the focus and Escape from sheet to sheet on the web', () => {
  const escape = () => act(async () => { fireEvent.keyDown(document.activeElement!, { key: 'Escape' }); await new Promise((done) => setTimeout(done, 50)); });
  async function toForm() {
    await open();
    const add = await screen.findByRole('button', { name: 'Add transaction' });
    add.focus();
    fireEvent.click(add);
    await screen.findByLabelText('Note');
    return add;
  }
  it('leaves the focus in the payee search, whose Escape goes back to the form, and the form\'s gives it back to Add', async () => {
    const add = await toForm();
    button(/^Payee, /).focus();
    fireEvent.click(button(/^Payee, /));
    expect(document.activeElement).toBe(await screen.findByLabelText('Search payees')); // so the keyboard stays up for it
    await escape();
    expect(screen.getByRole('dialog', { name: 'Add transaction' }).contains(document.activeElement)).toBe(true);
    await escape();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(add);
  });
  it('moves the focus to the account list, whose Escape goes back to the form', async () => {
    await toForm();
    button(/^Account, /).focus();
    fireEvent.click(button(/^Account, /));
    expect(document.activeElement).toBe(screen.getByRole('dialog'));
    expect(screen.queryByLabelText('Note')).toBeNull();
    await escape();
    expect(screen.getByLabelText('Note')).toBeTruthy();
    expect(document.activeElement).toBe(screen.getByRole('dialog'));
  });
});

describe('a category\'s allocation on the web', () => {
  const wait = () => act(async () => { await new Promise((done) => setTimeout(done, 80)); });
  const escape = async () => { await act(async () => { fireEvent.keyDown(document.activeElement!, { key: 'Escape' }); }); await wait(); };
  it('takes the focus, as its transactions do, and gives it back to the category; Escape goes one step at a time', async () => {
    await open();
    const row = screen.getByText('Groceries').closest<HTMLElement>('[role="button"], button')!;
    row.focus(); fireEvent.click(row);
    expect(document.activeElement).toBe(screen.getByRole('dialog', { name: 'Groceries' }));
    button('Transactions').focus(); fireEvent.click(button('Transactions'));
    await screen.findByText('Recent');
    expect(document.activeElement).toBe(screen.getByRole('dialog', { name: 'Groceries' }));
    await escape();
    expect(screen.getByTestId('allocation')).toBeTruthy();
    expect(document.activeElement).toBe(screen.getByRole('dialog', { name: 'Groceries' }));
    await escape();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(row);
  });
  it('says which of plus and minus is in use, and reads the figure out as it changes', async () => {
    await open();
    fireEvent.click(screen.getByText('Groceries'));
    expect(button('Plus').getAttribute('aria-pressed')).toBe('false');
    fireEvent.click(button('Plus'));
    expect(button('Plus').getAttribute('aria-pressed')).toBe('true');
    expect(button('Minus').getAttribute('aria-pressed')).toBe('false');
    expect(screen.getByTestId('allocation').getAttribute('aria-live')).toBe('polite');
    expect(screen.getByLabelText('$1,600.00 plus $0.00')).toBeTruthy();
    expect(button('Save').getAttribute('aria-disabled')).toBe('true');
  });
  it('keeps the keys in reach on a phone held on its side, where they scroll with the rest and Save does not', async () => {
    const tall = window.innerHeight;
    window.innerHeight = 360;
    try {
      await open();
      fireEvent.click(screen.getByText('Groceries'));
      expect(screen.getByTestId('over-keys').contains(button('1'))).toBe(true);
      expect(screen.getByTestId('over-keys').contains(button('Save'))).toBe(false);
    } finally { window.innerHeight = tall; }
  });
});

describe('what a screen reader is told on the web', () => {
  it('says which tab is open, which way the money goes, and which day is chosen', async () => {
    await open();
    expect(screen.getByRole('tab', { name: 'Budget' }).getAttribute('aria-selected')).toBe('true');
    expect(screen.getByRole('tab', { name: /^Accounts/ }).getAttribute('aria-selected')).toBe('false');
    fireEvent.click(await screen.findByRole('button', { name: 'Add transaction' }));
    expect((await screen.findByRole('radio', { name: 'Money out' })).getAttribute('aria-checked')).toBe('true');
    fireEvent.click(screen.getByRole('radio', { name: 'Money in' }));
    expect(screen.getByRole('radio', { name: 'Money out' }).getAttribute('aria-checked')).toBe('false');
    expect(screen.getByRole('radio', { name: 'Money in' }).getAttribute('aria-checked')).toBe('true');
    fireEvent.click(button(/^Date, /));
    expect((await screen.findByRole('button', { name: '10 December 2026, today' })).getAttribute('aria-pressed')).toBe('true');
    expect(button('9 December 2026').getAttribute('aria-pressed')).toBe('false');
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
  it('draws without the fonts after a short wait, when they are slow to come', async () => {
    jest.mocked(jest.requireMock<typeof import('expo-font')>('expo-font').useFonts).mockReturnValue([false, null]);
    api = createFixtureApi({ signedIn: false });
    jest.mocked(session.apiFor).mockImplementation(() => watched(api));
    render(<WebRoot />);
    expect(await screen.findByLabelText('Username', undefined, { timeout: 6000 })).toBeTruthy();
  });
  it('names a browser\'s own face after the app\'s, so a font that never comes leaves no serif', () => {
    for (const family of Object.values(F)) expect(family).toMatch(/^\w+, system-ui, sans-serif$/); // jsdom keeps no font-family to read
  });
  it('never reloads when a list is pulled down past its top', () => {
    expect(readFileSync(join(__dirname, '../public/index.html'), 'utf8')).toMatch(/html,\s*body \{[^}]*overscroll-behavior-y: none;/);
  });
});

it('asks its server for nothing, and reads nothing, that contract.json does not list', () => expect(missing()).toEqual([]));
