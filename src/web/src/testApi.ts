import type { Api, BudgetApi } from './api/api';

/**
 * Test set-up shared by the web tests: the fixture server a test holds, put behind `api`, and its budget calls recorded or
 * replaced. Tests only: nothing in the client imports it. It imports types alone, because `servedApi` runs inside the
 * factory of `vi.mock('…/api')`: importing the client here would wait for the module being mocked. (`testApp.tsx` holds
 * what needs the client.)
 */
type Calls = Record<string, unknown>;
export type Call = (...args: unknown[]) => unknown;

/**
 * What `vi.mock` of the api module answers: the real module, with `api` reading whatever server the test holds at that
 * moment, not the fixtures build. `server.budget`, where a test has one, replaces budget calls by name.
 */
export async function servedApi(importOriginal: <T>() => Promise<T>, server: { api: Api; budget?: Calls }) {
  const real = await importOriginal<typeof import('./api')>();
  const forBudget = (id: string) => new Proxy(server.api.forBudget(id), {
    get: (t, key: string) => (server.budget && key in server.budget ? server.budget[key] : (t as unknown as Calls)[key]),
  });
  const api = new Proxy({}, {
    get: (_t, key: string) => (key === 'forBudget' && server.budget ? forBudget : (server.api as unknown as Calls)[key]),
  }) as Api;
  return { ...real, useFixtures: false, api };
}

/**
 * `api` with some of its budget calls replaced. `replace` is asked each time the page reads a call, with its name and the
 * real call, and gives what the page gets instead, or undefined to leave the call alone.
 */
export function replacing(api: Api, replace: (method: keyof BudgetApi, real: Call, budgetId: string) => Call | undefined): Api {
  return new Proxy(api, {
    get(target, key: string) {
      if (key !== 'forBudget') return (target as unknown as Calls)[key];
      return (budgetId: string): BudgetApi => new Proxy(target.forBudget(budgetId), {
        get(t, method: keyof BudgetApi) {
          const fn: unknown = t[method];
          if (typeof fn !== 'function') return fn;
          return replace(method, (...args) => (fn as Call).apply(t, args), budgetId) ?? fn;
        },
      });
    },
  });
}

/** `api` with the budget calls named in `methods` told to `record` before each reaches the server. */
export function recording(api: Api, methods: ReadonlySet<keyof BudgetApi>, record: (call: { method: keyof BudgetApi; args: unknown[] }) => void): Api {
  return replacing(api, (method, real) => methods.has(method)
    ? (...args) => { record({ method, args }); return real(...args); }
    : undefined);
}
