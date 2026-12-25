import { ApiError, BUDGET_NOT_FOUND, BUDGET_VIEW_ONLY, type Api, type BudgetApi } from './api';
import type { FreshSignIn, ProblemDetails, SignInProof } from './types';

/** The sign-in route. The server sends refused single sign-on here as /login?error=<code> (SPEC 4.1). */
export const SIGN_IN_PATH = '/login';

/** Where an unauthenticated request sends the browser: the sign-in route, remembering where it was. */
export function signInUrl(current: { pathname: string; search: string }): string {
  const here = current.pathname + current.search;
  if (current.pathname === SIGN_IN_PATH) return SIGN_IN_PATH + current.search;
  return here === '/' ? SIGN_IN_PATH : `${SIGN_IN_PATH}?returnUrl=${encodeURIComponent(here)}`;
}

/**
 * Where to go after signing in. The same rule the server applies (SPEC 4.1, ReturnUrl.cs): one leading slash, never // or /\,
 * and no control character, because a browser drops tabs and line breaks from an address, which would make /<tab>/ into //.
 */
export function safeReturnUrl(value: string | null): string {
  if (!value || value[0] !== '/' || value[1] === '/' || value[1] === '\\' || hasControl(value)) return '/budget';
  return value;
}

/** Any character C#'s char.IsControl names. Judged by number: the phone app's engine cannot read a \p{Cc} pattern. */
function hasControl(text: string): boolean {
  for (let i = 0; i < text.length; i++) {
    const code = text.charCodeAt(i);
    if (code < 0x20 || (code >= 0x7f && code <= 0x9f)) return true;
  }
  return false;
}

export interface HttpOptions {
  fetch?: typeof fetch;
  /** The server's address, with no slash at its end; '' (the website) asks the page's own. The phone app gives one (SPEC 4.41). */
  baseUrl?: string;
  /** Whether the session cookie goes with a request: 'same-origin' unless the phone app, which has no page of its own, says 'include'. */
  credentials?: RequestCredentials;
  /** Called on a 401 from any endpoint except sign-in, first-run setup and the session check. */
  onUnauthorised?: () => void;
  /**
   * Called when a budget-data request answers 404 with `code: budget_not_found` (SPEC 4.10): that budget is gone or
   * no longer visible. Any other 404 is an ordinary missing row and does not call this.
   */
  onBudgetNotFound?: (budgetId: string) => void;
  /** Called when a budget-data request answers 403 with `code: budget_view_only` (SPEC 4.39), with the server's words. */
  onBudgetViewOnly?: (budgetId: string, words: string) => void;
}

type Method = 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE';

export const qs = (params: Record<string, string | number | boolean | undefined>): string => {
  const entries = Object.entries(params).filter((e): e is [string, string | number | boolean] => e[1] !== undefined);
  return entries.length ? '?' + new URLSearchParams(entries.map(([k, v]) => [k, String(v)])).toString() : '';
};
const enc = encodeURIComponent;

/** The message for a refused request: the problem details' `detail`, else its title, else a plain sentence by status. */
export function problemMessage(status: number, problem: ProblemDetails | null): string {
  if (problem?.detail) return problem.detail;
  if (problem?.title) return problem.title;
  if (status === 429) return 'Too many requests. Try again shortly.';
  if (status === 403) return 'Only an administrator can do that.';
  if (status === 404) return 'That could not be found. It may have been deleted.';
  return `The server answered ${status}.`;
}

/**
 * The multipart body of a bank file import (docs/SPEC.md 4.31): the `file` part, `columns` as JSON when given, and for the
 * import `planHash` and `restoreDeleted`. Built when the request is sent, never kept.
 */
export function fileImportForm(body: { file: Blob; columns?: unknown; planHash?: string; restoreDeleted?: boolean }): FormData {
  const form = new FormData();
  form.append('file', body.file);
  if (body.columns !== undefined) form.append('columns', JSON.stringify(body.columns));
  if (body.planHash !== undefined) form.append('planHash', body.planHash);
  if (body.restoreDeleted !== undefined) form.append('restoreDeleted', body.restoreDeleted ? 'true' : 'false');
  return form;
}

/** The words a refusal's `freshSignIn` may say (a 403, or a 429 for too many wrong codes: SPEC 4.1a and 4.45); any other is no request for proof. */
const FRESH_WORDS: readonly (FreshSignIn | undefined)[] = ['password', 'oidc', 'code', 'password_and_code'];

/**
 * A body's `proof` (`SignInProof`) as the server takes it: the password as `currentPassword` in the body, the code on its own
 * for the `X-Sign-In-Code` header. Done here for every request, so no call can forget it.
 */
function takeProof(body: unknown): { body: unknown; code: string } {
  if (typeof body !== 'object' || body === null || !('proof' in body)) return { body, code: '' };
  const { proof, ...rest } = body as { proof?: SignInProof };
  return {
    body: proof?.password ? { ...rest, currentPassword: proof.password } : rest,
    // `fetch` throws on a header with any but plain characters. No code has one, and the server ignores spaces and dashes.
    code: (proof?.code ?? '').replace(/[^\x21-\x7e]/g, ''),
  };
}

export function createHttpApi(options: HttpOptions = {}): Api {
  const { baseUrl = '', credentials = 'same-origin' } = options;
  const doFetch = options.fetch ?? ((input: RequestInfo | URL, init?: RequestInit) => fetch(input, init));
  const onUnauthorised = options.onUnauthorised ?? (() => window.location.assign(signInUrl(window.location)));

  /**
   * A body that is a Blob is sent as it is (an uploaded file); FormData as multipart, its boundary set by the browser;
   * anything else as JSON.
   */
  async function request<T>(method: Method, path: string, given?: unknown, redirectOn401 = true, budgetId?: string, signal?: AbortSignal): Promise<T> {
    const { body, code: signInCode } = takeProof(given);
    const headers: Record<string, string> = { Accept: 'application/json' };
    if (signInCode) headers['X-Sign-In-Code'] = signInCode;
    // Cross-site request guard: every non-GET request carries this header (SPEC 4).
    if (method !== 'GET') headers['X-Requested-With'] = 'fetch';
    const raw = body instanceof Blob || body instanceof FormData;
    if (body !== undefined && !(body instanceof FormData)) headers['Content-Type'] = raw ? 'application/octet-stream' : 'application/json';
    const res = await doFetch(baseUrl + '/api' + path, {
      method,
      headers,
      credentials,
      body: body === undefined ? undefined : raw ? (body as BodyInit) : JSON.stringify(body),
      ...(signal ? { signal } : {}),
    });
    if (res.status === 401 && redirectOn401) {
      onUnauthorised();
      throw new ApiError(401, 'Your session has ended. Sign in again.');
    }
    if (!res.ok) {
      let problem: ProblemDetails | null = null;
      try {
        problem = (await res.json()) as ProblemDetails;
      } catch {
        // not JSON; the message falls back to the status
      }
      const fresh = (res.status === 403 || res.status === 429) && FRESH_WORDS.includes(problem?.freshSignIn) ? problem?.freshSignIn ?? null : null;
      const code = typeof problem?.code === 'string' ? problem.code : null;
      const error = new ApiError(res.status, problemMessage(res.status, problem), fresh, code, problem);
      if (budgetId !== undefined && res.status === 404 && code === BUDGET_NOT_FOUND) options.onBudgetNotFound?.(budgetId);
      if (budgetId !== undefined && res.status === 403 && code === BUDGET_VIEW_ONLY) options.onBudgetViewOnly?.(budgetId, error.message);
      throw error;
    }
    if (res.status === 204) return undefined as T;
    const text = await res.text();
    return (text ? JSON.parse(text) : undefined) as T;
  }

  const get = <T>(path: string) => request<T>('GET', path);
  const post = <T>(path: string, body?: unknown) => request<T>('POST', path, body);
  const put = <T>(path: string, body: unknown) => request<T>('PUT', path, body);
  const patch = <T>(path: string, body: unknown) => request<T>('PATCH', path, body);
  const del = (path: string): Promise<undefined> => request<undefined>('DELETE', path);

  /** The budget-data endpoints of one budget, under /api/budgets/{budgetId}. One object per budget, made once. */
  const bound = new Map<string, BudgetApi>();
  function forBudget(budgetId: string): BudgetApi {
    const existing = bound.get(budgetId);
    if (existing) return existing;
    const prefix = `/budgets/${enc(budgetId)}`;
    const r = <T>(method: Method, path: string, body?: unknown, signal?: AbortSignal) => request<T>(method, prefix + path, body, true, budgetId, signal);
    const get = <T>(path: string, signal?: AbortSignal) => r<T>('GET', path, undefined, signal);
    const post = <T>(path: string, body?: unknown) => r<T>('POST', path, body);
    const put = <T>(path: string, body: unknown) => r<T>('PUT', path, body);
    const patch = <T>(path: string, body: unknown) => r<T>('PATCH', path, body);
    const del = (path: string): Promise<undefined> => r<undefined>('DELETE', path);
    const made: BudgetApi = {
      budgetId,
      listAccounts: () => get('/accounts'),
      createAccount: (body) => post('/accounts', body),
      updateAccount: (id, body) => patch(`/accounts/${enc(id)}`, body),
      closeAccount: (id) => post(`/accounts/${enc(id)}/close`),
      reopenAccount: (id) => post(`/accounts/${enc(id)}/reopen`),
      orderAccounts: (body) => put<undefined>('/accounts/order', body).then(() => undefined),
      listLoanRates: (id) => get(`/accounts/${enc(id)}/loan-rates`),
      addLoanRate: (id, body) => post(`/accounts/${enc(id)}/loan-rates`, body),
      removeLoanRate: (id, rateId) => r('DELETE', `/accounts/${enc(id)}/loan-rates/${enc(rateId)}`),
      reconcileAccount: (id, body) => post(`/accounts/${enc(id)}/reconcile`, body),
      getValuations: (id) => get(`/accounts/${enc(id)}/valuations`),
      addValuation: (id, body) => post(`/accounts/${enc(id)}/valuations`, body),
      editValuation: (id, body) => patch(`/valuations/${enc(id)}`, body),
      deleteValuation: (id) => del(`/valuations/${enc(id)}`),

      connectBank: (body) => post('/bank-feed/connect', body),
      listBankConnections: () => get('/bank-feed/connections'),
      removeBankConnection: (id) => del(`/bank-feed/connections/${enc(id)}`).then(() => undefined),
      // POSTs, though they only read: each renews the bank feed's token and spends openfeed's credits (docs/SPEC.md 4.18).
      listBankAccounts: () => post('/bank-feed/bank-accounts'),
      getAssistant: () => get('/assistant'),
      makeAssistantKey: (body) => post('/assistant/key', body),
      setAssistantPayees: (body) => put('/assistant/payees', body),
      turnOffAssistant: () => del('/assistant').then(() => undefined),
      setAssistantChanges: (body) => put('/assistant/changes', body),
      assistantChecked: (body) => post('/transactions/assistant-checked', body),
      linkBank: (id, body) => put(`/accounts/${enc(id)}/bank-link`, body),
      moveBankStart: (id, body) => patch(`/accounts/${enc(id)}/bank-link`, body),
      unlinkBank: (id) => del(`/accounts/${enc(id)}/bank-link`).then(() => undefined),
      readLoanAtBank: (id) => post(`/accounts/${enc(id)}/bank-link/loan`),
      syncBank: (id) => post(`/accounts/${enc(id)}/bank-link/sync`),

      listCategories: () => get('/categories'),
      createCategoryGroup: (body) => post('/category-groups', body),
      updateCategoryGroup: (id, body) => patch(`/category-groups/${enc(id)}`, body),
      createCategory: (body) => post('/categories', body),
      addStarterCategories: () => post('/categories/starter'),
      updateCategory: (id, body) => patch(`/categories/${enc(id)}`, body),
      deleteCategory: (id) => del(`/categories/${enc(id)}`),
      orderCategoryGroups: (ids, from) => put<undefined>('/category-groups/order', { ids, from }).then(() => undefined),
      orderCategories: (body) => put<undefined>('/categories/order', body).then(() => undefined),
      deleteCategoryGroup: (id) => del(`/category-groups/${enc(id)}`),
      previewMergeCategory: (id, intoId) => post(`/categories/${enc(id)}/merge/preview`, { intoId }),
      mergeCategory: (id, body) => post(`/categories/${enc(id)}/merge`, body),
      getNeed: (id) => get(`/categories/${enc(id)}/need`),
      setNeed: (id, body) => put(`/categories/${enc(id)}/need`, body),
      previewNeed: (id, body) => post(`/categories/${enc(id)}/need/preview`, body),
      categoryTransactions: (id, limit) => get(`/categories/${enc(id)}/transactions` + qs({ limit })),
      listScheduledItems: () => get('/scheduled-items'),
      createScheduledItem: (body) => post('/scheduled-items', body),
      updateScheduledItem: (id, body) => patch(`/scheduled-items/${enc(id)}`, body),
      deleteScheduledItem: (id) => del(`/scheduled-items/${enc(id)}`),
      previewSchedule: (body) => post('/scheduled-items/preview', body),

      getRegister: (accountId, q, signal) =>
        get(`/accounts/${enc(accountId)}/transactions` + qs({ from: q.from, to: q.to, includeReconciled: q.includeReconciled }), signal),
      listAllTransactions: (q) => get('/transactions' + qs({
        category: q.category, payeeId: q.payeeId, accountId: q.accountId, from: q.from, to: q.to, search: q.search, attention: q.attention,
        transfers: q.transfers, offset: q.offset, limit: q.limit,
      })),
      createTransaction: (body) => post('/transactions', body),
      updateTransaction: (id, body) => patch(`/transactions/${enc(id)}`, body),
      deleteTransaction: (id, unlock) => r('DELETE', `/transactions/${enc(id)}${unlock ? '?unlock=true' : ''}`),
      bulkTransactions: (body) => post('/transactions/bulk', body),
      mergeTransactions: (body) => post('/transactions/merge', body),
      unmatchTransaction: (id) => post(`/transactions/${enc(id)}/unmatch`),
      previewTransactionMoves: (id, body) => post(`/transactions/${enc(id)}/allocation-moves`, body),
      previewBulkMoves: (body) => post('/transactions/bulk/allocation-moves', body),
      undoStep: (id) => post(`/undo-steps/${enc(id)}/undo`),
      redoStep: (id) => post(`/undo-steps/${enc(id)}/redo`),
      searchPayees: (query) => get('/payees' + qs({ query })),
      listAllPayees: () => get('/payees/all'),
      updatePayee: (id, body) => patch(`/payees/${enc(id)}`, body),
      mergePayee: (id, intoId) => post(`/payees/${enc(id)}/merge`, { intoId }),
      deletePayee: (id) => del(`/payees/${enc(id)}`),
      deleteUnusedPayees: (expectedCount) => post('/payees/delete-unused', { expectedCount }),
      removePayeeName: (id, nameId) => r('DELETE', `/payees/${enc(id)}/names/${enc(nameId)}`),
      addPayeeRule: (payeeId, kind, text) => post(`/payees/${enc(payeeId)}/rules`, { kind, text }),
      updatePayeeRule: (id, body) => patch(`/payee-rules/${enc(id)}`, body),
      deletePayeeRule: (id) => del(`/payee-rules/${enc(id)}`),

      ingest: (accountId, body) => post(`/ingest/accounts/${enc(accountId)}/transactions`, body),

      previewFileImport: (accountId, body) => post(`/accounts/${enc(accountId)}/file-import/preview`, fileImportForm(body)),
      importFile: (accountId, body, signal) => r('POST', `/accounts/${enc(accountId)}/file-import`, fileImportForm(body), signal),

      getBudget: (month, scale, mode) => get(`/budget/${enc(month)}` + qs({ scale, mode })),
      setAllocation: (month, id, allocatedCents, scale, mode) =>
        put(`/budget/${enc(month)}/categories/${enc(id)}` + qs({ scale, mode }), { allocatedCents }),
      moveMoney: (month, body, scale, mode) => post(`/budget/${enc(month)}/moves` + qs({ scale, mode }), body),
      hideCategory: (month, categoryId, scale, mode) => post(`/budget/${enc(month)}/hide` + qs({ scale, mode }), { categoryId }),
      hideCategoryGroup: (month, groupId, scale, mode) => post(`/budget/${enc(month)}/hide-group` + qs({ scale, mode }), { groupId }),
      fundUnderfunded: (month, categoryIds, scale, mode, belowZero, fromCategoryId) =>
        post(`/budget/${enc(month)}/fund-underfunded` + qs({ scale, mode }), {
          ...(categoryIds ? { categoryIds } : {}), ...(belowZero ? { belowZero: true } : {}), ...(fromCategoryId ? { fromCategoryId } : {}),
        }),
      fundUntilPay: (month, mode, belowZero, fromCategoryId) =>
        post(`/budget/${enc(month)}/fund-until-pay` + qs({ mode }), { ...(belowZero ? { belowZero: true } : {}), ...(fromCategoryId ? { fromCategoryId } : {}) }),
      fundPeriod: (month, body, mode) => post(`/budget/${enc(month)}/fund-period` + qs({ mode }), body),
      getRunway: (month, scale) => get(`/budget/${enc(month)}/runway` + qs({ scale })),
      categoryMoves: (month, id) => get(`/budget/${enc(month)}/categories/${enc(id)}/moves`),

      runLoanSimulation: (inputs, signal) => r('POST', '/loan-simulator/run', inputs, signal),
      startLoanSimulation: (accountId) => get(`/accounts/${enc(accountId)}/loan-simulator/start`),
      listLoanScenarios: () => get('/loan-scenarios'),
      getLoanScenario: (id) => get(`/loan-scenarios/${enc(id)}`),
      createLoanScenario: (body) => post('/loan-scenarios', body),
      replaceLoanScenario: (id, body) => put(`/loan-scenarios/${enc(id)}`, body),
      deleteLoanScenario: (id) => del(`/loan-scenarios/${enc(id)}`),

      // Every filter as the address gave it, a repeated one repeated, so the server judges exactly what the person asked for.
      getReport: (tab, f, signal) => {
        const q = new URLSearchParams();
        for (const name of ['range', 'from', 'to', 'accounts', 'by', 'focus', 'month'] as const) {
          const v = f[name];
          for (const one of v === undefined ? [] : typeof v === 'string' ? [v] : v) q.append(name, one);
        }
        const text = q.toString();
        return get(`/reports/${enc(tab)}` + (text ? `?${text}` : ''), signal);
      },

      updateSettings: (body) => put('/settings', body),

      ynabPlans: (token) => post('/import/ynab/plans', { token }),
      ynabPreview: (body) => post('/import/ynab/preview', body),
      ynabApply: (body, signal) => request('POST', prefix + '/import/ynab/apply', body, true, budgetId, signal),
    };
    bound.set(budgetId, made);
    return made;
  }

  return {
    forBudget,
    getVersion: (signal) => request('GET', '/version', undefined, true, undefined, signal),
    installUpdate: () => post('/update/install'),
    checkForUpdates: () => post('/update/check'),
    serverAnswers: async () => {
      try {
        const res = await doFetch(baseUrl + '/api/health', { method: 'GET', headers: { Accept: 'application/json' }, credentials, cache: 'no-store' });
        return res.ok;
      } catch {
        return false;
      }
    },
    pollVersion: () => request('GET', '/version', undefined, false),
    listBudgets: () => get('/budgets'),
    createBudget: (name, from) => post('/budgets', from ? { name, from } : { name }),
    renameBudget: (id, name) => patch(`/budgets/${enc(id)}`, { name }),
    deleteBudget: (id, body) => request('DELETE', `/budgets/${enc(id)}`, body),
    setUserBudgets: (id, body) => put(`/users/${enc(id)}/budgets`, body),

    getAuthConfig: () => get('/auth/config'),
    setup: (body) => request('POST', '/auth/setup', body, false),
    login: (body) => request('POST', '/auth/login', body, false),
    appSession: (body) => request('POST', '/auth/app/session', body, false),
    // An already-ended session answers 401: the caller treats that as signed out rather than being sent to sign in.
    logout: () => request('POST', '/auth/logout', undefined, false),
    logoutEverywhere: () => request('POST', '/auth/logout/everywhere', undefined, false),
    getMe: () => request('GET', '/auth/me', undefined, false),
    oidcStartUrl: (returnUrl) => '/api/auth/oidc/start' + qs({ returnUrl }),
    listUsers: () => get('/users'),
    createUser: (body) => post('/users', body),
    updateUser: (id, body) => patch(`/users/${enc(id)}`, body),

    getSignInSettings: () => get('/auth/settings'),
    updateSignInSettings: (body) => put('/auth/settings', body),
    testSignInProvider: (issuer) => post('/auth/settings/test', { issuer }),
    uploadSignInIcon: (file) => put('/auth/settings/icon', file),
    removeSignInIcon: () => request('DELETE', '/auth/settings/icon'),
    oidcReauthUrl: (returnUrl) => '/api/auth/oidc/reauth/start' + qs({ returnUrl }),
    startOidcLink: (body) => post('/auth/oidc/link/start', body),
    unlinkOidc: (body) => post('/auth/oidc/unlink', body),

    updateMe: (body) => patch('/auth/me', body),
    getSecondFactor: () => get('/auth/me/second-factor'),
    startSecondFactor: (body) => post('/auth/me/second-factor/start', body),
    confirmSecondFactor: (code) => post('/auth/me/second-factor/confirm', { code }),
    newBackupCodes: (body) => post('/auth/me/second-factor/backup-codes', body),
    turnOffSecondFactor: (body) => post('/auth/me/second-factor/off', body),
    turnOffSecondFactorFor: (id, body) => post(`/users/${enc(id)}/second-factor/off`, body),
    listInvites: () => get('/users/invites'),
    createInvite: (body) => post('/users/invites', body),
    renewInvite: (id, body) => post(`/users/invites/${enc(id)}/renew`, body),
    cancelInvite: (id) => del(`/users/invites/${enc(id)}`),
    // Anonymous: a 401 here is not "your session ended", so it never sends the browser to sign in.
    lookupInvite: (token) => request('POST', '/auth/invites/lookup', { token }, false),
    acceptInvite: (body) => request('POST', '/auth/invites/accept', body, false),
    startInviteOidc: (body) => request('POST', '/auth/invites/oidc/start', body, false),

    getBankFeed: () => get('/bank-feed'),
    makeBankFeedKeys: (body) => post('/bank-feed/keys', body),
    setBankFeedApp: (body) => put('/bank-feed/app', body),
  };
}
