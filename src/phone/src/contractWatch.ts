import { readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { Platform } from 'react-native';
import type { Api, BudgetApi } from '../../web/src/api/api';
import { createHttpApi } from '../../web/src/api/http';

/**
 * For the tests only: what the app asks of its server and reads of the answers, held against `contract.json` (docs/SPEC.md 4.41).
 * Each call is also put through the website's own client to see the request it makes, and each answer is handed on inside a proxy
 * that notes every field read. The tests press everything the app has, so a field or a request it starts to use fails here until
 * it is in the list, where `PhoneContractTests` holds the server to it. `RECORD_CONTRACT=1` adds what is missing.
 */
/**
 * What the app sends or reads only after a server has shown that it knows it: the code of two-step sign-in, sent only once
 * `second_factor_needed` has been answered (docs/SPEC.md 4.45). An older server is never sent it, so it does not raise
 * `SERVER_NEEDED` (`phone-contract.mjs`); once released it is kept as everything else here is.
 */
interface Optional { bodies?: unknown[]; refusals?: string[] }
export interface Contract { calls: Record<string, { queries?: string[]; bodies?: unknown[]; answer?: Record<string, string>; optional?: Optional }> }
const FILE = join(__dirname, '../contract.json');
const seen: Contract = { calls: {} };
const call = (name: string) => (seen.calls[name] ??= {});

const typeOf = (x: unknown) => (x === null ? 'null' : Array.isArray(x) ? 'array' : typeof x);
const made = new WeakMap<object, Map<string, unknown>>();

/** Where a watched value stands in an answer, so that a copy of it can go on being watched from the same place. */
const from = new WeakMap<object, { name: string; path: string }>();
/**
 * A copy (`{ ...x }`) is a plain object, and what is read of it later cannot be seen. So it counts as reading every field of `x`,
 * unless the copy is watched in its turn: `followed` and `followedCopy` do that for the two places that copy an answer whole.
 */
const MONTH = 'GET /budgets/{budget}/budget/{month}';
/** The writes that answer with the month, and where in the answer. The page draws from it until it has read the month again. */
const MONTHS = { 'PUT /budgets/{budget}/budget/{month}/categories/{category}': '', 'PUT /budgets/{budget}/budget/{month}/categories/{category}/snooze': '', 'POST /budgets/{budget}/budget/{month}/moves': '', 'POST /budgets/{budget}/budget/{month}/fund-underfunded': 'month.', 'POST /budgets/{budget}/budget/{month}/fund-until-pay': 'month.' };
const copies: { of: object; name: string; at: string; type: string }[] = [];

const note = (name: string, at: string, type: string) => {
  const answer = (call(name).answer ??= {});
  answer[at] = [...new Set([...(answer[at]?.split(' or ') ?? []), type])].sort().join(' or ');
};
/** The same value; reading a field of it notes the field. */
export function watch<T>(name: string, value: T, path = ''): T {
  if (typeof value !== 'object' || value === null) return value;
  const held = made.get(value) ?? made.set(value, new Map()).get(value)!, key = `${name} ${path}`;
  if (held.has(key)) return held.get(key) as T;
  let copied: string | symbol | null = null;
  const proxy: object = new Proxy(value as object, {
    getOwnPropertyDescriptor(target, p) { copied = p; return Reflect.getOwnPropertyDescriptor(target, p); },
    get(target, p, me) {
      const x: unknown = Reflect.get(target, p, me), copy = copied === p;
      copied = null;
      if (typeof p === 'symbol' || typeof x === 'function') return x;
      if (Array.isArray(target)) return p === 'length' ? x : watch(name, x, `${path}[]`);
      const at = path ? `${path}.${p}` : p;
      if (x !== undefined) { if (copy) copies.push({ of: proxy, name, at, type: typeOf(x) }); else note(name, at, typeOf(x)); }
      return watch(name, x, at);
    },
  });
  held.set(key, proxy);
  from.set(proxy, { name, path });
  return proxy as T;
}
/** What `make` makes of a watched value by copying it, watched from the same place. */
export function followed<T extends object>(value: T, make: () => T): T {
  const at = from.get(value), before = copies.length, result = make();
  if (!at) return result;
  copies.length = before;
  return watch(at.name, result, at.path);
}
/** The copy just made of a watched value, watched from the same place; anything else as it is. */
export function followedCopy<T>(copy: T): T {
  const of = copies.at(-1)?.of, at = of && from.get(of);
  if (!at || typeof copy !== 'object' || copy === null || from.has(copy) || Object.keys(copy).join() !== Object.keys(of).join()) return copy;
  while (copies.at(-1)?.of === of) copies.pop();
  return watch(at.name, copy, at.path);
}

const SIGN_IN_FIELDS = ['username', 'password', 'code'];
const ID = /^[0-9a-f]{8}-|^[a-z][a-z0-9-]*$/;
/** A request as the list holds it: ids by what they name, months, dates and amounts by their kind, every choice by its word. */
function tidy(key: string, x: unknown): unknown {
  if (Array.isArray(x)) return x.length ? [tidy(key === 'ids' ? 'transactionId' : key, x[0])] : [];
  if (typeof x === 'object' && x !== null) return Object.fromEntries(Object.entries(x).map(([k, v]) => [k, tidy(k, v)]));
  if (typeof x === 'number') return '{cents}';
  if (typeof x !== 'string') return x;
  if (SIGN_IN_FIELDS.includes(key)) return `{${key}}`;
  if (key === 'date') return '{date}';
  if (key === 'memo' || key === 'payeeName') return '{text}';
  return /Id$/.test(key) && ID.test(x) ? `{${key.replace(/Id$/, '').replace(/^(from|to)$|^(from|to)Category$/, 'category')}}` : x;
}
const same = (a: unknown) => (b: unknown) => JSON.stringify(a) === JSON.stringify(b);
const add = <T>(to: T[], x: T) => { if (!to.some(same(x))) to.push(x); };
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
  if (body !== undefined) add((c.bodies ??= []), body);
  return name;
}

const SIGN_IN = 'POST /auth/login';
/**
 * One password sign-in, noted as the app sent it, and the `code` of a refusal it was answered with: the tests of the sign-in
 * page answer at `fetch`, with a `code` only where the app does something of its own with it.
 */
export async function noteSignIn(body: unknown, answer: (sent: unknown) => Promise<Response>): Promise<Response> {
  const sent: unknown = JSON.parse(body as string), c = call(SIGN_IN);
  const tidied = tidy('', sent) as object;
  if ('code' in tidied) add(((c.optional ??= {}).bodies ??= []), tidied); else add((c.bodies ??= []), tidied);
  const said = await answer(sent);
  const why: unknown = said.ok ? null : ((await said.clone().json()) as { code?: unknown }).code;
  if (typeof why === 'string') add(((c.optional ??= {}).refusals ??= []), why);
  return said;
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

/**
 * What only the web version reads (docs/SPEC.md 4.44). It is always its server's own build, so it holds no older server to
 * anything: listed, it would have the Android app call a server too old for a field the app never uses.
 */
const WEB_ONLY: Record<string, string[]> = { 'GET /auth/config': ['appName'] };

/** What the app used in this file's tests that the list does not hold. */
export function missing(): string[] {
  for (const c of copies.splice(0)) note(c.name, c.at, c.type);
  for (const [at, types] of Object.entries(seen.calls[MONTH]?.answer ?? {})) for (const [name, before] of Object.entries(MONTHS)) for (const type of types.split(' or ')) note(name, before + at, type);
  const listed = JSON.parse(readFileSync(FILE, 'utf8')) as Contract, out: string[] = [];
  for (const [name, c] of Object.entries(seen.calls)) {
    const l = (listed.calls[name] ??= (out.push(name), {}));
    for (const q of c.queries ?? []) if (!l.queries?.includes(q)) { out.push(`${name} asking ${q}`); (l.queries ??= []).push(q); }
    for (const b of c.bodies ?? []) if (!l.bodies?.some(same(b))) { out.push(`${name} sending ${JSON.stringify(b)}`); (l.bodies ??= []).push(b); }
    for (const b of c.optional?.bodies ?? []) if (!l.optional?.bodies?.some(same(b))) { out.push(`${name} sending, optionally, ${JSON.stringify(b)}`); ((l.optional ??= {}).bodies ??= []).push(b); }
    for (const r of c.optional?.refusals ?? []) if (!l.optional?.refusals?.includes(r)) { out.push(`${name} refused with ${r}`); ((l.optional ??= {}).refusals ??= []).push(r); }
    for (const [at, type] of Object.entries(c.answer ?? {})) {
      if (Platform.OS === 'web' && WEB_ONLY[name]?.includes(at)) continue;
      const known = l.answer?.[at]?.split(' or ') ?? [], now = type.split(' or ').filter((t) => !known.includes(t));
      if (now.length) { out.push(`${name} reading ${at}: ${type}`); (l.answer ??= {})[at] = [...known, ...now].sort().join(' or '); }
    }
  }
  if (process.env.RECORD_CONTRACT) {
    const sorted = <T>(o: Record<string, T>) => Object.fromEntries(Object.entries(o).sort(([a], [b]) => (a < b ? -1 : 1)));
    for (const c of Object.values(listed.calls)) { if (c.answer) c.answer = sorted(c.answer); c.queries?.sort(); c.optional?.refusals?.sort(); }
    writeFileSync(FILE, `${JSON.stringify({ ...listed, calls: sorted(listed.calls) }, null, 2)}\n`);
  }
  return out;
}
