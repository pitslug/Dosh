import { describe, expect, it, vi } from 'vitest';
import { createHttpApi } from './http';
import { createFixtureApi, FIXTURE_VERSION } from './fixtures';

// The running version (SPEC 4.16) comes only from the server's read; the client bakes in none of its own.
describe('the version read', () => {
  it('is GET /api/version, outside any budget', async () => {
    const f = vi.fn(async (_input: RequestInfo | URL, _init?: RequestInit) => // eslint-disable-line @typescript-eslint/no-unused-vars
      new Response(JSON.stringify({ version: '1.2.3' }), { status: 200, headers: { 'Content-Type': 'application/json' } }));
    const answer = await createHttpApi({ fetch: f }).getVersion();
    expect(answer).toEqual({ version: '1.2.3' });
    expect(f.mock.calls.map(([url, init]) => [url, init?.method ?? 'GET'])).toEqual([['/api/version', 'GET']]);
  });

  it('answers the fixture version when signed in, with no update by default, and 401 when not, as the server does', async () => {
    expect(await createFixtureApi({ signedIn: true }).getVersion()).toEqual({ version: FIXTURE_VERSION, latest: null, releaseUrl: null, installKind: 'server', canInstall: false, canCheck: true, lastCheck: null });
    const onUnauthorised = vi.fn();
    await expect(createFixtureApi({ signedIn: false, onUnauthorised }).getVersion()).rejects.toMatchObject({ status: 401 });
    expect(onUnauthorised).toHaveBeenCalledOnce();
  });

  // SPEC 4.36: a fixture option gives a newer release, as a server's check or the Windows app's update.json would.
  it('answers the newer version the option gives, with a release page on a server and for a Windows release only', async () => {
    expect(await createFixtureApi({ signedIn: true, latestVersion: '10.0.0' }).getVersion()).toEqual({
      version: FIXTURE_VERSION, latest: '10.0.0', releaseUrl: 'https://github.com/fixture-owner/fixture-app/releases/tag/v10.0.0', installKind: 'server', canInstall: false, canCheck: true, lastCheck: null,
    });
    expect(await createFixtureApi({ signedIn: true, latestVersion: '10.0.0', installKind: 'windows' }).getVersion()).toEqual({
      version: FIXTURE_VERSION, latest: '10.0.0', releaseUrl: 'https://github.com/fixture-owner/fixture-app/releases/tag/v10.0.0', installKind: 'windows', canInstall: true, canCheck: true, lastCheck: null,
    });
    expect(await createFixtureApi({ signedIn: true, latestVersion: '10.0.0-test.4', installKind: 'windows' }).getVersion()).toEqual({
      version: FIXTURE_VERSION, latest: '10.0.0-test.4', releaseUrl: null, installKind: 'windows', canInstall: true, canCheck: true, lastCheck: null,
    });
  });

  // SPEC 4.36: canInstall is the server's, for an administrator on Windows with an update ready.
  it('says a member may not install, nor anyone with no update ready', async () => {
    expect((await createFixtureApi({ signedIn: true, viewer: 'member', latestVersion: '10.0.0', installKind: 'windows' }).getVersion()).canInstall).toBe(false);
    expect((await createFixtureApi({ signedIn: true, installKind: 'windows' }).getVersion()).canInstall).toBe(false);
  });
});

// Install (SPEC 4.36): POST /api/update/install, answered 202 with the version the tray installs, or 409 with a code and the server's words.
describe('installing an update', () => {
  it('is POST /api/update/install with the cross-site header, and resolves with the version the tray installs', async () => {
    const f = vi.fn(async (_input: RequestInfo | URL, _init?: RequestInit) => new Response('{"from":"1.0.0","version":"1.0.2"}', { status: 202 })); // eslint-disable-line @typescript-eslint/no-unused-vars
    await expect(createHttpApi({ fetch: f }).installUpdate()).resolves.toEqual({ from: '1.0.0', version: '1.0.2' });
    const [url, init] = f.mock.calls[0] ?? [];
    expect([url, init?.method]).toEqual(['/api/update/install', 'POST']);
    expect((init?.headers as Record<string, string>)['X-Requested-With']).toBe('fetch');
  });

  it('asks the server whether it answers at all, through /api/health, false on any failure', async () => {
    const up = vi.fn(async (_input: RequestInfo | URL, _init?: RequestInit) => new Response('{"status":"ok"}', { status: 200 })); // eslint-disable-line @typescript-eslint/no-unused-vars
    expect(await createHttpApi({ fetch: up }).serverAnswers()).toBe(true);
    expect(up.mock.calls[0]?.[0]).toBe('/api/health');
    const down = vi.fn(async () => { throw new TypeError('Failed to fetch'); });
    expect(await createHttpApi({ fetch: down }).serverAnswers()).toBe(false);
    const failing = vi.fn(async () => new Response('', { status: 502 }));
    expect(await createHttpApi({ fetch: failing }).serverAnswers()).toBe(false);
  });

  it('reads the running version while installing without sending the browser to sign in on a 401', async () => {
    const onUnauthorised = vi.fn();
    const f = vi.fn(async () => new Response('', { status: 401 }));
    await expect(createHttpApi({ fetch: f, onUnauthorised }).pollVersion()).rejects.toMatchObject({ status: 401 });
    expect(onUnauthorised).not.toHaveBeenCalled();
  });

  it('in the fixtures, answers as the server: Windows with an update ready, an administrator', async () => {
    await expect(createFixtureApi({ signedIn: true, latestVersion: '10.0.0', installKind: 'windows' }).installUpdate()).resolves.toEqual({ from: FIXTURE_VERSION, version: '10.0.0' });
  });

  it('in the fixtures, refuses with the server\'s status, code and words', async () => {
    await expect(createFixtureApi({ signedIn: true, latestVersion: '10.0.0' }).installUpdate())
      .rejects.toMatchObject({ status: 409, code: 'update_not_windows', message: 'Only the Windows app installs updates from here.' });
    await expect(createFixtureApi({ signedIn: true, installKind: 'windows' }).installUpdate())
      .rejects.toMatchObject({ status: 409, code: 'update_not_ready', message: 'No update is ready to install.' });
    await expect(createFixtureApi({ signedIn: true, viewer: 'member', latestVersion: '10.0.0', installKind: 'windows' }).installUpdate())
      .rejects.toMatchObject({ status: 403 });
  });

  it('in the fixtures, the server goes away after an install and comes back on the new version', async () => {
    const api = createFixtureApi({ signedIn: true, latestVersion: '10.0.0', installKind: 'windows' });
    expect(await api.serverAnswers()).toBe(true);
    await api.installUpdate();
    expect(await api.serverAnswers()).toBe(false);
    expect(await api.serverAnswers()).toBe(false);
    expect(await api.serverAnswers()).toBe(true);
    expect((await api.pollVersion()).version).toBe('10.0.0');
  });
});

// Check for updates (SPEC 4.36, owner 19 December 2026): POST /api/update/check, answered 202 with `since`, or 409 with a
// code and the server's words; the version read then carries `lastCheck` for an administrator.
describe('checking for updates', () => {
  it('is POST /api/update/check with the cross-site header, and resolves with the server\'s since', async () => {
    const f = vi.fn(async (_input: RequestInfo | URL, _init?: RequestInit) => new Response('{"since":"2026-12-19T01:02:03.456+00:00"}', { status: 202 })); // eslint-disable-line @typescript-eslint/no-unused-vars
    await expect(createHttpApi({ fetch: f }).checkForUpdates()).resolves.toEqual({ since: '2026-12-19T01:02:03.456+00:00' });
    const [url, init] = f.mock.calls[0] ?? [];
    expect([url, init?.method]).toEqual(['/api/update/check', 'POST']);
    expect((init?.headers as Record<string, string>)['X-Requested-With']).toBe('fetch');
  });

  it('in the fixtures, lets an administrator check and not a member, as the server does', async () => {
    expect((await createFixtureApi({ signedIn: true, viewer: 'member' }).getVersion()).canCheck).toBe(false);
    await expect(createFixtureApi({ signedIn: true, viewer: 'member' }).checkForUpdates()).rejects.toMatchObject({ status: 403 });
  });

  it('in the fixtures, refuses with the server\'s status, code and words when the copy does not check', async () => {
    const api = createFixtureApi({ signedIn: true, updateCheck: 'off' });
    expect((await api.getVersion()).canCheck).toBe(false);
    await expect(api.checkForUpdates()).rejects.toMatchObject({ status: 409, code: 'update_check_off', message: 'Dosh is set not to check for updates.' });
  });

  it('in the fixtures, a read after the next one carries the check, ended at or after since, and a found one names the newer version', async () => {
    const api = createFixtureApi({ signedIn: true, updateCheck: 'found', installKind: 'windows' });
    const { since } = await api.checkForUpdates();
    expect((await api.getVersion()).lastCheck).toBeNull();
    const view = await api.getVersion();
    expect(view.lastCheck?.outcome).toBe('found');
    expect(Date.parse(view.lastCheck?.at ?? '')).toBeGreaterThanOrEqual(Date.parse(since));
    expect(view.latest).toBe('10.0.0');
    expect(view.canInstall).toBe(true);
    expect((await createFixtureApi({ signedIn: true, viewer: 'member' }).getVersion()).lastCheck).toBeNull();
  });

  // Review, 19 December 2026: the tray's download, played in the fixtures as two later records.
  it('in the fixtures, a download says downloading first, then found or download failed', async () => {
    const found = createFixtureApi({ signedIn: true, updateCheck: 'downloading', installKind: 'windows' });
    await found.checkForUpdates();
    expect((await found.getVersion()).lastCheck).toBeNull();
    expect((await found.getVersion()).lastCheck?.outcome).toBe('downloading');
    const view = await found.getVersion();
    expect(view.lastCheck?.outcome).toBe('found');
    expect(view.latest).toBe('10.0.0');

    const failed = createFixtureApi({ signedIn: true, updateCheck: 'downloadFailed', installKind: 'windows' });
    await failed.checkForUpdates();
    await failed.getVersion();
    expect((await failed.getVersion()).lastCheck?.outcome).toBe('downloading');
    const after = await failed.getVersion();
    expect(after.lastCheck?.outcome).toBe('downloadFailed');
    expect(after.latest).toBeNull();
  });

  it('reads the version for a check with the signal it is given', async () => {
    const f = vi.fn(async (_input: RequestInfo | URL, _init?: RequestInit) => new Response('{"version":"1.2.3"}', { status: 200 })); // eslint-disable-line @typescript-eslint/no-unused-vars
    const controller = new AbortController();
    await createHttpApi({ fetch: f }).getVersion(controller.signal);
    expect(f.mock.calls[0]?.[1]?.signal).toBe(controller.signal);
  });
});
