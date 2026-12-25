import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { Api } from '../api';
import { createFixtureApi, FIXTURE_BACKUP_CODE, setSignInCase, type FixtureOptions, setSignInSetup } from './index';

// The invented server's two-step sign-in answers as docs/SPEC.md 4.45 says the real one does. Any six digits are a right
// code but 000000, and each is right once.

const WRONG = 'That code is not right. Codes change every 30 seconds and work once.';
const TRIES_CODE_ALONE = 'Too many wrong codes. Use a backup code, or try again later. If you did not enter them, someone may be using your account: sign out everywhere and change your password.';
const TRIES = 'Too many wrong codes. Use a backup code, or try again later. If you did not enter them, someone knows your password: change it.';
const UNREADABLE = 'Codes from your authenticator app cannot be checked: this server has lost the key that protects them. Use a backup code, or ask an administrator to turn two-step sign-in off.';
const SET_UP_TRIES = 'Too many wrong codes. Wait a few minutes and try again.';
const OFF = 'Two-step sign-in is off.';
const ALREADY_ON = 'Two-step sign-in is already on.';
const UNAVAILABLE = 'Two-step sign-in is for people who sign in with a password.';
const KEYS_NOT_KEPT = 'Two-step sign-in cannot be turned on until the server keeps its signing keys. Set DATA_DIR to a kept volume first.';
const START_AGAIN = 'That set-up has run out. Start again and scan the new picture.';
const NEEDED = 'Enter the code from your authenticator app. If this app has no box for it, update the app.';
const ASK_CODE = 'Enter the code from your authenticator app to make this change.';
const ASK_BOTH = 'Enter your current password and the code from your authenticator app to make this change.';
const NOT_YOURS = 'Turn yours off in your own settings.';

/** The server's own files, read from disk (Node's types are not in the client's build, hence the casts). */
async function serverSource(): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return ['SecondFactorEndpoints.cs', 'FreshSignIn.cs'].map((f) => fs.readFileSync(`${cwd}/../Api/Auth/${f}`, 'utf8')).join(' ');
}
const make = (o: FixtureOptions = {}) => createFixtureApi({ signedIn: true, viewer: 'admin', ...o });
const on = (o: Partial<NonNullable<FixtureOptions['twoStep']>[string]> = {}) => make({ twoStep: { u1: { left: 3, ...o } } });
async function turnOn(api: Api): Promise<string[]> {
  await api.startSecondFactor({ proof: { password: 'right' } });
  return (await api.confirmSecondFactor('123456')).backupCodes;
}

beforeEach(() => sessionStorage.clear());
afterEach(() => { vi.restoreAllMocks(); });

describe('two-step sign-in in the fixtures', () => {
  it('copies every word and code from the server’s own source, as one whole string literal there', async () => {
    const source = await serverSource();
    const words = [WRONG, TRIES, TRIES_CODE_ALONE, UNREADABLE, SET_UP_TRIES, OFF, ALREADY_ON, UNAVAILABLE, KEYS_NOT_KEPT, START_AGAIN, NEEDED, ASK_CODE, ASK_BOTH, NOT_YOURS];
    for (const w of words) expect(source, w).toContain(`"${w}"`);
    for (const c of ['needed', 'wrong', 'tries', 'unreadable', 'on', 'off', 'unavailable', 'keys_not_kept', 'start_again']) expect(source, c).toContain(`"second_factor_${c}"`);
    // And the fixtures hold these and no others.
    const { WORDS } = await import('./secondFactor');
    expect(Object.values(WORDS).sort()).toEqual([...words].sort());
  });

  it('five wrong codes while setting it up are too many, in words that name no backup code, a new start or not; a malformed one is not counted', async () => {
    const api = make();
    await api.startSecondFactor({ proof: { password: 'right' } });
    for (let i = 0; i < 6; i++) await expect(api.confirmSecondFactor('12345')).rejects.toMatchObject({ status: 400, code: 'second_factor_wrong' });
    for (let i = 0; i < 5; i++) await expect(api.confirmSecondFactor('000000')).rejects.toMatchObject({ status: 400, code: 'second_factor_wrong', message: WRONG });
    await api.startSecondFactor({ proof: { password: 'right' } });
    await expect(api.confirmSecondFactor('123456')).rejects.toMatchObject({ status: 429, code: 'second_factor_tries', message: SET_UP_TRIES });
  });

  it('checks in the server’s order: what cannot be done is said before any proof is asked for', async () => {
    const ssoOnly = make({ viewer: 'member' }); // no password
    for (const ask of [ssoOnly.startSecondFactor({}), ssoOnly.confirmSecondFactor('123456'), ssoOnly.newBackupCodes({})]) {
      await expect(ask).rejects.toMatchObject({ status: 409, code: 'second_factor_unavailable', message: UNAVAILABLE });
    }
    await expect(make().newBackupCodes({})).rejects.toMatchObject({ status: 409, code: 'second_factor_off', message: OFF });
    await expect(on().startSecondFactor({})).rejects.toMatchObject({ status: 409, code: 'second_factor_on', message: ALREADY_ON });
    setSignInSetup('environment'); // its keys are not kept in the data folder
    await expect(make().startSecondFactor({})).rejects.toMatchObject({ status: 409, code: 'second_factor_keys_not_kept', message: KEYS_NOT_KEPT });
    setSignInSetup('database');
    // Off for someone who does not have it on asks for nothing and changes nothing.
    await expect(make().turnOffSecondFactorFor('u3', {})).resolves.toMatchObject({ id: 'u3', hasSecondFactor: false });
  });

  it('your own password set from the people list asks for both, as from your own panel', async () => {
    await expect(on().updateUser('u1', { password: 'new-password-1', proof: { code: '123456' } })).rejects.toMatchObject({ freshSignIn: 'password_and_code', message: ASK_BOTH });
  });

  it('Start needs the password, and answers a new secret and its address each time', async () => {
    const api = make();
    expect(await api.getSecondFactor()).toEqual({ state: 'off', backupCodesLeft: 0 });
    await expect(api.startSecondFactor({})).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    const a = await api.startSecondFactor({ proof: { password: 'right' } });
    expect(a.secret).toMatch(/^[A-Z2-7]{32}$/);
    expect(a.uri).toBe(`otpauth://totp/Dosh:alex?secret=${a.secret}&issuer=Dosh&algorithm=SHA1&digits=6&period=30`);
    expect((await api.startSecondFactor({ proof: { password: 'right' } })).secret).not.toBe(a.secret);
    expect((await api.getSecondFactor()).state).toBe('off');
  });

  it('Confirm refuses a wrong code and one too late, and answers ten backup codes', async () => {
    const api = make();
    await expect(api.confirmSecondFactor('123456')).rejects.toMatchObject({ status: 409, code: 'second_factor_start_again' });
    await api.startSecondFactor({ proof: { password: 'right' } });
    await expect(api.confirmSecondFactor('000000')).rejects.toMatchObject({ status: 400, code: 'second_factor_wrong', message: WRONG });
    const now = Date.now();
    vi.spyOn(Date, 'now').mockReturnValue(now + 16 * 60_000);
    await expect(api.confirmSecondFactor('123456')).rejects.toMatchObject({ status: 409, code: 'second_factor_start_again', message: START_AGAIN });
    vi.restoreAllMocks();
    const codes = (await api.confirmSecondFactor('123456')).backupCodes;
    expect(new Set(codes).size).toBe(10);
    for (const c of codes) expect(c).toMatch(/^([0-9a-hjkmnp-tv-z]{4}-){3}[0-9a-hjkmnp-tv-z]{4}$/);
    expect(await api.getSecondFactor()).toEqual({ state: 'on', backupCodesLeft: 10 });
    expect((await api.listUsers()).find((u) => u.id === 'u1')?.hasSecondFactor).toBe(true);
    await expect(api.startSecondFactor({ proof: { code: '222222' } })).rejects.toMatchObject({ status: 409, code: 'second_factor_on' });
  });

  it('while it is on a fresh sign-in takes a code and not the password, and each code once', async () => {
    const api = on();
    const ask = { status: 403, freshSignIn: 'code', message: 'Enter the code from your authenticator app to make this change.' };
    await expect(api.updateUser('u2', { isAdmin: true })).rejects.toMatchObject(ask);
    await expect(api.updateUser('u2', { isAdmin: true, proof: { password: 'right' } })).rejects.toMatchObject(ask);
    await expect(api.updateUser('u2', { isAdmin: true, proof: { code: '000000' } })).rejects.toMatchObject({ status: 403, freshSignIn: 'code', code: 'second_factor_wrong', message: WRONG });
    await expect(api.updateUser('u2', { isAdmin: true, proof: { code: '123456' } })).resolves.toMatchObject({ isAdmin: true });
    await expect(api.startOidcLink({ proof: { code: '123456' }, returnUrl: '/' })).rejects.toBeTruthy();
    await expect(api.updateUser('u4', { isAdmin: true, proof: { code: '123456' } })).rejects.toMatchObject({ code: 'second_factor_wrong' });
  });

  it('five wrong codes stop the app’s codes, not a backup code, which works once', async () => {
    const api = on({ backupCodes: ['abcd-efgh-jkmn-pqrs'], left: 1 });
    const promote = (code: string) => api.updateUser('u4', { isAdmin: true, proof: { code } });
    for (let i = 0; i < 5; i++) await expect(promote('000000')).rejects.toMatchObject({ status: 403 });
    await expect(promote('123456')).rejects.toMatchObject({ status: 429, freshSignIn: 'code', code: 'second_factor_tries', message: TRIES_CODE_ALONE });
    // Read with case, spaces and hyphens ignored.
    await expect(promote(' ABCD efgh-jkmnpqrs')).resolves.toMatchObject({ isAdmin: true });
    await expect(api.updateUser('u2', { isAdmin: true, proof: { code: 'abcd-efgh-jkmn-pqrs' } })).rejects.toMatchObject({ code: 'second_factor_wrong' });
  });

  it('an unreadable secret refuses the app’s codes in its own words', async () => {
    await expect(on({ unreadable: true }).updateUser('u4', { isAdmin: true, proof: { code: '123456' } })).rejects.toMatchObject({ status: 403, freshSignIn: 'code', code: 'second_factor_unreadable', message: UNREADABLE });
  });

  it('new backup codes take both, because they stand in for the app', async () => {
    const api = on();
    const ask = { status: 403, freshSignIn: 'password_and_code', message: ASK_BOTH };
    await expect(api.newBackupCodes({})).rejects.toMatchObject(ask);
    await expect(api.newBackupCodes({ proof: { code: '123456' } })).rejects.toMatchObject(ask);
    await expect(api.newBackupCodes({ proof: { password: 'right' } })).rejects.toMatchObject(ask);
    expect((await api.newBackupCodes({ proof: { password: 'right', code: '123456' } })).backupCodes).toHaveLength(10); // not spent by the refusal
  });

  it('changing your password and turning it off take both, the password judged first so a wrong one spends no code', async () => {
    const api = on();
    for (const proof of [undefined, { password: 'right' }, { code: '123456' }]) {
      await expect(api.turnOffSecondFactor({ proof })).rejects.toMatchObject({ status: 403, freshSignIn: 'password_and_code' });
      await expect(api.updateMe({ password: 'new-password-1', proof })).rejects.toMatchObject({ status: 403, freshSignIn: 'password_and_code' });
    }
    await expect(api.turnOffSecondFactor({ proof: { password: 'wrong', code: '123456' } })).rejects.toMatchObject({ freshSignIn: 'password_and_code', message: 'That is not your current password.' });
    await api.turnOffSecondFactor({ proof: { password: 'right', code: '123456' } });
    expect(await api.getSecondFactor()).toEqual({ state: 'off', backupCodesLeft: 0 });
    await expect(api.turnOffSecondFactor({})).resolves.toBeUndefined();
  });

  it('an administrator turns it off for someone else, never for themselves', async () => {
    const api = make({ twoStep: { u4: { left: 2 } } });
    await expect(api.turnOffSecondFactorFor('u1', { proof: { password: 'right' } })).rejects.toMatchObject({ status: 409, message: 'Turn yours off in your own settings.' });
    await expect(api.turnOffSecondFactorFor('u4', {})).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    expect(await api.turnOffSecondFactorFor('u4', { proof: { password: 'right' } })).toMatchObject({ id: 'u4', hasSecondFactor: false });
    await expect(make({ viewer: 'member' }).turnOffSecondFactorFor('u4', {})).rejects.toMatchObject({ status: 403, freshSignIn: null });
  });

  it('is unavailable to someone with no password', async () => {
    expect((await make({ viewer: 'member' }).getSecondFactor()).state).toBe('unavailable');
    await expect(make({ viewer: 'member' }).startSecondFactor({})).rejects.toMatchObject({ status: 409 });
  });

  it('signing in asks for the code only once the password is right', async () => {
    const api = on({ backupCodes: ['abcd-efgh-jkmn-pqrs'], left: 1 });
    await api.logout();
    const who = { username: 'alex', password: 'right' };
    await expect(api.login({ ...who, password: 'wrong', code: '123456' })).rejects.toMatchObject({ status: 401, code: null });
    await expect(api.login(who)).rejects.toMatchObject({ status: 401, code: 'second_factor_needed', message: 'Enter the code from your authenticator app. If this app has no box for it, update the app.' });
    await expect(api.login({ ...who, code: '000000' })).rejects.toMatchObject({ status: 401, code: 'second_factor_wrong', message: WRONG });
    await expect(api.getMe()).rejects.toMatchObject({ status: 401 });
    await api.login({ ...who, code: '123456' });
    await expect(api.getMe()).resolves.toMatchObject({ username: 'alex' });
  });

  it('turning it on is asked for at the next sign-in, and a code for someone without it is ignored', async () => {
    const api = make();
    const [first = ''] = await turnOn(api);
    await api.logout();
    await expect(api.login({ username: 'alex', password: 'right' })).rejects.toMatchObject({ code: 'second_factor_needed' });
    await api.login({ username: 'alex', password: 'right', code: first });
    expect((await api.getSecondFactor()).backupCodesLeft).toBe(9);
    const plain = make({ signedIn: false });
    await expect(plain.login({ username: 'alex', password: 'right', code: '000000' })).resolves.toBeUndefined();
  });

  it('the sign-in page’s preview asks everyone, and takes the one backup code it names', async () => {
    setSignInCase('code');
    const api = make({ signedIn: false });
    expect(await api.getAuthConfig()).toMatchObject({ passwordEnabled: true, oidcEnabled: false, needsSetup: false });
    await expect(api.login({ username: 'x', password: 'right' })).rejects.toMatchObject({ code: 'second_factor_needed' });
    await expect(api.login({ username: 'x', password: 'right', code: FIXTURE_BACKUP_CODE })).resolves.toBeUndefined();
  });
});
