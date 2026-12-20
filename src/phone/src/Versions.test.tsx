import { Linking } from 'react-native';
import { fireEvent, render, screen } from '@testing-library/react-native';
import type { Api } from '../../web/src/api/api';
import { createFixtureApi } from '../../web/src/api/fixtures';
import type { Me, VersionView } from '../../web/src/api/types';
import { SignedIn } from './SignedIn';
import * as session from './session';

// The app as released, 1.2.3, against servers older and newer than it (docs/SPEC.md 4.41).
jest.mock('../app.json', () => ({ expo: { version: '1.2.3' } }));
jest.mock('./session', () => ({ ...jest.requireActual<object>('./refused'), apiFor: jest.fn(), lastBudget: jest.fn(async () => null), rememberBudget: jest.fn(async () => undefined) }));
jest.mock('react-native-safe-area-context', () => ({ SafeAreaProvider: ({ children }: { children: React.ReactNode }) => children, useSafeAreaInsets: () => ({ top: 0, right: 0, bottom: 0, left: 0 }) }));

const ME: Me = { id: 'u1', username: 'alex', displayName: 'Alex', isAdmin: true, hasPassword: true, hasOidc: false, lastSignedInAt: null };
const RELEASES = 'https://github.com/pitslug/Dosh/releases/latest';
let api: Api, signedOut: jest.Mock, opened: jest.SpyInstance;
async function open(answer: Partial<VersionView> | Error) {
  api = createFixtureApi({ signedIn: true });
  const real = await api.getVersion();
  api.getVersion = jest.fn(async () => { if (answer instanceof Error) throw answer; return { ...real, ...answer }; });
  jest.mocked(session.apiFor).mockReturnValue(api);
  opened = jest.spyOn(Linking, 'openURL').mockResolvedValue(true);
  signedOut = jest.fn();
  await render(<SignedIn server="https://a.example" me={ME} onEnded={() => undefined} onSignOut={signedOut} />);
}
afterEach(() => jest.restoreAllMocks());

it('stops when the server no longer works with it, and opens where the new one is', async () => {
  await open({ version: '1.4.0', oldestApp: '1.3.0' });
  expect(await screen.findByText('Update the app to use this server.')).toBeTruthy();
  expect(screen.queryByText('Groceries')).toBeNull();
  expect(screen.queryByRole('tab')).toBeNull();
  await fireEvent.press(screen.getByText('Get the new version'));
  expect(opened).toHaveBeenCalledWith(RELEASES);
  await fireEvent.press(screen.getByText('Sign out'));
  expect(signedOut).toHaveBeenCalledTimes(1);
});
it('stops at a server older than it needs, and goes on once that is updated', async () => {
  await open({ version: '1.1.0', oldestApp: undefined });
  expect(await screen.findByText('This app needs Dosh 1.2.0 or newer on your server.')).toBeTruthy();
  expect(screen.queryByText('Get the new version')).toBeNull();
  const real = await createFixtureApi({ signedIn: true }).getVersion();
  api.getVersion = async () => ({ ...real, version: '1.2.0', oldestApp: '1.2.0' });
  await fireEvent.press(screen.getByText('Try again'));
  expect(await screen.findByText('Groceries')).toBeTruthy();
});
it('draws no page before it knows the server\'s version', async () => {
  let answer = () => undefined as void;
  const held = new Promise<void>((go) => { answer = go; });
  await open({});
  await screen.unmount();
  const real = await createFixtureApi({ signedIn: true }).getVersion();
  api.getVersion = async () => { await held; return { ...real, version: '1.1.0' }; };
  await render(<SignedIn server="https://a.example" me={ME} onEnded={() => undefined} onSignOut={signedOut} />);
  await new Promise((done) => setTimeout(done, 300));
  expect(screen.queryByText('Groceries')).toBeNull();
  answer();
  expect(await screen.findByText(/^This app needs Dosh/)).toBeTruthy();
});
it.each([['a newer release', '1.3.0', true], ['the same release', '1.2.3', false], ['a development build', '1.3.1-dev.4+abc1234', false]])('says in the menu that there is a new version only for %s', async (_, version, says) => {
  await open({ version, oldestApp: '1.2.0' });
  await screen.findByText('Groceries');
  await fireEvent.press(screen.getByRole('button', { name: /budgets and signing out/ }));
  expect(!!screen.queryByText('A new version of the app is available')).toBe(says);
  if (!says) return;
  await fireEvent.press(screen.getByText('A new version of the app is available'));
  expect(opened).toHaveBeenCalledWith(RELEASES);
});
it('goes on when the version cannot be read', async () => {
  await open(new TypeError('Network request failed'));
  expect(await screen.findByText('Groceries', undefined, { timeout: 8000 })).toBeTruthy();
});
