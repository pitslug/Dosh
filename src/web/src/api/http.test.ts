import { describe, expect, it, vi } from 'vitest';
import { createHttpApi, problemMessage, safeReturnUrl, signInUrl } from './http';
import { ApiError, isBudgetNotFound } from './api';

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
    const api = createHttpApi({ fetch: f }).forBudget('b1');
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

  it('sends the button icon as the raw body, not as JSON, and removes it with DELETE', async () => {
    const f = fakeFetch(200, { iconUrl: '/api/auth/oidc/icon?v=abc' });
    const api = createHttpApi({ fetch: f });
    const file = new Blob(['<svg/>'], { type: 'image/svg+xml' });
    await api.uploadSignInIcon(file);
    await api.removeSignInIcon();
    const [upload, remove] = f.mock.calls;
    expect(upload?.[0]).toBe('/api/auth/settings/icon');
    expect(upload?.[1]?.method).toBe('PUT');
    expect(upload?.[1]?.body).toBe(file);
    expect(headersOf(upload?.[1])['Content-Type']).toBe('application/octet-stream');
    expect(headersOf(upload?.[1])['X-Requested-With']).toBe('fetch');
    expect(remove?.[0]).toBe('/api/auth/settings/icon');
    expect(remove?.[1]?.method).toBe('DELETE');
    expect(remove?.[1]?.body).toBeUndefined();
  });

  it('sends a bank file import as multipart: the file, the columns as JSON only when given, the plan and the choice', async () => {
    const f = fakeFetch(200, {});
    const api = createHttpApi({ fetch: f }).forBudget('b1');
    const file = new Blob(['07/12/2026,-4.00,TEA'], { type: 'text/csv' });
    const columns = { hasHeadings: false, date: 0, amount: 1, out: null, in: null, description: 2, note: null, dateOrder: 'dayMonthYear' as const, reverseAmounts: false, width: 3 };
    await api.previewFileImport('a 1', { file });
    await api.importFile('a1', { file, columns, planHash: 'h', restoreDeleted: true });
    const [preview, write] = f.mock.calls;
    expect(preview?.[0]).toBe('/api/budgets/b1/accounts/a%201/file-import/preview');
    expect(write?.[0]).toBe('/api/budgets/b1/accounts/a1/file-import');
    for (const call of [preview, write]) {
      expect(call?.[1]?.method).toBe('POST');
      // The browser writes the multipart content type with its boundary.
      expect(headersOf(call?.[1])['Content-Type']).toBeUndefined();
      expect(headersOf(call?.[1])['X-Requested-With']).toBe('fetch');
    }
    const first = preview?.[1]?.body as FormData, second = write?.[1]?.body as FormData;
    expect([...first.keys()]).toEqual(['file']);
    expect([...second.keys()]).toEqual(['file', 'columns', 'planHash', 'restoreDeleted']);
    expect(JSON.parse(String(second.get('columns')))).toEqual(columns);
    expect(second.get('planHash')).toBe('h');
    expect(second.get('restoreDeleted')).toBe('true');
  });

  it('sends the payee management requests under the budget’s own prefix, with the category choice as a word', async () => {
    const f = fakeFetch(200, {});
    const api = createHttpApi({ fetch: f }).forBudget('b1');
    await api.listAllPayees();
    await api.updatePayee('p 1', { categoryChoice: 'lastUsed' });
    await api.mergePayee('p1', 'p2');
    f.mockResolvedValueOnce(new Response(null, { status: 204 }));
    await api.deletePayee('p1');
    await api.removePayeeName('p1', 'n1');
    await api.addPayeeRule('p1', 'contains', 'INVENTED MART');
    await api.updatePayeeRule('r 1', { kind: 'equals' });
    f.mockResolvedValueOnce(new Response(null, { status: 204 }));
    await api.deletePayeeRule('r1');
    const sent = f.mock.calls.map(([url, init]) => [url, init?.method ?? 'GET', init?.body]);
    expect(sent).toEqual([
      ['/api/budgets/b1/payees/all', 'GET', undefined],
      ['/api/budgets/b1/payees/p%201', 'PATCH', '{"categoryChoice":"lastUsed"}'],
      ['/api/budgets/b1/payees/p1/merge', 'POST', '{"intoId":"p2"}'],
      ['/api/budgets/b1/payees/p1', 'DELETE', undefined],
      ['/api/budgets/b1/payees/p1/names/n1', 'DELETE', undefined],
      ['/api/budgets/b1/payees/p1/rules', 'POST', '{"kind":"contains","text":"INVENTED MART"}'],
      ['/api/budgets/b1/payee-rules/r%201', 'PATCH', '{"kind":"equals"}'],
      ['/api/budgets/b1/payee-rules/r1', 'DELETE', undefined],
    ]);
  });

  it('passes an import Apply’s abort signal to the request', async () => {
    const f = fakeFetch(200, {});
    const stop = new AbortController();
    await createHttpApi({ fetch: f }).forBudget('b1').ynabApply({ token: 't', planId: 'p', planHash: 'h' }, stop.signal);
    expect(f.mock.calls[0]?.[1]?.signal).toBe(stop.signal);
  });

  it('uses same-origin credentials and the /api prefix', async () => {
    const f = fakeFetch(200, { appName: 'X' });
    await createHttpApi({ fetch: f }).getAuthConfig();
    expect(f.mock.calls[0]?.[0]).toBe('/api/auth/config');
    expect(f.mock.calls[0]?.[1]?.credentials).toBe('same-origin');
  });

  it('builds query strings for the budget and register, under the budget’s own prefix', async () => {
    const f = fakeFetch(200, {});
    const api = createHttpApi({ fetch: f }).forBudget('b1');
    await api.getBudget('2026-12', 'month', 'plan');
    await api.getRegister('acc 1', { from: '2026-12-01', includeReconciled: false });
    expect(f.mock.calls[0]?.[0]).toBe('/api/budgets/b1/budget/2026-12?scale=month&mode=plan');
    expect(f.mock.calls[1]?.[0]).toBe('/api/budgets/b1/accounts/acc%201/transactions?from=2026-12-01&includeReconciled=false');
  });

  it('a register read can be stopped', async () => {
    const f = fakeFetch(200, {});
    const stop = new AbortController();
    await createHttpApi({ fetch: f }).forBudget('b1').getRegister('a', {}, stop.signal);
    expect(f.mock.calls[0]?.[1]?.signal).toBe(stop.signal);
  });

  it('turns a 401 into a redirect to sign in', async () => {
    const onUnauthorised = vi.fn();
    const api = createHttpApi({ fetch: fakeFetch(401), onUnauthorised });
    await expect(api.forBudget('b1').listAccounts()).rejects.toBeInstanceOf(ApiError);
    expect(onUnauthorised).toHaveBeenCalledOnce();
  });

  it('does not redirect when a sign-in attempt is refused, and passes on the detail', async () => {
    const onUnauthorised = vi.fn();
    const api = createHttpApi({ fetch: fakeFetch(401, { detail: 'That username and password do not match.' }), onUnauthorised });
    await expect(api.login({ username: 'a', password: 'b' })).rejects.toThrow('That username and password do not match.');
    expect(onUnauthorised).not.toHaveBeenCalled();
  });

  it('reports the problem detail of a failed request', async () => {
    const api = createHttpApi({ fetch: fakeFetch(400, { title: 'Bad', detail: 'Choose a category first.' }) }).forBudget('b1');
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

  it('posts a move to the month named, with both sides and the amount, and the page\'s scale and mode', async () => {
    const f = fakeFetch(200, {});
    const api = createHttpApi({ fetch: f }).forBudget('b1');
    await api.moveMoney('2026-11', { fromCategoryId: null, toCategoryId: 'c2', amountCents: 9547 }, 'week', 'plan');
    expect(f.mock.calls[0]?.[0]).toBe('/api/budgets/b1/budget/2026-11/moves?scale=week&mode=plan');
    expect(f.mock.calls[0]?.[1]?.method).toBe('POST');
    expect(f.mock.calls[0]?.[1]?.body).toBe(JSON.stringify({ fromCategoryId: null, toCategoryId: 'c2', amountCents: 9547 }));
  });

  it('passes scale and mode when allocating and funding, so the returned month matches the page', async () => {
    const f = fakeFetch(200, {});
    const api = createHttpApi({ fetch: f }).forBudget('b1');
    await api.setAllocation('2026-12', 'c1', 500, 'week', 'plan');
    await api.fundUnderfunded('2026-12', undefined, 'month', 'now');
    await api.categoryTransactions('c1', 5);
    expect(f.mock.calls[0]?.[0]).toBe('/api/budgets/b1/budget/2026-12/categories/c1?scale=week&mode=plan');
    expect(f.mock.calls[0]?.[1]?.body).toBe(JSON.stringify({ allocatedCents: 500 }));
    expect(f.mock.calls[1]?.[0]).toBe('/api/budgets/b1/budget/2026-12/fund-underfunded?scale=month&mode=now');
    expect(f.mock.calls[2]?.[0]).toBe('/api/budgets/b1/categories/c1/transactions?limit=5');
  });

  it('sends fromCategoryId only when funding from a category', async () => {
    const f = fakeFetch(200, {});
    const api = createHttpApi({ fetch: f }).forBudget('b1');
    await api.fundUnderfunded('2026-12', undefined, 'month', 'now', false, 'c9');
    await api.fundUnderfunded('2026-12', undefined, 'month', 'now', true);
    expect(f.mock.calls[0]?.[1]?.body).toBe(JSON.stringify({ fromCategoryId: 'c9' }));
    expect(f.mock.calls[1]?.[1]?.body).toBe(JSON.stringify({ belowZero: true }));
  });

  it('manages a budget’s AI assistant key under that budget, with the password in the body only', async () => {
    const f = fakeFetch(200, {});
    const api = createHttpApi({ fetch: f }).forBudget('b1');
    await api.getAssistant();
    await api.makeAssistantKey({ replaces: null, includePayees: false, proof: { password: 'p' } });
    await api.setAssistantPayees({ keyId: 'k1', includePayees: true, proof: { password: 'p' } });
    f.mockResolvedValueOnce(new Response(null, { status: 204 }));
    await api.turnOffAssistant();
    expect(f.mock.calls.map(([url, init]) => [init?.method, url, init?.body])).toEqual([
      ['GET', '/api/budgets/b1/assistant', undefined],
      ['POST', '/api/budgets/b1/assistant/key', '{"replaces":null,"includePayees":false,"currentPassword":"p"}'],
      ['PUT', '/api/budgets/b1/assistant/payees', '{"keyId":"k1","includePayees":true,"currentPassword":"p"}'],
      ['DELETE', '/api/budgets/b1/assistant', undefined],
    ]);
  });

  it('lets the AI assistant categorise and approve, and takes its marks off, under that budget (SPEC 4.42)', async () => {
    const f = fakeFetch(200, {});
    const api = createHttpApi({ fetch: f }).forBudget('b1');
    await api.setAssistantChanges({ keyId: 'k1', mayChange: true, proof: { password: 'p' } });
    await api.assistantChecked({ markIds: ['m1', 'm2'] });
    expect(f.mock.calls.map(([url, init]) => [init?.method, url, init?.body])).toEqual([
      ['PUT', '/api/budgets/b1/assistant/changes', '{"keyId":"k1","mayChange":true,"currentPassword":"p"}'],
      ['POST', '/api/budgets/b1/transactions/assistant-checked', '{"markIds":["m1","m2"]}'],
    ]);
  });

  it('reads what proof a 403 asks for, and nothing else', async () => {
    const asked = createHttpApi({ fetch: fakeFetch(403, { detail: 'Enter your current password to make this change.', freshSignIn: 'password' }) });
    await expect(asked.updateSignInSettings({ version: 0, passwordEnabled: false })).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    const odd = createHttpApi({ fetch: fakeFetch(403, { detail: 'No.', freshSignIn: 'something-else' }) });
    await expect(odd.unlinkOidc({})).rejects.toMatchObject({ status: 403, freshSignIn: null });
  });

  it('turns what a person typed to confirm it is them into currentPassword in the body and the code in a header, for any request (SPEC 4.45)', async () => {
    const f = fakeFetch(200, {});
    const api = createHttpApi({ fetch: f });
    await api.updateUser('u2', { isAdmin: true, proof: { code: '123456' } });
    await api.updateMe({ password: 'new-password-1', proof: { password: 'old', code: ' abcd\u2013efgh ' } });
    await api.updateUser('u2', { isAdmin: false });
    expect(f.mock.calls.map(([, init]) => [init?.body, headersOf(init)['X-Sign-In-Code']])).toEqual([
      ['{"isAdmin":true}', '123456'],
      // A header takes plain characters only: a dash a phone made long, and spaces, are ignored by the server anyway.
      ['{"password":"new-password-1","currentPassword":"old"}', 'abcdefgh'],
      ['{"isAdmin":false}', undefined],
    ]);
  });

  it('reads which boxes to keep open from a 429 for too many wrong codes, and nothing from any other refusal', async () => {
    const refused = (status: number) => createHttpApi({ fetch: fakeFetch(status, { detail: 'No.', code: 'second_factor_tries', freshSignIn: 'code' }) }).newBackupCodes({});
    await expect(refused(429)).rejects.toMatchObject({ status: 429, freshSignIn: 'code' });
    await expect(refused(409)).rejects.toMatchObject({ status: 409, freshSignIn: null });
  });

  it('reads each of the four words a 403 may ask for', async () => {
    for (const word of ['password', 'oidc', 'code', 'password_and_code']) {
      const api = createHttpApi({ fetch: fakeFetch(403, { detail: 'No.', freshSignIn: word }) });
      await expect(api.unlinkOidc({})).rejects.toMatchObject({ freshSignIn: word });
    }
  });

  it('asks for two-step sign-in at its own addresses, and signs in with the code in the body (SPEC 4.45)', async () => {
    const f = fakeFetch(200, {});
    const api = createHttpApi({ fetch: f });
    await api.login({ username: 'sam', password: 'pw', code: '123456' });
    await api.getSecondFactor();
    await api.startSecondFactor({ proof: { password: 'pw' } });
    await api.confirmSecondFactor('123456');
    await api.newBackupCodes({ proof: { password: 'pw', code: '234567' } });
    await api.turnOffSecondFactor({ proof: { password: 'pw', code: '345678' } });
    await api.turnOffSecondFactorFor('u 2', { proof: { code: '456789' } });
    expect(f.mock.calls.map(([url, init]) => [init?.method, url, init?.body, headersOf(init)['X-Sign-In-Code']])).toEqual([
      ['POST', '/api/auth/login', '{"username":"sam","password":"pw","code":"123456"}', undefined],
      ['GET', '/api/auth/me/second-factor', undefined, undefined],
      ['POST', '/api/auth/me/second-factor/start', '{"currentPassword":"pw"}', undefined],
      ['POST', '/api/auth/me/second-factor/confirm', '{"code":"123456"}', undefined],
      ['POST', '/api/auth/me/second-factor/backup-codes', '{"currentPassword":"pw"}', '234567'],
      ['POST', '/api/auth/me/second-factor/off', '{"currentPassword":"pw"}', '345678'],
      ['POST', '/api/users/u%202/second-factor/off', '{}', '456789'],
    ]);
  });

  it('starts connecting single sign-on with a POST, never putting a password in the address', async () => {
    const f = fakeFetch(200, { url: 'https://id.example.test/authorize' });
    const api = createHttpApi({ fetch: f });
    await api.startOidcLink({ proof: { password: 'p' }, returnUrl: '/budget?settings=me' });
    expect(f.mock.calls[0]?.[0]).toBe('/api/auth/oidc/link/start');
    expect(f.mock.calls[0]?.[1]?.method).toBe('POST');
    expect(api.oidcReauthUrl('/budget?settings=signin')).toBe('/api/auth/oidc/reauth/start?returnUrl=%2Fbudget%3Fsettings%3Dsignin');
  });

  it('sends an invite token only in a POST body, and a dead link never sends the browser to sign in', async () => {
    const f = fakeFetch(200, { displayName: 'Sam' });
    const onUnauthorised = vi.fn();
    const api = createHttpApi({ fetch: f, onUnauthorised });
    await api.lookupInvite('tok_123');
    await api.acceptInvite({ token: 'tok_123', username: 'sam', password: 'pw' });
    await api.startInviteOidc({ token: 'tok_123', username: 'sam' });
    expect(f.mock.calls.map((c) => [c[0], c[1]?.method])).toEqual([
      ['/api/auth/invites/lookup', 'POST'], ['/api/auth/invites/accept', 'POST'], ['/api/auth/invites/oidc/start', 'POST'],
    ]);
    for (const c of f.mock.calls) {
      expect(String(c[0])).not.toContain('tok_123');
      expect(String(c[1]?.body)).toContain('"token":"tok_123"');
    }
    const refused = createHttpApi({ fetch: fakeFetch(401), onUnauthorised });
    await expect(refused.lookupInvite('x')).rejects.toMatchObject({ status: 401 });
    expect(onUnauthorised).not.toHaveBeenCalled();
  });

  it('lets the caller handle a 401 from sign-out (the session had already ended) instead of sending the browser to sign in', async () => {
    const onUnauthorised = vi.fn();
    const api = createHttpApi({ fetch: fakeFetch(401), onUnauthorised });
    await expect(api.logout()).rejects.toMatchObject({ status: 401 });
    await expect(api.logoutEverywhere()).rejects.toMatchObject({ status: 401 });
    expect(onUnauthorised).not.toHaveBeenCalled();
  });

  it('signs out everywhere with one POST to /auth/logout/everywhere (SPEC 4.1d)', async () => {
    const f = fakeFetch(204);
    await createHttpApi({ fetch: f }).logoutEverywhere();
    expect(f.mock.calls.map((c) => `${c[1]?.method} ${String(c[0])}`)).toEqual(['POST /api/auth/logout/everywhere']);
  });

  it('calls the invite and own-account endpoints the spec names', async () => {
    const f = fakeFetch(200, {});
    const api = createHttpApi({ fetch: f });
    await api.updateMe({ displayName: 'A' });
    await api.listInvites();
    await api.createInvite({ displayName: 'Sam', isAdmin: false });
    await api.renewInvite('i/1', {});
    f.mockResolvedValueOnce(new Response(null, { status: 204 }));
    await api.cancelInvite('i1');
    expect(f.mock.calls.map((c) => `${c[1]?.method} ${String(c[0])}`)).toEqual([
      'PATCH /api/auth/me', 'GET /api/users/invites', 'POST /api/users/invites', 'POST /api/users/invites/i%2F1/renew', 'DELETE /api/users/invites/i1',
    ]);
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
  // A browser drops a tab or a line break from an address, which would make /<tab>/evil.example another site's (ReturnUrl.cs).
  it('refuses every control character, wherever it is, as the server does', () => {
    const controls = [...Array(0x20).keys(), ...Array.from({ length: 0x21 }, (_, i) => 0x7f + i)];
    for (const code of controls) {
      expect(safeReturnUrl(`/${String.fromCharCode(code)}/evil.example`), `at the start, ${code}`).toBe('/budget');
      expect(safeReturnUrl(`/b/1/accounts${String.fromCharCode(code)}`), `at the end, ${code}`).toBe('/budget');
    }
    expect(safeReturnUrl(new URLSearchParams('returnUrl=/%09/evil.example').get('returnUrl'))).toBe('/budget');
  });
  it('keeps the characters beside them', () => {
    for (const code of [0x20, 0x7e, 0xa0, 0xe9]) {
      const path = `/b/1/${String.fromCharCode(code)}`;
      expect(safeReturnUrl(path)).toBe(path);
    }
  });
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

  it('puts every budget-data request under /api/budgets/{id}, and the instance requests at the top level', async () => {
    const f = fakeFetch(200, []);
    const api = createHttpApi({ fetch: f });
    await api.forBudget('b 2').listAccounts();
    await api.forBudget('b1').updateSettings({ weekCountWeekday: 'monday' });
    await api.forBudget('b1').ingest('a1', { source: 'test', transactions: [] });
    await api.listBudgets();
    await api.createBudget('Test');
    await api.renameBudget('b1', 'Renamed');
    f.mockResolvedValueOnce(new Response(null, { status: 204 }));
    await api.deleteBudget('b1', { confirmName: 'Renamed', proof: { password: 'pw' } });
    await api.setUserBudgets('u1', { budgets: [{ budgetId: 'b1', access: 'view' }] });
    expect(f.mock.calls.map((c) => [c[0], c[1]?.method])).toEqual([
      ['/api/budgets/b%202/accounts', 'GET'], ['/api/budgets/b1/settings', 'PUT'], ['/api/budgets/b1/ingest/accounts/a1/transactions', 'POST'],
      ['/api/budgets', 'GET'], ['/api/budgets', 'POST'], ['/api/budgets/b1', 'PATCH'], ['/api/budgets/b1', 'DELETE'], ['/api/users/u1/budgets', 'PUT'],
    ]);
    // The confirming name and the password travel in the body, never the address.
    expect(f.mock.calls[6]?.[1]?.body).toBe(JSON.stringify({ confirmName: 'Renamed', currentPassword: 'pw' }));
    // Each budget with its access (SPEC 4.39), as given.
    expect(f.mock.calls[7]?.[1]?.body).toBe(JSON.stringify({ budgets: [{ budgetId: 'b1', access: 'view' }] }));
    expect(api.forBudget('b1')).toBe(api.forBudget('b1'));
  });

  it('reports a budget_view_only 403 with the budget and the server’s words, on any budget route, a preview included; no other 403 does', async () => {
    const onBudgetViewOnly = vi.fn();
    const body = { title: 'View only', detail: 'You can only view this budget.', code: 'budget_view_only' };
    const api = createHttpApi({ fetch: () => Promise.resolve(new Response(JSON.stringify(body), { status: 403 })), onBudgetViewOnly });
    await expect(api.forBudget('b1').updateTransaction('t1', { memo: 'x' })).rejects.toMatchObject({ status: 403, code: 'budget_view_only', message: body.detail });
    await expect(api.forBudget('b1').previewSchedule({} as never)).rejects.toMatchObject({ status: 403 });
    expect(onBudgetViewOnly.mock.calls).toEqual([['b1', body.detail], ['b1', body.detail]]);
    const other = createHttpApi({ fetch: fakeFetch(403, { title: 'Not allowed', detail: 'Only an administrator can do that.' }), onBudgetViewOnly });
    await expect(other.forBudget('b1').listBankConnections()).rejects.toMatchObject({ status: 403 });
    expect(onBudgetViewOnly).toHaveBeenCalledTimes(2);
  });

  it('reports a budget_not_found 404 as that budget gone, with its code on the error', async () => {
    const onBudgetNotFound = vi.fn();
    const body = { title: 'Budget not found', detail: 'There is no such budget, or you do not have access to it.', code: 'budget_not_found' };
    const api = createHttpApi({ fetch: fakeFetch(404, body), onBudgetNotFound });
    const refused = api.forBudget('gone').listAccounts();
    await expect(refused).rejects.toMatchObject({ status: 404, code: 'budget_not_found', message: body.detail });
    await refused.catch((e: unknown) => expect(isBudgetNotFound(e)).toBe(true));
    expect(onBudgetNotFound).toHaveBeenCalledExactlyOnceWith('gone');
  });

  it('treats any other 404 as an ordinary missing row: the budget is not reported gone', async () => {
    const onBudgetNotFound = vi.fn();
    const api = createHttpApi({ fetch: fakeFetch(404, { title: 'Not found', detail: 'There is no such account.' }), onBudgetNotFound });
    await expect(api.forBudget('b1').updateAccount('missing', { name: 'x' })).rejects.toMatchObject({ status: 404, code: null });
    await expect(api.forBudget('b1').deleteTransaction('missing')).rejects.toMatchObject({ status: 404 });
    // An instance endpoint carrying the same code is not a budget route either.
    const instance = createHttpApi({ fetch: fakeFetch(404, { code: 'budget_not_found' }), onBudgetNotFound });
    await expect(instance.renameBudget('b1', 'x')).rejects.toMatchObject({ status: 404 });
    expect(onBudgetNotFound).not.toHaveBeenCalled();
  });

  it('sends the import token only in a POST body to the three import routes of the budget, never in the address', async () => {
    const f = fakeFetch(200, []);
    const api = createHttpApi({ fetch: f }).forBudget('b1');
    const token = 'fake-token-in-a-body';
    await api.ynabPlans(token);
    await api.ynabPreview({ token, planId: 'p1' });
    await api.ynabApply({ token, planId: 'p1', planHash: 'h1', replaceAllocations: true });
    expect(f.mock.calls.map((c) => [c[0], c[1]?.method])).toEqual([
      ['/api/budgets/b1/import/ynab/plans', 'POST'], ['/api/budgets/b1/import/ynab/preview', 'POST'], ['/api/budgets/b1/import/ynab/apply', 'POST'],
    ]);
    for (const call of f.mock.calls) expect(String(call[0])).not.toContain(token);
    expect(JSON.parse(String(f.mock.calls[0]?.[1]?.body))).toEqual({ token });
    expect(JSON.parse(String(f.mock.calls[2]?.[1]?.body))).toEqual({ token, planId: 'p1', planHash: 'h1', replaceAllocations: true });
  });

  it('keeps the problem body on a refusal, so a plan-changed answer carries its new report to the screen', async () => {
    const report = { planHash: 'h2' };
    const api = createHttpApi({ fetch: fakeFetch(409, { title: 'Not allowed', detail: 'It changed.', code: 'plan-changed', report }) }).forBudget('b1');
    const refused = await api.ynabApply({ token: 'fake-token', planId: 'p1', planHash: 'h1' }).catch((e: unknown) => e);
    expect(refused).toBeInstanceOf(ApiError);
    expect(refused).toMatchObject({ status: 409, code: 'plan-changed', message: 'It changed.' });
    expect((refused as ApiError).problem?.report).toEqual(report);
  });
});

describe('the phone app\'s options (SPEC 4.41)', () => {
  const seen = (options: Parameters<typeof createHttpApi>[0]) => {
    const calls: { url: string; credentials?: RequestCredentials }[] = [];
    const api = createHttpApi({ ...options, fetch: (url, init) => { calls.push({ url: String(url), credentials: init?.credentials }); return Promise.resolve(new Response('{}', { status: 200 })); } });
    return { api, calls };
  };

  it('sends every call to the address given, with the cookie', async () => {
    const { api, calls } = seen({ baseUrl: 'https://a.example/money', credentials: 'include' });
    await api.getAuthConfig();
    await api.forBudget('b1').listAccounts();
    await api.appSession({ code: 'c', verifier: 'v' });
    expect(calls).toEqual(['/auth/config', '/budgets/b1/accounts', '/auth/app/session'].map((p) => ({ url: `https://a.example/money/api${p}`, credentials: 'include' })));
  });

  it('leaves the website asking its own address, as before', async () => {
    const { api, calls } = seen({});
    await api.getAuthConfig();
    expect(calls).toEqual([{ url: '/api/auth/config', credentials: 'same-origin' }]);
  });
});
