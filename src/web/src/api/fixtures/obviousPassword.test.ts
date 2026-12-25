import { describe, expect, it } from 'vitest';
import { createFixtureApi } from './index';
import { OBVIOUS, refusePassword } from './obviousPassword';
import table from './obviousPasswords.cases.json';

const OBVIOUS_ONE = 'Password2026!';
const words = table.words as Record<string, string>;

describe('the fixtures refuse the passwords the server does', () => {
  it.each(table.cases)('$password', ({ password, why }) => {
    expect(refusePassword(password, 'robin.wattle', 'Robin Wattle')).toBe(why === null ? null : words[why]);
  });
  it('says it in the server\'s words', () => expect(OBVIOUS).toEqual(table.words));
  it('judges the length first', () => expect(refusePassword('password1')).toBe('Use a password of at least 10 characters.'));

  it('wherever a password is set', async () => {
    const api = createFixtureApi();
    await api.login({ username: 'someone', password: 'right' });
    const refusal = { status: 400, message: OBVIOUS.word };
    // Before the fresh sign-in and the username, as the server judges it.
    await expect(api.createUser({ username: 'alex', displayName: 'Robin Wattle', password: OBVIOUS_ONE, isAdmin: false })).rejects.toMatchObject(refusal);
    await expect(api.createUser({ username: 'alex', displayName: 'Robin Wattle', password: 'seven-crates-of-limes', isAdmin: false })).rejects.toMatchObject({ status: 403 });
    await expect(api.createUser({ username: 'robin.wattle', displayName: 'Robin Wattle', password: OBVIOUS_ONE, isAdmin: false, proof: { password: 'right' } })).rejects.toMatchObject(refusal);
    await expect(api.createUser({ username: 'robin.wattle', displayName: 'Robin Wattle', password: 'wattle20261', isAdmin: false, proof: { password: 'right' } }))
      .rejects.toMatchObject({ status: 400, message: OBVIOUS.name });
    const made = await api.createUser({ username: 'sam', displayName: 'Sam', password: 'seven-crates-of-limes', isAdmin: false, proof: { password: 'right' } });
    await expect(api.updateUser(made.id, { password: OBVIOUS_ONE, proof: { password: 'right' } })).rejects.toMatchObject(refusal);
    await expect(api.updateMe({ password: OBVIOUS_ONE, proof: { password: 'right' } })).rejects.toMatchObject(refusal);
    const { token } = await api.createInvite({ displayName: 'Robin Wattle', isAdmin: false, proof: { password: 'right' } });
    await api.logout();
    await expect(api.acceptInvite({ token, username: 'r.w', password: OBVIOUS_ONE })).rejects.toMatchObject(refusal);
    await expect(api.acceptInvite({ token, username: 'r.w', password: 'wattle20261' })).rejects.toMatchObject({ status: 400, message: OBVIOUS.name });
  });
});
