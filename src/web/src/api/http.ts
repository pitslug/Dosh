import { ApiError, type Api } from './api';
import type { ProblemDetails } from './types';

export const SIGN_IN_PATH = '/sign-in';

/** Where an unauthenticated request sends the browser: the sign-in route, remembering where it was. */
export function signInUrl(current: { pathname: string; search: string }): string {
  const here = current.pathname + current.search;
  if (current.pathname === SIGN_IN_PATH) return SIGN_IN_PATH + current.search;
  return here === '/' ? SIGN_IN_PATH : `${SIGN_IN_PATH}?returnUrl=${encodeURIComponent(here)}`;
}

/** Where to go after signing in. The same rule the server applies (SPEC 4.1): one leading slash, never // or /\. */
export function safeReturnUrl(value: string | null): string {
  if (!value || value[0] !== '/' || value[1] === '/' || value[1] === '\\') return '/budget';
  return value;
}

export interface HttpOptions {
  fetch?: typeof fetch;
  /** Called on a 401 from any endpoint outside /auth/login and /auth/setup. */
  onUnauthorised?: () => void;
}

type Method = 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE';

const qs = (params: Record<string, string | boolean | undefined>): string => {
  const entries = Object.entries(params).filter((e): e is [string, string | boolean] => e[1] !== undefined);
  return entries.length ? '?' + new URLSearchParams(entries.map(([k, v]) => [k, String(v)])).toString() : '';
};
const enc = encodeURIComponent;

export function createHttpApi(options: HttpOptions = {}): Api {
  const doFetch = options.fetch ?? ((input: RequestInfo | URL, init?: RequestInit) => fetch(input, init));
  const onUnauthorised = options.onUnauthorised ?? (() => window.location.assign(signInUrl(window.location)));

  async function request<T>(method: Method, path: string, body?: unknown, redirectOn401 = true): Promise<T> {
    const headers: Record<string, string> = { Accept: 'application/json' };
    // Cross-site request guard: every non-GET request carries this header (SPEC 4).
    if (method !== 'GET') headers['X-Requested-With'] = 'fetch';
    if (body !== undefined) headers['Content-Type'] = 'application/json';
    const res = await doFetch('/api' + path, {
      method,
      headers,
      credentials: 'same-origin',
      body: body === undefined ? undefined : JSON.stringify(body),
    });
    if (res.status === 401 && redirectOn401) {
      onUnauthorised();
      throw new ApiError(401, 'Your session has ended. Sign in again.');
    }
    if (!res.ok) {
      let detail = `The server answered ${res.status}.`;
      try {
        const problem = (await res.json()) as ProblemDetails;
        if (problem.detail) detail = problem.detail;
        else if (problem.title) detail = problem.title;
      } catch {
        // not JSON; keep the generic message
      }
      throw new ApiError(res.status, detail);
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

  return {
    getAuthConfig: () => get('/auth/config'),
    setup: (body) => request('POST', '/auth/setup', body, false),
    login: (body) => request('POST', '/auth/login', body, false),
    logout: () => post('/auth/logout'),
    getMe: () => get('/auth/me'),
    oidcStartUrl: (returnUrl) => '/api/auth/oidc/start' + qs({ returnUrl }),
    listUsers: () => get('/users'),
    createUser: (body) => post('/users', body),
    updateUser: (id, body) => patch(`/users/${enc(id)}`, body),

    listAccounts: () => get('/accounts'),
    createAccount: (body) => post('/accounts', body),
    updateAccount: (id, body) => patch(`/accounts/${enc(id)}`, body),
    closeAccount: (id) => post(`/accounts/${enc(id)}/close`),
    reopenAccount: (id) => post(`/accounts/${enc(id)}/reopen`),
    reconcileAccount: (id, body) => post(`/accounts/${enc(id)}/reconcile`, body),

    listCategories: () => get('/categories'),
    createCategoryGroup: (body) => post('/category-groups', body),
    updateCategoryGroup: (id, body) => patch(`/category-groups/${enc(id)}`, body),
    createCategory: (body) => post('/categories', body),
    updateCategory: (id, body) => patch(`/categories/${enc(id)}`, body),
    deleteCategory: (id) => del(`/categories/${enc(id)}`),
    setNeed: (id, body) => put(`/categories/${enc(id)}/need`, body),
    listScheduledItems: () => get('/scheduled-items'),
    createScheduledItem: (body) => post('/scheduled-items', body),
    updateScheduledItem: (id, body) => patch(`/scheduled-items/${enc(id)}`, body),
    deleteScheduledItem: (id) => del(`/scheduled-items/${enc(id)}`),

    getRegister: (accountId, q) =>
      get(`/accounts/${enc(accountId)}/transactions` + qs({ from: q.from, to: q.to, includeReconciled: q.includeReconciled })),
    createTransaction: (body) => post('/transactions', body),
    updateTransaction: (id, body) => patch(`/transactions/${enc(id)}`, body),
    deleteTransaction: (id) => del(`/transactions/${enc(id)}`),
    bulkTransactions: (body) => post('/transactions/bulk', body),
    searchPayees: (query) => get('/payees' + qs({ query })),

    ingest: (accountId, body) => post(`/ingest/accounts/${enc(accountId)}/transactions`, body),

    getBudget: (month, scale, mode) => get(`/budget/${enc(month)}` + qs({ scale, mode })),
    setAllocation: (month, id, allocatedCents) => put(`/budget/${enc(month)}/categories/${enc(id)}`, { allocatedCents }),
    fundUnderfunded: (month, categoryIds) =>
      post(`/budget/${enc(month)}/fund-underfunded`, categoryIds ? { categoryIds } : {}),
    getRunway: (month, scale) => get(`/budget/${enc(month)}/runway` + qs({ scale })),

    getSettings: () => get('/settings'),
    updateSettings: (body) => put('/settings', body),
  };
}
