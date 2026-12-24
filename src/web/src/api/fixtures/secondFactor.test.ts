import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { Api } from '../api';
import { createFixtureApi, FIXTURE_BACKUP_CODE, setSignInCase, type FixtureOptions } from './index';

// The invented server's two-step sign-in answers as docs/SPEC.md 4.45 says the real one does. Any six digits are a right
// code but 000000, and each is right once.

const WRONG = 'That code is not right. Codes change every 30 seconds and work once.';
const TRIES = 'Too many wrong codes. Use a backup code, or try again later. If you did not enter them, someone knows your password: change it.';
const UNREADABLE = 'Codes from your authenticator app cannot be checked: this server has lost the key that protects them. Use a backup code, or ask an administrator to turn two-step sign-in off.';
const make = (o: FixtureOptions = {}) => createFixtureApi({ signedIn: true, viewer: 'admin', ...o });
const on = (o: Partial<NonNullable<FixtureOptions['twoStep']>[string]> = {}) => make({ twoStep: { u1: { left: 3, ...o } } });
async function turnOn(api: Api): Promise<string[]> {
  await api.startSecondFactor({ proof: { password: 'right' } });
  return (await api.confirmSecondFactor('123456')).backupCodes;
}

beforeEach(() => sessionStorage.clear());
afterEach(() => { vi.restoreAllMocks(); });

describe('two-step sign-in in the fixtures', () => {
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
    await expect(api.confirmSecondFactor('000000')).rejects.toMatchObject({ code: 'second_factor_wrong', message: WRONG });
    const now = Date.now();
    vi.spyOn(Date, 'now').mockReturnValue(now + 16 * 60_000);
    await expect(api.confirmSecondFactor('123456')).rejects.toMatchObject({ status: 409, code: 'second_factor_start_again' });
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
    await expect(api.newBackupCodes({ proof: { code: '123456' } })).rejects.toMatchObject({ code: 'second_factor_wrong' });
  });

  it('five wrong codes stop the app’s codes, not a backup code, which works once', async () => {
    const api = on({ backupCodes: ['abcd-efgh-jkmn-pqrs'], left: 1 });
    for (let i = 0; i < 5; i++) await expect(api.newBackupCodes({ proof: { code: '000000' } })).rejects.toMatchObject({ status: 403 });
    await expect(api.newBackupCodes({ proof: { code: '123456' } })).rejects.toMatchObject({ status: 429, freshSignIn: null, code: 'second_factor_tries', message: TRIES });
    // Read with case, spaces and hyphens ignored.
    expect((await api.newBackupCodes({ proof: { code: ' ABCD efgh-jkmnpqrs' } })).backupCodes).toHaveLength(10);
    await expect(api.newBackupCodes({ proof: { code: 'abcd-efgh-jkmn-pqrs' } })).rejects.toMatchObject({ code: 'second_factor_wrong' });
  });

  it('an unreadable secret refuses the app’s codes in its own words', async () => {
    await expect(on({ unreadable: true }).newBackupCodes({ proof: { code: '123456' } })).rejects.toMatchObject({ status: 403, freshSignIn: 'code', code: 'second_factor_unreadable', message: UNREADABLE });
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
