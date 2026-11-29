import { describe, expect, it, vi } from 'vitest';
import { createHttpApi, problemMessage, safeReturnUrl, signInUrl } from './http';
import { ApiError } from './api';

function fakeFetch(status: number, body?: unknown) {
  // The parameters are declared so the mock's calls are typed.
  // eslint-disable-next-line @typescript-eslint/no-unused-vars
  return vi.fn(async (_input: RequestInfo | URL, _init?: RequestInit) =>
    new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }));
}
const headersOf = (init: RequestInit | undefined) => (init?.headers ?? {}) as Record<string, string>;

describe('http api client', () => {
  it('sends X-Requested-With: fetch on every non-GET request, and not on GET', async () => {
    const f = fakeFetch(200, []);
    const api = createHttpApi({ fetch: f });
    await api.listAccounts();
    await api.bulkTransactions({ ids: ['a'], action: 'clear' });
    await api.setAllocation('2026-12', 'groceries', 100);
    await api.updateTransaction('t1', { state: 'cleared' });
    f.mockResolvedValueOnce(new Response(null, { status: 204 }));
    await api.deleteTransaction('t1');
    const calls = f.mock.calls;
    expect(headersOf(calls[0]?.[1])['X-Requested-With']).toBeUndefined();
    for (const call of calls.slice(1)) expect(headersOf(call[1])['X-Requested-With']).toBe('fetch');
  });

  it('uses same-origin credentials and the /api prefix', async () => {
    const f = fakeFetch(200, { appName: 'X' });
    await createHttpApi({ fetch: f }).getAuthConfig();
    expect(f.mock.calls[0]?.[0]).toBe('/api/auth/config');
    expect(f.mock.calls[0]?.[1]?.credentials).toBe('same-origin');
  });

  it('builds query strings for the budget and register', async () => {
    const f = fakeFetch(200, {});
    const api = createHttpApi({ fetch: f });
    await api.getBudget('2026-12', 'week', 'plan');
    await api.getRegister('acc 1', { from: '2026-12-01', includeReconciled: false });
    expect(f.mock.calls[0]?.[0]).toBe('/api/budget/2026-12?scale=week&mode=plan');
    expect(f.mock.calls[1]?.[0]).toBe('/api/accounts/acc%201/transactions?from=2026-12-01&includeReconciled=false');
  });

  it('turns a 401 into a redirect to sign in', async () => {
    const onUnauthorised = vi.fn();
    const api = createHttpApi({ fetch: fakeFetch(401), onUnauthorised });
    await expect(api.listAccounts()).rejects.toBeInstanceOf(ApiError);
    expect(onUnauthorised).toHaveBeenCalledOnce();
  });

  it('does not redirect when a sign-in attempt is refused, and passes on the detail', async () => {
    const onUnauthorised = vi.fn();
    const api = createHttpApi({ fetch: fakeFetch(401, { detail: 'That username and password do not match.' }), onUnauthorised });
    await expect(api.login({ username: 'a', password: 'b' })).rejects.toThrow('That username and password do not match.');
    expect(onUnauthorised).not.toHaveBeenCalled();
  });

  it('reports the problem detail of a failed request', async () => {
    const api = createHttpApi({ fetch: fakeFetch(400, { title: 'Bad', detail: 'Choose a category first.' }) });
    await expect(api.updateTransaction('t', { state: 'cleared' })).rejects.toMatchObject({ status: 400, message: 'Choose a category first.' });
  });

  it('gives the OIDC start URL with an encoded return path', () => {
    expect(createHttpApi({ fetch: fakeFetch(200) }).oidcStartUrl('/accounts/a?x=1')).toBe('/api/auth/oidc/start?returnUrl=%2Faccounts%2Fa%3Fx%3D1');
  });

  it('does not redirect when the session check on load finds no session', async () => {
    const onUnauthorised = vi.fn();
    const api = createHttpApi({ fetch: fakeFetch(401), onUnauthorised });
    await expect(api.getMe()).rejects.toMatchObject({ status: 401 });
    expect(onUnauthorised).not.toHaveBeenCalled();
  });

  it('passes scale and mode when allocating and funding, so the returned month matches the page', async () => {
    const f = fakeFetch(200, {});
    const api = createHttpApi({ fetch: f });
    await api.setAllocation('2026-12', 'c1', 500, 'week', 'plan');
    await api.fundUnderfunded('2026-12', undefined, 'month', 'now');
    await api.categoryTransactions('c1', 5);
    expect(f.mock.calls[0]?.[0]).toBe('/api/budget/2026-12/categories/c1?scale=week&mode=plan');
    expect(f.mock.calls[0]?.[1]?.body).toBe(JSON.stringify({ allocatedCents: 500 }));
    expect(f.mock.calls[1]?.[0]).toBe('/api/budget/2026-12/fund-underfunded?scale=month&mode=now');
    expect(f.mock.calls[2]?.[0]).toBe('/api/categories/c1/transactions?limit=5');
  });

  it('reads what proof a 403 asks for, and nothing else', async () => {
    const asked = createHttpApi({ fetch: fakeFetch(403, { detail: 'Enter your current password to make this change.', freshSignIn: 'password' }) });
    await expect(asked.updateSignInSettings({ passwordEnabled: false })).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    const odd = createHttpApi({ fetch: fakeFetch(403, { detail: 'No.', freshSignIn: 'something-else' }) });
    await expect(odd.unlinkOidc({})).rejects.toMatchObject({ status: 403, freshSignIn: null });
  });

  it('starts connecting single sign-on with a POST, never putting a password in the address', async () => {
    const f = fakeFetch(200, { url: 'https://id.example.test/authorize' });
    const api = createHttpApi({ fetch: f });
    await api.startOidcLink({ currentPassword: 'p', returnUrl: '/budget?settings=me' });
    expect(f.mock.calls[0]?.[0]).toBe('/api/auth/oidc/link/start');
    expect(f.mock.calls[0]?.[1]?.method).toBe('POST');
    expect(api.oidcReauthUrl('/budget?settings=signin')).toBe('/api/auth/oidc/reauth/start?returnUrl=%2Fbudget%3Fsettings%3Dsignin');
  });

  it('says try again shortly on a 429 with no detail', async () => {
    const api = createHttpApi({ fetch: fakeFetch(429) });
    await expect(api.login({ username: 'a', password: 'b' })).rejects.toMatchObject({ status: 429, message: 'Too many requests. Try again shortly.' });
  });
});

describe('problemMessage', () => {
  it('prefers the detail, then the title', () => {
    expect(problemMessage(409, { title: 'T', detail: 'D' })).toBe('D');
    expect(problemMessage(409, { title: 'T' })).toBe('T');
    expect(problemMessage(500, null)).toBe('The server answered 500.');
  });
});

describe('safeReturnUrl', () => {
  it('keeps a path on this site', () => expect(safeReturnUrl('/accounts/everyday')).toBe('/accounts/everyday'));
  it('refuses other sites and odd forms', () => {
    for (const bad of [null, '', 'https://elsewhere.example', '//elsewhere.example', '/\\elsewhere.example', 'budget']) {
      expect(safeReturnUrl(bad), String(bad)).toBe('/budget');
    }
  });
});

describe('signInUrl', () => {
  it('remembers where the user was', () => {
    expect(signInUrl({ pathname: '/accounts/everyday', search: '' })).toBe('/login?returnUrl=%2Faccounts%2Feveryday');
  });
  it('does not add a return path for the home page or the sign-in page itself', () => {
    expect(signInUrl({ pathname: '/', search: '' })).toBe('/login');
    expect(signInUrl({ pathname: '/login', search: '?error=oidc_failed' })).toBe('/login?error=oidc_failed');
  });
});
