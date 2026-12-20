import { Networking } from 'react-native';
import * as Crypto from 'expo-crypto';
import * as SecureStore from 'expo-secure-store';
import { createHttpApi } from '../../web/src/api/http';
import { ApiError, type Api } from '../../web/src/api/api';
import type { Me } from '../../web/src/api/types';
import { base64Url, startAddress, type Trip } from './handover';

/**
 * The session is the website's own cookie (docs/SPEC.md 4.41), kept by Android in the app's private storage and sent with every
 * call. Nothing else stands for it, so the app holds no key.
 */
const SERVER_KEY = 'server';
const TRIP_KEY = 'trip';
/** A request with no answer in this time is given up (a write may still have been saved). */
export const ANSWER_WITHIN_MS = 20_000;

const timedFetch: typeof fetch = async (input, init) => {
  const stop = new AbortController();
  const timer = setTimeout(() => stop.abort(), ANSWER_WITHIN_MS);
  const outer = init?.signal;
  const onAbort = () => stop.abort();
  outer?.addEventListener('abort', onAbort);
  try {
    return await fetch(input, { ...init, signal: stop.signal });
  } finally {
    clearTimeout(timer);
    outer?.removeEventListener('abort', onAbort);
  }
};

export const apiFor = (server: string, onUnauthorised: () => void): Api =>
  createHttpApi({ baseUrl: server, credentials: 'include', fetch: timedFetch, onUnauthorised });

export const savedServer = () => SecureStore.getItemAsync(SERVER_KEY);
export const saveServer = (server: string) => SecureStore.setItemAsync(SERVER_KEY, server);

/** The signed-in person, null when nobody is (401). Anything else (no answer, a server's error) is thrown. */
export async function whoIs(api: Api): Promise<Me | null> {
  try {
    return await api.getMe();
  } catch (e) {
    if (e instanceof ApiError && e.status === 401) return null;
    throw e;
  }
}

/** Starts a single sign-on trip: keeps its secret and answers the address to open in the phone's browser. */
export async function beginTrip(server: string): Promise<string> {
  const verifier = base64Url(await Crypto.getRandomBytesAsync(32));
  const hash = await Crypto.digest(Crypto.CryptoDigestAlgorithm.SHA256, new TextEncoder().encode(verifier));
  await SecureStore.setItemAsync(TRIP_KEY, JSON.stringify({ server, verifier } satisfies Trip));
  return startAddress(server, base64Url(new Uint8Array(hash)));
}

/** The trip under way, taken out so it is used at most once; null when the app started none. */
export async function takeTrip(): Promise<Trip | null> {
  const text = await SecureStore.getItemAsync(TRIP_KEY);
  if (!text) return null;
  await SecureStore.deleteItemAsync(TRIP_KEY);
  return JSON.parse(text) as Trip;
}
export const dropTrip = () => SecureStore.deleteItemAsync(TRIP_KEY);

/** Swaps the code for the session. With no answer the code may be spent, so who is signed in decides (docs/SPEC.md 4.41). */
export async function swap(api: Api, code: string, verifier: string): Promise<Me | null> {
  try {
    await api.appSession({ code, verifier });
  } catch (e) {
    if (e instanceof ApiError) throw e;
  }
  return whoIs(api);
}

export const forgetCookies = () => new Promise<void>((done) => Networking.clearCookies(() => done()));
