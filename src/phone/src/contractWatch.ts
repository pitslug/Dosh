import { readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import type { Api, BudgetApi } from '../../web/src/api/api';
import { createHttpApi } from '../../web/src/api/http';

/**
 * For the tests only: what the app asks of its server and reads of the answers, held against `contract.json` (docs/SPEC.md 4.41).
 * Each call is also put through the website's own client to see the request it makes, and each answer is handed on inside a proxy
 * that notes every field read. The tests press everything the app has, so a field or a request it starts to use fails here until
 * it is in the list, where `PhoneContractTests` holds the server to it. `RECORD_CONTRACT=1` adds what is missing.
 */
export interface Contract { calls: Record<string, { queries?: string[]; bodies?: unknown[]; answer?: Record<string, string> }> }
const FILE = join(__dirname, '../contract.json');
const seen: Contract = { calls: {} };
const call = (name: string) => (seen.calls[name] ??= {});

const typeOf = (x: unknown) => (x === null ? 'null' : Array.isArray(x) ? 'array' : typeof x);
const made = new WeakMap<object, Map<string, unknown>>();

/** The same value; reading a field of it notes the field. Copying it whole (`{ ...x }`) is not reading its fields. */
function watch<T>(name: string, value: T, path = ''): T {
  if (typeof value !== 'object' || value === null) return value;
  const held = made.get(value) ?? made.set(value, new Map()).get(value)!, key = `${name} ${path}`;
  if (held.has(key)) return held.get(key) as T;
  let copied: string | symbol | null = null;
  const proxy = new Proxy(value as object, {
    getOwnPropertyDescriptor(target, p) { copied = p; return Reflect.getOwnPropertyDescriptor(target, p); },
    get(target, p, me) {
      const x: unknown = Reflect.get(target, p, me), copy = copied === p;
      copied = null;
      if (typeof p === 'symbol' || typeof x === 'function') return x;
      if (Array.isArray(target)) return p === 'length' ? x : watch(name, x, `${path}[]`);
      const at = path ? `${path}.${p}` : p;
      if (!copy && x !== undefined) {
        const answer = (call(name).answer ??= {});
        answer[at] = [...new Set([...(answer[at]?.split(' or ') ?? []), typeOf(x)])].sort().join(' or ');
      }
      return watch(name, x, at);
    },
  });
  held.set(key, proxy);
  return proxy as T;
}

const ID = /^[0-9a-f]{8}-|^[a-z][a-z0-9-]*$/;
/** A request as the list holds it: ids by what they name, months, dates and amounts by their kind, every choice by its word. */
function tidy(key: string, x: unknown): unknown {
  if (Array.isArray(x)) return x.length ? [tidy(key === 'ids' ? 'transactionId' : key, x[0])] : [];
  if (typeof x === 'object' && x !== null) return Object.fromEntries(Object.entries(x).map(([k, v]) => [k, tidy(k, v)]));
  if (typeof x === 'number') return '{cents}';
  if (typeof x !== 'string') return x;
  if (key === 'date') return '{date}';
  if (key === 'memo' || key === 'payeeName') return '{text}';
  return /Id$/.test(key) && ID.test(x) ? `{${key.replace(/Id$/, '').replace(/^(from|to)$|^(from|to)Category$/, 'category')}}` : x;
}
async function request(send: (api: Api) => Promise<unknown>): Promise<string> {
  let name = '', asks = '', body: unknown;
  const fetch = (async (url: string, init: RequestInit) => {
    const [path = '', query] = url.replace('https://a.example/api', '').split('?');
    const tidied = path.replace(/^\/budgets\/[^/]+/, '/budgets/{budget}').replace(/\/budget\/\d{4}-\d{2}/, '/budget/{month}').replace(/\/(transactions|undo-steps|categories)\/(?!bulk)[^/]+/, (_, k: string) => `/${k}/{${({ transactions: 'transaction', 'undo-steps': 'step', categories: 'category' } as Record<string, string>)[k]}}`);
    const asked = [...new URLSearchParams(query)].map(([k, v]) => `${k}=${k === 'limit' ? '{number}' : k === 'accountId' ? '{account}' : k === 'fromCategoryId' ? '{category}' : k === 'search' ? '{text}' : v}`).sort();
    name = `${init.method} ${tidied}`;
    asks = asked.join('&');
    body = init.body ? tidy('', JSON.parse(init.body as string)) : undefined;
    throw new Error('seen');
  }) as unknown as typeof globalThis.fetch;
  await send(createHttpApi({ baseUrl: 'https://a.example', fetch, onUnauthorised: () => undefined })).catch(() => undefined);
  const c = call(name);
  if (asks && !c.queries?.includes(asks)) (c.queries ??= []).push(asks);
  if (body !== undefined && !c.bodies?.some((b) => JSON.stringify(b) === JSON.stringify(body))) (c.bodies ??= []).push(body);
  return name;
}

type Calls = Record<string, (...args: unknown[]) => unknown>;
/** The API given to the app: each call goes on to whatever the test has put in its place, and is noted. */
export function watched(api: Api): Api {
  const through = (to: () => object, real: (a: Api) => object) => new Proxy({}, {
    get: (_, method: string) => {
      if (typeof (to() as Calls)[method] !== 'function') return undefined;
      return async (...args: unknown[]) => {
        const name = await request((a) => Promise.resolve((real(a) as Calls)[method]!(...args)));
        return watch(name, await (to() as Calls)[method]!(...args));
      };
    },
  });
  const budgets = new Map<string, BudgetApi>();
  const top = through(() => api, (a) => a) as Api;
  return new Proxy(top, {
    get: (_, method: string) => (method === 'forBudget' ? (id: string) => {
      if (!budgets.has(id)) budgets.set(id, through(() => api.forBudget(id), (a) => a.forBudget(id)) as BudgetApi);
      return budgets.get(id)!;
    } : (top as unknown as Calls)[method]),
  });
}

/** What the app used in this file's tests that the list does not hold. */
export function missing(): string[] {
  const listed = JSON.parse(readFileSync(FILE, 'utf8')) as Contract, out: string[] = [];
  for (const [name, c] of Object.entries(seen.calls)) {
    const l = (listed.calls[name] ??= (out.push(name), {}));
    for (const q of c.queries ?? []) if (!l.queries?.includes(q)) { out.push(`${name} asking ${q}`); (l.queries ??= []).push(q); }
    for (const b of c.bodies ?? []) if (!l.bodies?.some((x) => JSON.stringify(x) === JSON.stringify(b))) { out.push(`${name} sending ${JSON.stringify(b)}`); (l.bodies ??= []).push(b); }
    for (const [at, type] of Object.entries(c.answer ?? {})) {
      const known = l.answer?.[at]?.split(' or ') ?? [], now = type.split(' or ').filter((t) => !known.includes(t));
      if (now.length) { out.push(`${name} reading ${at}: ${type}`); (l.answer ??= {})[at] = [...known, ...now].sort().join(' or '); }
    }
  }
  if (process.env.RECORD_CONTRACT) {
    const sorted = <T>(o: Record<string, T>) => Object.fromEntries(Object.entries(o).sort(([a], [b]) => (a < b ? -1 : 1)));
    for (const c of Object.values(listed.calls)) { if (c.answer) c.answer = sorted(c.answer); c.queries?.sort(); }
    writeFileSync(FILE, `${JSON.stringify({ ...listed, calls: sorted(listed.calls) }, null, 2)}\n`);
  }
  return out;
}
