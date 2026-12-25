import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';

// Two-step sign-in in Settings (SPEC 4.45), against the invented server: any six digits are a right code but 000000.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => (await import('../../testApi')).servedApi(importOriginal, server));

const { createFixtureApi, setSignInSetup } = await import('../../api/fixtures');
const { ToastProvider } = await import('../../ui/Toast');
const { UndoProvider } = await import('../../shell/UndoProvider');
const { SettingsPage } = await import('./SettingsPage');
const { ApiError } = await import('../../api');
const { keys } = await import('../../queries');

const WRONG = 'That code is not right. Codes change every 30 seconds and work once.';
let qc: QueryClient;
function SignInNote() { return <p>Sign-in page: {(useLocation().state as { notice?: string } | null)?.notice}</p>; }
function open(client = new QueryClient({ defaultOptions: { queries: { retry: false } } })) {
  qc = client;
  render(
    <QueryClientProvider client={qc}>
      <ToastProvider><UndoProvider>
        <MemoryRouter initialEntries={['/settings?section=people']}>
          <Routes><Route path="/settings" element={<SettingsPage />} /><Route path="/login" element={<SignInNote />} /></Routes>
        </MemoryRouter>
      </UndoProvider></ToastProvider>
    </QueryClientProvider>,
  );
}
const row = async () => within((await screen.findByText('Two-step sign-in', { selector: '.lbl' })).closest('.prow') as HTMLElement);
const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } });
const press = (name: string) => fireEvent.click(screen.getByRole('button', { name }));
const dialog = () => screen.queryByRole('dialog');
const on = (left = 5, extra = {}) => { server.api = createFixtureApi({ signedIn: true, viewer: 'admin', twoStep: { u1: { left, ...extra } } }); };

beforeEach(() => { sessionStorage.clear(); localStorage.clear(); server.api = createFixtureApi({ signedIn: true, viewer: 'admin' }); });
afterEach(() => { cleanup(); vi.unstubAllGlobals(); vi.restoreAllMocks(); });

async function toScan() {
  open();
  fireEvent.click(await (await row()).findByRole('button', { name: 'Turn on' }));
  type(await screen.findByLabelText('Your current password'), 'right');
  press('Continue');
  return screen.findByLabelText('Code from the app') as Promise<HTMLInputElement>;
}
async function toCodes() {
  type(await toScan(), '123456');
  fireEvent.click(within(dialog() as HTMLElement).getByRole('button', { name: 'Turn on' }));
  return screen.findByRole('heading', { name: 'Save your backup codes' });
}

describe('turning two-step sign-in on', () => {
  it('asks who, then shows the picture and the key, then the codes; the focus follows, and only the codes’ step turns it on', async () => {
    const start = vi.spyOn(server.api, 'startSecondFactor');
    open();
    const r = await row();
    expect(await r.findByText('Off.')).toBeTruthy();
    fireEvent.click(r.getByRole('button', { name: 'Turn on' }));
    const pw = await screen.findByLabelText('Your current password');
    expect(document.activeElement).toBe(pw);
    type(pw, 'wrong');
    press('Continue');
    expect((await screen.findByRole('alert')).textContent).toBe('That is not your current password.');
    expect((pw as HTMLInputElement).value).toBe('');
    await waitFor(() => expect(document.activeElement).toBe(pw));
    type(pw, 'right');
    press('Continue');
    const box = await screen.findByLabelText('Code from the app');
    await waitFor(() => expect(document.activeElement).toBe(box));
    const { secret } = (await start.mock.results[1]?.value) as { secret: string };
    // Whole, in groups of four, as text that wraps; selected and copied by hand it is the key alone, no spaces in it.
    const key = screen.getByRole('group', { name: 'Setup key' });
    expect([...key.querySelectorAll('span')].map((g) => g.textContent)).toEqual(secret.match(/.{4}/g));
    expect(key.textContent).toBe(secret);
    const picture = await screen.findByRole('img', { name: 'Picture to scan with your authenticator app' });
    expect(picture.tagName.toLowerCase()).toBe('svg');
    expect(picture.querySelector('path')?.getAttribute('d')).toMatch(/^M\d/);
    type(box, '123456');
    // Only signing in sends itself on the sixth digit.
    expect(screen.queryByRole('heading', { name: 'Save your backup codes' })).toBeNull();
    fireEvent.click(within(dialog() as HTMLElement).getByRole('button', { name: 'Turn on' }));
    const title = await screen.findByRole('heading', { name: 'Save your backup codes' });
    await waitFor(() => expect(document.activeElement).toBe(title));
    expect(await screen.findByText('Two-step sign-in is on. Your other devices have been signed out.')).toBeTruthy();
    expect(within(dialog() as HTMLElement).getAllByRole('listitem')).toHaveLength(10);
    const done = screen.getByRole('button', { name: 'Done' }) as HTMLButtonElement;
    expect(done.disabled).toBe(true);
    fireEvent.click(screen.getByLabelText('I have saved these'));
    fireEvent.click(done);
    expect(dialog()).toBeNull();
    await waitFor(() => expect(document.activeElement?.id).toBe('pp-title'));
    expect(await (await row()).findByText(/10 backup codes left/)).toBeTruthy();
  });

  it('keeps the secret and the codes out of the query cache and the browser’s storage', async () => {
    const box = await toScan();
    const secret = screen.getByRole('group', { name: 'Setup key' }).textContent ?? '';
    const kept = () => JSON.stringify([qc.getQueryCache().getAll().map((q) => q.state.data), qc.getMutationCache().getAll().map((m) => m.state), { ...localStorage }, { ...sessionStorage }]);
    expect(kept()).not.toContain(secret);
    type(box, '123456');
    fireEvent.click(within(dialog() as HTMLElement).getByRole('button', { name: 'Turn on' }));
    await screen.findByRole('heading', { name: 'Save your backup codes' });
    expect(kept()).not.toContain(screen.getAllByRole('listitem').at(-1)?.textContent);
  });

  it('a wrong code empties and marks the box and keeps the picture', async () => {
    const box = await toScan();
    type(box, '000000');
    fireEvent.click(within(dialog() as HTMLElement).getByRole('button', { name: 'Turn on' }));
    expect((await screen.findByRole('alert')).textContent).toBe(WRONG);
    expect(box.value).toBe('');
    expect(box.getAttribute('aria-invalid')).toBe('true');
    expect(document.getElementById(box.getAttribute('aria-describedby') ?? '')?.textContent).toBe(WRONG);
    await waitFor(() => expect(document.activeElement).toBe(box));
  });

  it('with no clipboard (plain HTTP), Copy selects the whole key and says to press Ctrl+C', async () => {
    await toScan();
    vi.stubGlobal('navigator', { ...navigator, clipboard: undefined });
    press('Copy setup key');
    expect(await screen.findByText('Could not copy here. It is selected: press Ctrl+C.')).toBeTruthy();
    expect(window.getSelection()?.toString()).toBe(screen.getByRole('group', { name: 'Setup key' }).textContent);
  });

  it('closed before the code is confirmed, by Cancel or Escape, leaves it off and gives the focus back', async () => {
    const box = await toScan();
    fireEvent.keyDown(box, { key: 'Escape' });
    expect(dialog()).toBeNull();
    const button = (await row()).getByRole('button', { name: 'Turn on' });
    await waitFor(() => expect(document.activeElement).toBe(button));
    expect((await server.api.getSecondFactor()).state).toBe('off');
  });

  it('too late: back to the first step in the server’s words, the key gone', async () => {
    const box = await toScan();
    vi.spyOn(server.api, 'confirmSecondFactor').mockRejectedValueOnce(new ApiError(409, 'Too long. Start again.', null, 'second_factor_start_again'));
    type(box, '123456');
    fireEvent.click(within(dialog() as HTMLElement).getByRole('button', { name: 'Turn on' }));
    expect((await screen.findByRole('alert')).textContent).toBe('Too long. Start again.');
    expect(screen.queryByRole('group', { name: 'Setup key' })).toBeNull();
    await waitFor(() => expect(document.activeElement).toBe(screen.getByLabelText('Your current password')));
  });

  it('cannot be closed while the code is being confirmed, or before the codes are said to be saved', async () => {
    const box = await toScan();
    let answer: (v: { backupCodes: string[] }) => void = () => undefined;
    vi.spyOn(server.api, 'confirmSecondFactor').mockImplementationOnce(() => new Promise((r) => { answer = r; }));
    type(box, '123456');
    fireEvent.click(within(dialog() as HTMLElement).getByRole('button', { name: 'Turn on' }));
    fireEvent.keyDown(box, { key: 'Escape' });
    expect((screen.getByRole('button', { name: 'Cancel' }) as HTMLButtonElement).disabled).toBe(true);
    await act(async () => { answer({ backupCodes: ['aaaa-bbbb-cccc-dddd'] }); await Promise.resolve(); });
    const title = await screen.findByRole('heading', { name: 'Save your backup codes' });
    fireEvent.keyDown(title, { key: 'Escape' });
    expect(dialog()).toBeTruthy();
    expect(document.activeElement).toBe(screen.getByLabelText('I have saved these'));
    fireEvent.click(screen.getByLabelText('I have saved these'));
    fireEvent.keyDown(title, { key: 'Escape' });
    expect(dialog()).toBeNull();
  });

  it('no answer to the code, and it is on: says the codes cannot be shown and offers new ones', async () => {
    const box = await toScan();
    const real = server.api.confirmSecondFactor.bind(server.api);
    vi.spyOn(server.api, 'confirmSecondFactor').mockImplementationOnce(async (c) => { await real(c); throw new TypeError('Failed to fetch'); });
    type(box, '123456');
    fireEvent.click(within(dialog() as HTMLElement).getByRole('button', { name: 'Turn on' }));
    expect(await screen.findByText(/Two-step sign-in is on, but the answer with your backup codes was lost/)).toBeTruthy();
    press('Close');
    expect(await (await row()).findByRole('button', { name: 'New backup codes' })).toBeTruthy();
  });

  it('no answer to the code, and it is still off: the code can be sent again', async () => {
    const box = await toScan();
    vi.spyOn(server.api, 'confirmSecondFactor').mockRejectedValueOnce(new TypeError('Failed to fetch'));
    type(box, '123456');
    fireEvent.click(within(dialog() as HTMLElement).getByRole('button', { name: 'Turn on' }));
    expect((await screen.findByRole('alert')).textContent).toBe('Could not reach the server. Type a new code and try again.');
    expect(screen.getByRole('group', { name: 'Setup key' })).toBeTruthy();
  });

  it('no answer to the code, and this browser is signed out: says so and goes to sign in', async () => {
    const box = await toScan();
    vi.spyOn(server.api, 'confirmSecondFactor').mockRejectedValueOnce(new TypeError('Failed to fetch'));
    vi.spyOn(server.api, 'getMe').mockRejectedValue(new ApiError(401, 'Sign in.'));
    type(box, '123456');
    fireEvent.click(within(dialog() as HTMLElement).getByRole('button', { name: 'Turn on' }));
    expect(await screen.findByText(/^Sign-in page: .*new backup codes/)).toBeTruthy();
  });

  it('copies the ten codes, and downloads them as a text file made in the browser', async () => {
    await toCodes();
    const codes = screen.getAllByRole('listitem').map((li) => li.textContent);
    const writeText = vi.fn(() => Promise.resolve());
    vi.stubGlobal('navigator', { ...navigator, clipboard: { writeText } });
    press('Copy');
    await waitFor(() => expect(writeText).toHaveBeenCalledWith(codes.join('\n')));
    let file: Blob | undefined;
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: (b: Blob) => { file = b; return 'blob:x'; }, revokeObjectURL: () => undefined }));
    let name = '';
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) { name = this.download; });
    press('Download');
    expect(name).toBe('backup-codes.txt');
    const text = await new Promise<string>((r) => { const f = new FileReader(); f.onload = () => r(String(f.result)); f.readAsText(file as Blob); });
    for (const c of codes) expect(text).toContain(c);
  });
});

describe('while two-step sign-in is on', () => {
  it('says how many backup codes are left, in amber from two', async () => {
    on(5); open();
    expect(await (await row()).findByText(/5 backup codes left\./)).toBeTruthy();
    expect(document.querySelector('.sf-low')).toBeNull();
    cleanup();
    on(1); open();
    expect((await (await row()).findByText('1 backup code left.')).className).toBe('sf-low');
  });

  it('New backup codes takes the password and a code, says what it does, and shows ten once', async () => {
    on(1); open();
    const renew = vi.spyOn(server.api, 'newBackupCodes');
    fireEvent.click(await (await row()).findByRole('button', { name: 'New backup codes' }));
    const box = await screen.findByLabelText('Code from your authenticator app');
    const pw = screen.getByLabelText('Your current password');
    await waitFor(() => expect(document.activeElement).toBe(pw));
    expect(screen.getByText(/New backup codes replace the old ones\..*Enter your current password and the code/)).toBeTruthy();
    type(box, '123456');
    expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Confirm' }).disabled).toBe(true); // the code alone is not enough
    type(pw, 'right');
    press('Confirm');
    const title = await screen.findByRole('heading', { name: 'Save your backup codes' });
    expect(renew).toHaveBeenLastCalledWith({ proof: { password: 'right', code: '123456' } });
    await waitFor(() => expect(document.activeElement).toBe(title));
    expect(within(dialog() as HTMLElement).getAllByRole('listitem')).toHaveLength(10);
    fireEvent.click(screen.getByLabelText('I have saved these'));
    press('Done');
    expect(await (await row()).findByText(/10 backup codes left/)).toBeTruthy();
  });

  it('no answer to New backup codes: says the old ones may be gone and to make them again', async () => {
    on(4); open();
    vi.spyOn(server.api, 'newBackupCodes').mockRejectedValueOnce(new TypeError('Failed to fetch'));
    fireEvent.click(await (await row()).findByRole('button', { name: 'New backup codes' }));
    expect(await screen.findByText(/The old backup codes may no longer work.*Make new ones again\./)).toBeTruthy();
    expect(dialog()).toBeNull();
  });

  it('Turn off takes the password and a code', async () => {
    on(); open();
    const off = vi.spyOn(server.api, 'turnOffSecondFactor');
    fireEvent.click(await (await row()).findByRole('button', { name: 'Turn off' }));
    const pw = await screen.findByLabelText('Your current password');
    expect(screen.getByText(/Your password alone will sign you in\./)).toBeTruthy();
    type(pw, 'right');
    type(screen.getByLabelText('Code from your authenticator app'), '123456');
    press('Confirm');
    expect(await screen.findByText('Two-step sign-in is off')).toBeTruthy();
    expect(off).toHaveBeenLastCalledWith({ proof: { password: 'right', code: '123456' } });
    expect(await (await row()).findByText('Off.')).toBeTruthy();
    await waitFor(() => expect(document.activeElement?.id).toBe('pp-title'));
  });

  it('one proof box at a time: Turn off lets go of New backup codes held for proof', async () => {
    on(); open();
    const renew = vi.spyOn(server.api, 'newBackupCodes');
    fireEvent.click(await (await row()).findByRole('button', { name: 'New backup codes' }));
    await screen.findByLabelText('Code from your authenticator app');
    fireEvent.click((await row()).getByRole('button', { name: 'Turn off' }));
    await screen.findByText(/Your password alone will sign you in\./);
    expect(screen.getAllByLabelText('Code from your authenticator app')).toHaveLength(1);
    expect(renew).toHaveBeenCalledTimes(1);
    fireEvent.click((await row()).getByRole('button', { name: 'New backup codes' }));
    await waitFor(() => expect(screen.queryByText(/Your password alone will sign you in\./)).toBeNull());
    await screen.findByText(/New backup codes replace the old ones\./);
    expect(await screen.findAllByLabelText('Code from your authenticator app')).toHaveLength(1);
  });

  it('changing your own password sends the code typed in its form', async () => {
    on(); open();
    const patch = vi.spyOn(server.api, 'updateMe');
    await (await row()).findByText('On.');
    press('Change password');
    type(screen.getByLabelText('Current password'), 'right');
    type(screen.getByLabelText('Code from your authenticator app'), '123456');
    type(screen.getByLabelText('New password'), 'new-password-1');
    type(screen.getByLabelText('New password again'), 'new-password-1');
    press('Change password');
    expect(await screen.findByText('Your password was changed. Other devices have been signed out.')).toBeTruthy();
    expect(patch.mock.calls).toEqual([[{ password: 'new-password-1', proof: { password: 'right', code: '123456' } }]]);
  });

  it('a password change refused after its form sent a code reads the number of backup codes again', async () => {
    on(); open();
    await (await row()).findByText('On.');
    vi.spyOn(server.api, 'updateMe').mockRejectedValue(new ApiError(409, 'Your password was changed meanwhile.', null, 'password_changed'));
    const read = vi.spyOn(server.api, 'getSecondFactor');
    press('Change password');
    type(screen.getByLabelText('Current password'), 'right');
    type(screen.getByLabelText('Code from your authenticator app'), '123456');
    type(screen.getByLabelText('New password'), 'new-password-1');
    type(screen.getByLabelText('New password again'), 'new-password-1');
    press('Change password');
    expect(await screen.findByText('Your password was changed meanwhile.')).toBeTruthy();
    await waitFor(() => expect(read).toHaveBeenCalledTimes(1));
  });

  it('is not shown once password sign-in is off, whatever was read before', async () => {
    on(); open();
    await (await row()).findByText('On.');
    const config = await server.api.getAuthConfig();
    cleanup();
    vi.spyOn(server.api, 'getAuthConfig').mockResolvedValue({ ...config, passwordEnabled: false });
    qc.setQueryData(keys.authConfig, { ...config, passwordEnabled: false });
    open(qc);
    await screen.findByRole('heading', { name: /^Alex/ });
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(qc.getQueryData(keys.secondFactor('u1'))).toBeTruthy(); // still held: the switched-off read would hand it back
    expect(screen.queryByText('Two-step sign-in')).toBeNull();
  });

  it('a backup code used on the same panel, to connect single sign-on, takes one off the number left', async () => {
    setSignInSetup('environment'); // with a provider set up
    on(5, { backupCodes: ['aaaa-bbbb-cccc-dddd'] });
    open();
    await (await row()).findByText('5 backup codes left.', { exact: false });
    fireEvent.click(await screen.findByRole('button', { name: /^Connect/ }));
    fireEvent.click(await screen.findByRole('button', { name: 'Use a backup code' }));
    type(screen.getByLabelText('Backup code'), 'aaaa-bbbb-cccc-dddd');
    press('Confirm');
    expect(await screen.findByText('4 backup codes left.', { exact: false })).toBeTruthy();
  });

  it('is not shown to someone with no password', async () => {
    server.api = createFixtureApi({ signedIn: true, viewer: 'member' });
    open();
    await screen.findByText('You have no password.');
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(screen.queryByText('Two-step sign-in')).toBeNull();
  });
});

describe('someone else’s two-step sign-in, for an administrator', () => {
  it('is not shown once password sign-in is off', async () => {
    open();
    fireEvent.click(await screen.findByRole('button', { name: 'Morgan' }));
    await row();
    act(() => { qc.setQueryData(keys.authConfig, (old: object | undefined) => ({ ...old, passwordEnabled: false })); });
    await waitFor(() => expect(screen.queryByText('Two-step sign-in')).toBeNull());
    expect(screen.getByRole('heading', { name: /^Morgan/ })).toBeTruthy();
  });

  it('shows only for a person who has it on, and Turn off says what that leaves', async () => {
    open();
    fireEvent.click(await screen.findByRole('button', { name: 'Morgan' }));
    fireEvent.click((await row()).getByRole('button', { name: 'Turn off' }));
    type(await screen.findByLabelText('Your current password'), 'right');
    expect(screen.getByText(/Morgan's password alone will sign them in\./)).toBeTruthy();
    press('Confirm');
    expect(await screen.findByText('Two-step sign-in turned off for Morgan')).toBeTruthy();
    await waitFor(() => expect(screen.queryByText('Two-step sign-in')).toBeNull());
    await waitFor(() => expect(document.activeElement?.id).toBe('pp-title'));
    fireEvent.click(screen.getByRole('button', { name: 'Jordan' }));
    await screen.findByRole('heading', { name: /^Jordan/ });
    expect(screen.queryByText('Two-step sign-in')).toBeNull();
  });
});
