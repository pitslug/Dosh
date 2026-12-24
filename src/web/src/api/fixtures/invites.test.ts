import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_EXPIRED_INVITE_TOKEN, FIXTURE_INVITE_TOKEN } from '.';

const admin = () => createFixtureApi({ signedIn: true, viewer: 'admin' });
const DEAD = { status: 404, message: 'This invite link is not valid. Ask for a new one.' };

describe('fixture invites', () => {
  it('lists the invited people, newest first, with the server saying which have expired', async () => {
    const list = await admin().listInvites();
    expect(list.map((i) => [i.displayName, i.isExpired, i.creatorLapsed])).toEqual([['Sam', false, false], ['Casey', true, false]]);
  });

  it('asks for a fresh sign-in before creating an invite, then gives the token once', async () => {
    const api = admin();
    await expect(api.createInvite({ displayName: 'Robin', isAdmin: false })).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    await expect(api.createInvite({ displayName: 'Robin', isAdmin: false, proof: { password: 'wrong' } })).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    const made = await api.createInvite({ displayName: 'Robin', isAdmin: true, proof: { password: 'right' } });
    expect(made.token).toMatch(/^[A-Za-z0-9_-]{20,}$/);
    expect(made.invite).toMatchObject({ displayName: 'Robin', isAdmin: true, isExpired: false });
    expect(JSON.stringify(await api.listInvites())).not.toContain(made.token);
    await expect(api.lookupInvite(made.token)).resolves.toMatchObject({ displayName: 'Robin', suggestedUsername: 'robin' });
  });

  it('asks for a fresh sign-in before renewing, and the old token stops working', async () => {
    const api = admin();
    const sam = (await api.listInvites())[0];
    if (!sam) throw new Error('no seeded invite');
    await expect(api.renewInvite(sam.id, {})).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    const renewed = await api.renewInvite(sam.id, { proof: { password: 'right' } });
    expect(renewed.token).not.toBe(FIXTURE_INVITE_TOKEN);
    await expect(api.lookupInvite(FIXTURE_INVITE_TOKEN)).rejects.toMatchObject(DEAD);
    await expect(api.lookupInvite(renewed.token)).resolves.toMatchObject({ displayName: 'Sam' });
  });

  it('renews an expired invite but never accepts one', async () => {
    const api = admin();
    const casey = (await api.listInvites()).find((i) => i.isExpired);
    if (!casey) throw new Error('no expired invite');
    await expect(api.lookupInvite(FIXTURE_EXPIRED_INVITE_TOKEN)).rejects.toMatchObject(DEAD);
    const renewed = await api.renewInvite(casey.id, { proof: { password: 'right' } });
    expect(renewed.invite.isExpired).toBe(false);
  });

  it('cancels without a fresh sign-in, and the link is then dead with the same message as any other', async () => {
    const api = admin();
    const sam = (await api.listInvites())[0];
    if (!sam) throw new Error('no seeded invite');
    await api.cancelInvite(sam.id);
    await expect(api.lookupInvite(FIXTURE_INVITE_TOKEN)).rejects.toMatchObject(DEAD);
    await expect(api.lookupInvite('never-issued')).rejects.toMatchObject(DEAD);
  });

  it('refuses to accept in a signed-in browser', async () => {
    const api = admin();
    await expect(api.acceptInvite({ token: FIXTURE_INVITE_TOKEN, username: 'sam', password: 'long-enough-1' })).rejects.toMatchObject({ status: 409 });
    await expect(api.startInviteOidc({ token: FIXTURE_INVITE_TOKEN, username: 'sam' })).rejects.toMatchObject({ status: 409 });
  });

  it('accepts once, signs the new person in, and leaves a taken username’s invite usable', async () => {
    const api = createFixtureApi({ signedIn: false, viewer: 'admin' });
    await expect(api.acceptInvite({ token: FIXTURE_INVITE_TOKEN, username: 'alex', password: 'long-enough-1' })).rejects.toMatchObject({ status: 409 });
    await api.acceptInvite({ token: FIXTURE_INVITE_TOKEN, username: 'sam', displayName: 'Samira', password: 'long-enough-1' });
    expect(await api.getMe()).toMatchObject({ username: 'sam', displayName: 'Samira', isAdmin: false, hasPassword: true });
    await api.logout();
    await expect(api.acceptInvite({ token: FIXTURE_INVITE_TOKEN, username: 'sam2', password: 'long-enough-1' })).rejects.toMatchObject(DEAD);
  });

  it('starts a single-sign-on join and returns an address to go to', async () => {
    const api = createFixtureApi({ signedIn: false, viewer: 'admin' });
    await expect(api.startInviteOidc({ token: FIXTURE_INVITE_TOKEN, username: 'sam' })).resolves.toEqual({ url: '/budget' });
  });
});

describe('fixture own account', () => {
  it('changes your name without a fresh sign-in, and your password only with one, all or nothing', async () => {
    const api = admin();
    await expect(api.updateMe({ displayName: 'Alexis' })).resolves.toMatchObject({ displayName: 'Alexis' });
    await expect(api.updateMe({ displayName: 'Lex', password: 'new-password-1' })).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    expect((await api.getMe()).displayName).toBe('Alexis');
    await expect(api.updateMe({ password: 'new-password-1', proof: { password: 'right' } })).resolves.toMatchObject({ hasPassword: true });
  });

  it('shows the time of each person’s latest sign-in', async () => {
    const users = await admin().listUsers();
    expect(users.find((u) => u.username === 'alex')?.lastSignedInAt).toBeTruthy();
    expect(users.some((u) => u.lastSignedInAt === null)).toBe(false);
  });

  it('lets a member see only themselves', async () => {
    const api = createFixtureApi({ signedIn: true, viewer: 'member' });
    expect((await api.getMe()).isAdmin).toBe(false);
    await expect(api.listUsers()).rejects.toMatchObject({ status: 403 });
    await expect(api.listInvites()).rejects.toMatchObject({ status: 403 });
    // A member with no password confirms through single sign-on.
    await expect(api.updateMe({ password: 'new-password-1' })).rejects.toMatchObject({ status: 403, freshSignIn: 'oidc' });
  });
});
