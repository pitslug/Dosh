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

  it('answers the fixture version when signed in, and 401 when not, as the server does', async () => {
    expect(await createFixtureApi({ signedIn: true }).getVersion()).toEqual({ version: FIXTURE_VERSION });
    const onUnauthorised = vi.fn();
    await expect(createFixtureApi({ signedIn: false, onUnauthorised }).getVersion()).rejects.toMatchObject({ status: 401 });
    expect(onUnauthorised).toHaveBeenCalledOnce();
  });
});
