import { Networking, Platform } from 'react-native';
import * as Crypto from 'expo-crypto';
import { createHttpApi, type HttpOptions } from '../../web/src/api/http';
import { ApiError, errorText, type Api } from '../../web/src/api/api';
import type { AuthConfig, Me } from '../../web/src/api/types';
import { base64Url, startAddress, type Trip } from './handover';
import { wasRefused } from './refused';
import { namePage } from './pageName';
import { read, remove, write } from './store';

/**
 * The session is the website's own cookie (docs/SPEC.md 4.41), kept by Android in the app's private storage and sent with every
 * call. Nothing else stands for it, so the app holds no key. On the web it is the browser's, exactly the website's (4.44).
 */
const web = Platform.OS === 'web';
/** A request with no answer in this time is given up (a write may still have been saved). */
export const ANSWER_WITHIN_MS = 20_000;

/** Answers with no body of their own, which a Response may not be given one for. */
const NO_BODY = [101, 204, 205, 304];
/** The time covers the whole answer: `fetch` here resolves at its first lines, and one that stops part-way would never end. */
const timedFetch: typeof fetch = async (input, init) => {
  const stop = new AbortController();
  let timer: ReturnType<typeof setTimeout> | undefined;
  const late = new Promise<never>((_, fail) => { timer = setTimeout(() => { stop.abort(); fail(new Error('no answer in time')); }, ANSWER_WITHIN_MS); });
  const outer = init?.signal;
  const onAbort = () => stop.abort();
  outer?.addEventListener('abort', onAbort);
  const whole = async () => {
    const answer = await fetch(input, { ...init, signal: stop.signal });
    const text = await answer.text();
    return new Response(NO_BODY.includes(answer.status) ? null : text, { status: answer.status, headers: answer.headers });
  };
  try {
    return await Promise.race([whole(), late]);
  } finally {
    clearTimeout(timer);
    outer?.removeEventListener('abort', onAbort);
  }
};

export const apiFor = (server: string, heard: Pick<HttpOptions, 'onUnauthorised' | 'onBudgetNotFound' | 'onBudgetViewOnly'> = {}): Api =>
  createHttpApi({ onUnauthorised: () => undefined, ...heard, baseUrl: server, credentials: 'include', fetch: timedFetch });

// ---------- what an address answers ----------
// Anything at all may answer at an address a person typed, so an answer is checked before it is kept or drawn.

const record = (x: unknown): Record<string, unknown> | null => (typeof x === 'object' && x !== null ? (x as Record<string, unknown>) : null);

/** The server's sign-in config, or a throw when whatever answered is not a server of ours. */
export async function configOf(api: Api): Promise<AuthConfig> {
  const answer: unknown = await api.getAuthConfig();
  const c = record(answer);
  if (!c || typeof c.passwordEnabled !== 'boolean' || typeof c.oidcEnabled !== 'boolean' || typeof c.oidcLabel !== 'string') throw new Error('not a server of ours');
  // The web version names its page from every read that brings the server's name, a late one included (docs/SPEC.md 4.44).
  if (web && typeof c.appName === 'string') namePage(c.appName);
  return answer as AuthConfig;
}

/** The signed-in person, null when nobody is (401). Anything else (no answer, a server's error, an odd answer) is thrown. */
export async function whoIs(api: Api): Promise<Me | null> {
  try {
    const answer: unknown = await api.getMe();
    const me = record(answer);
    if (!me || typeof me.id !== 'string' || typeof me.displayName !== 'string') throw new Error('not a server of ours');
    return answer as Me;
  } catch (e) {
    if (e instanceof ApiError && e.status === 401) return null;
    throw e;
  }
}

// ---------- what the phone keeps ----------

// A value that can no longer be read (src/store.ts) is no value: the person starts again rather than being stuck.

export const savedServer = () => read('server');
/** The budget last chosen: an id, never a figure. */
export const lastBudget = () => read('budget');
export const rememberBudget = (id: string) => write('budget', id).catch(() => undefined);

/** Keeps the address. Another server's cookies and half-made trip go with the old one. */
export async function saveServer(server: string): Promise<void> {
  if ((await savedServer()) !== server) {
    await dropTrip();
    await forgetCookies();
  }
  await write('server', server);
}

/** On the web the cookie is the browser's and HttpOnly: only the server's answer clears it, and `clearCookies` never answers there. */
export const forgetCookies = () => (web ? Promise.resolve() : new Promise<void>((done) => Networking.clearCookies(() => done())));

/**
 * Signs out, whatever the server says and whenever the app is closed. Android writes a cleared cookie to disk in its own time,
 * so an app closed at once would find it again: the mark is stored first, and `beforeAnyRequest` clears the cookies while it
 * stands.
 */
export async function signOut(api: Api): Promise<void> {
  try { await write('signedOut', '1'); } catch { /* the cookies still go below */ }
  try { await api.logout(); } catch { /* signed out here all the same */ }
  await forgetCookies();
}

/**
 * The web version's sign-out (docs/SPEC.md 4.44): only the server's answer clears the cookie, so there is no mark. Answers 'out'
 * once the sign-out has worked, or, when it did not (no answer, or a refusal), when the server says nobody is signed in;
 * otherwise 'unsure', so that a refused sign-out never quietly draws the budget again, with the server's words when it refused
 * (empty when it did not answer) and the person when they are known to be signed in still.
 */
export async function signOutOnWeb(api: Api): Promise<{ at: 'out' } | { at: 'unsure'; refused: string; me: Me | null }> {
  let refused = '';
  try {
    await api.logout();
    return { at: 'out' };
  } catch (e) {
    if (wasRefused(e)) refused = errorText(e);
  }
  try {
    const me = await whoIs(api);
    return me === null ? { at: 'out' } : { at: 'unsure', refused, me };
  } catch {
    return { at: 'unsure', refused, me: null };
  }
}

/** Run once as the app opens, before it asks the server anything. The web keeps no mark. */
export async function beforeAnyRequest(): Promise<void> {
  await signInAnswered(); // clearing the cookies would take its session, before its answer has taken the mark away
  if (!web && await read('signedOut')) await forgetCookies();
}

/** A sign-in that worked: from here the cookie is wanted again. Left standing, the mark only asks for another sign-in. */
const signedIn = () => remove('signedOut').catch(() => undefined);

// ---------- signing in ----------

/** Who is signed in after a sign-in was sent: null, the server says nobody; 'unknown', it has not said. */
export type Who = Me | null | 'unknown';

let sending: Promise<unknown> = Promise.resolve();
/**
 * Done once the sign-in last sent is answered or given up. It belongs to the process, not to the page, which Android may make
 * again meanwhile. Whoever asks who is signed in waits for it first, except `thenWho`, which is what it waits for.
 */
export const signInAnswered = () => sending;

/**
 * Sends a sign-in, then asks who is signed in: its answer may be lost, and the password or the code have done its work all the
 * same (docs/SPEC.md 4.41, 4.45). A refusal is thrown, with the server's words, and nothing else is.
 */
function thenWho(api: Api, send: () => Promise<void>): Promise<Who> {
  const going = (async (): Promise<Who> => {
    try {
      await send();
      await signedIn();
    } catch (e) {
      if (wasRefused(e)) throw e;
    }
    try {
      const me = await whoIs(api);
      if (me) await signedIn();
      return me;
    } catch {
      return 'unknown';
    }
  })();
  sending = going.catch(() => undefined);
  return going;
}
/** `code` only after the server has answered `second_factor_needed` to the same name and password (docs/SPEC.md 4.45). */
export const signInWith = (api: Api, username: string, password: string, code?: string) => thenWho(api, () => api.login({ username, password, ...(code !== undefined && { code }) }));
export const swap = (api: Api, code: string, verifier: string) => thenWho(api, () => api.appSession({ code, verifier }));

/** Starts a single sign-on trip: keeps its secret and answers the address to open in the phone's browser. */
export async function beginTrip(server: string): Promise<string> {
  const verifier = base64Url(await Crypto.getRandomBytesAsync(32));
  const hash = await Crypto.digest(Crypto.CryptoDigestAlgorithm.SHA256, new TextEncoder().encode(verifier));
  await write('trip', JSON.stringify({ server, verifier } satisfies Trip));
  return startAddress(server, base64Url(new Uint8Array(hash)));
}

export const dropTrip = () => remove('trip');

let taking: Promise<unknown> = Promise.resolve();
/**
 * The trip under way, taken out so it is used at most once; null when the app started none. One at a time: the same address can
 * come twice at once, as the app's first and as a new one.
 */
export function takeTrip(): Promise<Trip | null> {
  const taken = taking.then(async () => {
    const text = await read('trip');
    if (!text) return null;
    try {
      await dropTrip(); // a secret that cannot be put away is not used
      const trip = record(JSON.parse(text));
      return typeof trip?.server === 'string' && typeof trip.verifier === 'string' ? { server: trip.server, verifier: trip.verifier } : null;
    } catch {
      return null;
    }
  });
  taking = taken.catch(() => undefined);
  return taken;
}
