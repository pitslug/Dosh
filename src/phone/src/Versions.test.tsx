import { AppState, Linking } from 'react-native';
import { focusManager } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react-native';
import type { Api } from '../../web/src/api/api';
import { createFixtureApi } from '../../web/src/api/fixtures';
import type { Me, VersionView } from '../../web/src/api/types';
import { SignedIn } from './SignedIn';
import * as session from './session';

// The app as released, 1.3.3, against servers older and newer than it (docs/SPEC.md 4.41).
jest.mock('../app.json', () => ({ expo: { version: '1.3.3' } }));
jest.mock('./session', () => ({ ...jest.requireActual<object>('./refused'), apiFor: jest.fn(), lastBudget: jest.fn(async () => null), rememberBudget: jest.fn(async () => undefined) }));
jest.mock('react-native-safe-area-context', () => ({ SafeAreaProvider: ({ children }: { children: React.ReactNode }) => children, useSafeAreaInsets: () => ({ top: 0, right: 0, bottom: 0, left: 0 }) }));

/** The phone's files and GitHub: what is asked for, and the test decides when and how it ends. */
const mockGitHub = { asked: [] as string[], aborted: 0, onProgress: (_: { bytesWritten: number; totalBytes: number }) => undefined as void, finish: () => undefined as void, fail: (_: Error) => undefined as void, settles: true, files: new Set<string>() };
jest.mock('expo-file-system', () => {
  class Directory { at: string; constructor(...parts: (string | { at: string })[]) { this.at = parts.map((p) => (typeof p === 'string' ? p : p.at)).join('/'); } get exists() { return [...mockGitHub.files].some((f) => f === this.at || f.startsWith(`${this.at}/`)); } create() { mockGitHub.files.add(this.at); } delete() { for (const f of [...mockGitHub.files]) if (f.startsWith(this.at)) mockGitHub.files.delete(f); } }
  class File {
    at: string; constructor(d: Directory, name: string) { this.at = `${d.at}/${name}`; }
    get exists() { return mockGitHub.files.has(this.at); } get contentUri() { return `content://${this.at}`; }
    static createDownloadTask(url: string, to: File, o: { signal: AbortSignal; onProgress: typeof mockGitHub.onProgress }) {
      return { downloadAsync: () => new Promise<File>((done, no) => {
        mockGitHub.asked.push(url); mockGitHub.onProgress = o.onProgress;
        mockGitHub.finish = () => { mockGitHub.files.add(to.at); done(to); }; mockGitHub.fail = no;
        o.signal.addEventListener('abort', () => { mockGitHub.aborted++; mockGitHub.files.add(to.at); if (mockGitHub.settles) no(new Error('aborted')); });
      }) };
    }
  }
  return { Directory, File, Paths: { cache: 'cache' } };
});
const mockInstaller = jest.fn(async (..._: unknown[]) => ({ resultCode: 0 }));
jest.mock('expo-intent-launcher', () => ({ startActivityAsync: (...a: unknown[]) => mockInstaller(...a) }));

const ME: Me = { id: 'u1', username: 'alex', displayName: 'Alex', isAdmin: true, hasPassword: true, hasOidc: false, lastSignedInAt: null };
const RELEASES = 'https://github.com/pitslug/Dosh/releases/latest';
let api: Api, signedOut: jest.Mock, opened: jest.SpyInstance;
async function open(answer: Partial<VersionView> | Error) {
  api = createFixtureApi({ signedIn: true });
  const real = await api.getVersion();
  api.getVersion = jest.fn(async () => { if (answer instanceof Error) throw answer; return { ...real, ...answer }; });
  jest.mocked(session.apiFor).mockReturnValue(api);
  opened = jest.spyOn(Linking, 'openURL').mockResolvedValue(undefined as never); // React Native's two sets of types disagree on what it answers
  signedOut = jest.fn();
  await render(<SignedIn server="https://a.example" me={ME} onEnded={() => undefined} onSignOut={signedOut} />);
}
beforeEach(() => { Object.assign(mockGitHub, { asked: [], aborted: 0, settles: true, files: new Set() }); mockInstaller.mockReset().mockResolvedValue({ resultCode: 0 }); AppState.currentState = 'active'; });
afterEach(() => jest.restoreAllMocks());

it('stops when the server no longer works with it, and offers the new one there', async () => {
  await open({ version: '1.5.0', oldestApp: '1.4.0' });
  expect(await screen.findByText('Update the app to use this server.')).toBeTruthy();
  expect(screen.queryByText('Groceries')).toBeNull();
  expect(screen.queryByRole('tab')).toBeNull();
  await fireEvent.press(screen.getByText('Update'));
  expect(mockGitHub.asked).toEqual([APK('1.5.0')]);
  await fireEvent.press(screen.getByText('Sign out'));
  expect(signedOut).toHaveBeenCalledTimes(1);
});
it('stops at a server older than it needs, and goes on once that is updated', async () => {
  await open({ version: '1.2.0', oldestApp: undefined });
  expect(await screen.findByText('This app needs Dosh 1.3.0 or newer on your server.')).toBeTruthy();
  expect(screen.queryByText('Update')).toBeNull();
  const real = await createFixtureApi({ signedIn: true }).getVersion();
  api.getVersion = async () => ({ ...real, version: '1.3.0', oldestApp: '1.3.0' });
  await fireEvent.press(screen.getByText('Try again'));
  expect(await screen.findByText('Groceries')).toBeTruthy();
});
it('draws no page before it knows the server\'s version', async () => {
  let answer = () => undefined as void;
  const held = new Promise<void>((go) => { answer = go; });
  await open({});
  await screen.unmount();
  const real = await createFixtureApi({ signedIn: true }).getVersion();
  api.getVersion = async () => { await held; return { ...real, version: '1.2.0' }; };
  await render(<SignedIn server="https://a.example" me={ME} onEnded={() => undefined} onSignOut={signedOut} />);
  await new Promise((done) => setTimeout(done, 300));
  expect(screen.queryByText('Groceries')).toBeNull();
  answer();
  expect(await screen.findByText(/^This app needs Dosh/)).toBeTruthy();
});
const menu = () => fireEvent.press(screen.getByRole('button', { name: /budgets and signing out/ }));
const progress = (bytesWritten: number, totalBytes: number) => act(async () => mockGitHub.onProgress({ bytesWritten, totalBytes }));
const APK = (v: string) => `https://github.com/pitslug/Dosh/releases/download/v${v}/Dosh-${v}.apk`;

describe('updating', () => {
  it.each([['a newer release', '1.4.0', true], ['the same release', '1.3.3', false], ['an older one', '1.3.0', false], ['a development build', '1.4.1-dev.4+abc1234', false], ['anything else', '1.4.0/../../evil', false]])('is offered, with a dot beside the budget, only for %s', async (_, version, offered) => {
    await open({ version, oldestApp: '1.3.0' });
    await screen.findByText('Groceries');
    expect(!!screen.queryByRole('button', { name: /, new version available$/ })).toBe(offered);
    await menu();
    expect(!!screen.queryByText('Update')).toBe(offered);
    expect(mockGitHub.asked).toEqual([]); // GitHub is asked nothing until Update is pressed
  });
  async function start() {
    await open({ version: '1.4.0', oldestApp: '1.3.0' });
    await screen.findByText('Groceries');
    await menu();
    await fireEvent.press(screen.getByText('Update'));
  }
  it('fetches the version the server runs, says how far it is, and opens Android\'s installer on that file', async () => {
    await start();
    expect(mockGitHub.asked).toEqual([APK('1.4.0')]);
    expect(screen.getByText('Downloading 1.4.0')).toBeTruthy();
    await progress(42_900, 100_000);
    expect(screen.getByText('42%')).toBeTruthy();
    expect(screen.getByRole('progressbar').props.accessibilityValue).toMatchObject({ now: 42 });
    expect(mockInstaller).not.toHaveBeenCalled();
    await act(async () => mockGitHub.finish());
    await waitFor(() => expect(mockInstaller).toHaveBeenCalledTimes(1));
    expect(mockInstaller).toHaveBeenCalledWith('android.intent.action.VIEW', { data: 'content://cache/update/1/Dosh-1.4.0.apk', type: 'application/vnd.android.package-archive', flags: 1 });
  });
  it('goes on when the menu is closed, and shows where it is when it is opened again', async () => {
    await start();
    await fireEvent.press(screen.getByRole('button', { name: 'Close' }));
    await progress(70, 100);
    await menu();
    expect(screen.getByText('70%')).toBeTruthy();
    expect(mockGitHub.aborted).toBe(0);
    expect(mockGitHub.asked).toHaveLength(1);
  });
  it('can be installed again without a second download when the person said no to Android', async () => {
    await start();
    await act(async () => mockGitHub.finish());
    await fireEvent.press(await screen.findByText('Install'));
    await waitFor(() => expect(mockInstaller).toHaveBeenCalledTimes(2));
    expect(mockGitHub.asked).toHaveLength(1);
  });
  it('waits with Install when the person has gone to another app', async () => {
    await start();
    AppState.currentState = 'background';
    await act(async () => mockGitHub.finish());
    expect(await screen.findByText('Install')).toBeTruthy();
    expect(mockInstaller).not.toHaveBeenCalled();
    await fireEvent.press(screen.getByText('Install'));
    expect(mockInstaller).toHaveBeenCalledTimes(1);
  });
  it('stops at Cancel, and what still comes of it is let go', async () => {
    await start();
    await fireEvent.press(screen.getByText('Cancel'));
    expect(mockGitHub.aborted).toBe(1);
    await progress(90, 100);
    expect(screen.getByText('Update')).toBeTruthy();
    expect(screen.queryByText("The download didn't finish.")).toBeNull();
    expect(mockInstaller).not.toHaveBeenCalled();
  });
  it.each([['Unable to download a file: HTTP 404', 'Version 1.4.0 of the app is not on GitHub yet.'], ['Network request failed', "The download didn't finish."]])('says what went wrong (%s), tries again, and can open GitHub', async (why, words) => {
    await start();
    await act(async () => mockGitHub.fail(new Error(why)));
    expect(await screen.findByText(words)).toBeTruthy();
    await fireEvent.press(screen.getByText('Open GitHub'));
    expect(opened).toHaveBeenCalledWith('https://github.com/pitslug/Dosh/releases/tag/v1.4.0'); // never the newest, which may need a newer server
    expect([...mockGitHub.files]).toEqual([]);
    await fireEvent.press(screen.getByText('Try again'));
    expect(mockGitHub.asked).toHaveLength(2);
    expect(screen.getByText('Downloading 1.4.0')).toBeTruthy();
  });
  it('says so when the phone has no installer to open', async () => {
    mockInstaller.mockRejectedValue(new Error('no activity'));
    await start();
    await act(async () => mockGitHub.finish());
    expect(await screen.findByText('This phone could not open its installer.')).toBeTruthy();
  });
  it('opens one installer however often Install is pressed while it opens', async () => {
    await start();
    mockInstaller.mockReturnValue(new Promise<never>(() => undefined));
    await act(async () => mockGitHub.finish());
    await fireEvent.press(await screen.findByText('Install')); await fireEvent.press(screen.getByText('Install'));
    expect(mockInstaller).toHaveBeenCalledTimes(1);
  });
  it('offers the download again when Android has emptied the cache meanwhile', async () => {
    await start();
    await act(async () => mockGitHub.finish());
    await screen.findByText('Install');
    mockGitHub.files.clear();
    await fireEvent.press(screen.getByText('Install'));
    expect(await screen.findByText('Update')).toBeTruthy();
    expect(mockInstaller).toHaveBeenCalledTimes(1); // the first time, when it was there
  });
  it('can download again a file that Android would not take', async () => {
    await start();
    await act(async () => mockGitHub.finish());
    await fireEvent.press(await screen.findByText('Download again'));
    expect(mockGitHub.asked).toHaveLength(2);
    await act(async () => mockGitHub.finish());
    await waitFor(() => expect(mockInstaller).toHaveBeenLastCalledWith(expect.anything(), expect.objectContaining({ data: 'content://cache/update/2/Dosh-1.4.0.apk' })));
  });
  it('starts again after Cancel though the phone never says the first has ended, in a folder of its own', async () => {
    mockGitHub.settles = false;
    await start();
    const first = mockGitHub.finish;
    await fireEvent.press(screen.getByText('Cancel'));
    expect([...mockGitHub.files]).toEqual([]);
    await fireEvent.press(screen.getByText('Update'));
    expect(mockGitHub.asked).toHaveLength(2);
    await act(async () => first());
    expect(mockInstaller).not.toHaveBeenCalled();
    expect(screen.getByText('Downloading 1.4.0')).toBeTruthy();
    await act(async () => mockGitHub.finish());
    await waitFor(() => expect(mockInstaller).toHaveBeenCalledWith(expect.anything(), expect.objectContaining({ data: 'content://cache/update/2/Dosh-1.4.0.apk' })));
  });
  it('asks once for two presses in one instant', async () => {
    await open({ version: '1.4.0', oldestApp: '1.3.0' });
    await screen.findByText('Groceries');
    await menu();
    const { onClick } = screen.getByRole('button', { name: 'Update' }).props as { onClick: (e: unknown) => void };
    await act(async () => { onClick({ stopPropagation: () => undefined }); onClick({ stopPropagation: () => undefined }); });
    expect(mockGitHub.asked).toHaveLength(1);
  });
  it('stops when the person signs out', async () => {
    await start();
    await screen.unmount();
    expect(mockGitHub.aborted).toBe(1);
    await act(async () => mockGitHub.finish());
    expect(mockInstaller).not.toHaveBeenCalled();
  });
  it('gives up a version the server has moved on from, and offers the new one', async () => {
    await open({ version: '1.5.0', oldestApp: '1.4.0' });
    await fireEvent.press(await screen.findByText('Update'));
    const real = await createFixtureApi({ signedIn: true }).getVersion();
    api.getVersion = async () => ({ ...real, version: '1.6.0', oldestApp: '1.4.0' });
    jest.spyOn(Date, 'now').mockReturnValue(Date.now() + 6 * 60_000);
    await act(async () => { focusManager.setFocused(false); focusManager.setFocused(true); });
    expect(await screen.findByText('New version: 1.6.0')).toBeTruthy();
    expect(mockGitHub.aborted).toBe(1);
    await fireEvent.press(screen.getByText('Update'));
    expect(mockGitHub.asked.at(-1)).toBe(APK('1.6.0'));
  });
  it('leaves an app that is too old a way on when its server is between two releases', async () => {
    await open({ version: '1.5.1-dev.5+abc1234', oldestApp: '1.5.0' });
    expect(await screen.findByText('Update the app to use this server.')).toBeTruthy();
    await fireEvent.press(screen.getByText('Open GitHub'));
    expect(opened).toHaveBeenCalledWith(RELEASES);
  });
  it('deletes what it fetched when the app next starts', async () => {
    mockGitHub.files.add('cache/update'); mockGitHub.files.add('cache/update/Dosh-1.3.3.apk'); mockGitHub.files.add('cache/other');
    await open({ version: '1.3.3', oldestApp: '1.3.0' });
    await screen.findByText('Groceries');
    expect([...mockGitHub.files]).toEqual(['cache/other']);
  });
});
it('goes on when the version cannot be read', async () => {
  await open(new TypeError('Network request failed'));
  expect(await screen.findByText('Groceries', undefined, { timeout: 8000 })).toBeTruthy();
});

describe('the versions in the menu', () => {
  const check = () => fireEvent.press(screen.getByRole('button', { name: 'Check for updates' }));
  async function seen(answer: Partial<VersionView>) {
    await open(answer);
    await screen.findByText('Groceries');
    await menu();
  }
  it('shows the app\'s and the server\'s', async () => {
    await seen({ version: '1.3.3', latest: null });
    expect(screen.getByText('App 1.3.3 · Server 1.3.3')).toBeTruthy();
    expect(screen.queryByText('Up to date')).toBeNull(); // said only when asked
  });
  it('asks the server again at once when the arrow is pressed, and says it is up to date', async () => {
    await seen({ version: '1.3.3', latest: null });
    let answer = () => undefined as void;
    const held = new Promise<void>((go) => { answer = go; }), real = api.getVersion;
    api.getVersion = jest.fn(async () => { const v = await real(); await held; return v; });
    await check();
    expect(screen.getByText('Checking…')).toBeTruthy();
    await check();
    expect(api.getVersion).toHaveBeenCalledTimes(1);
    await act(async () => answer());
    expect(await screen.findByText('Up to date')).toBeTruthy();
    expect(mockGitHub.asked).toEqual([]);
  });
  it('offers the update when the check finds one', async () => {
    await seen({ version: '1.3.3', latest: null });
    const real = api.getVersion;
    api.getVersion = async () => ({ ...(await real()), version: '1.4.0' });
    await check();
    expect(await screen.findByText('New version: 1.4.0')).toBeTruthy();
    expect(screen.queryByText('Up to date')).toBeNull();
  });
  it('says when it is the server that has an update waiting, since the app follows it', async () => {
    await seen({ version: '1.3.3', latest: '1.4.0' });
    expect(screen.getByText('Dosh 1.4.0 is out. Update your server first.')).toBeTruthy();
    expect(screen.queryByText('Update')).toBeNull();
    await check();
    await waitFor(() => expect(screen.queryByText('Checking…')).toBeNull());
    expect(screen.queryByText('Up to date')).toBeNull();
  });
  it('says so when the server cannot be asked', async () => {
    await seen({ version: '1.3.3', latest: null });
    api.getVersion = async () => { throw new TypeError('Network request failed'); };
    await check();
    expect(await screen.findByText("Can't reach your server.", undefined, { timeout: 8000 })).toBeTruthy();
    expect(screen.getByText('App 1.3.3 · Server 1.3.3')).toBeTruthy();
  });
});
