/**
 * Single sign-on from the phone (docs/SPEC.md 4.41). The trip runs in the phone's own browser; the server then sends that
 * browser to SIGNED_IN_ADDRESS with a code, which only this app can swap for a session, because only it holds the secret the
 * trip was started with. Pure: the caller supplies the random bytes, the hash and the storage.
 */
import { SIGNED_IN_ADDRESS } from './appId';

const ALPHABET = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_';

/** Unpadded base64url. */
export function base64Url(bytes: Uint8Array): string {
  let out = '';
  for (let i = 0; i < bytes.length; i += 3) {
    const a = bytes[i]!, b = bytes[i + 1], c = bytes[i + 2];
    out += ALPHABET[a >> 2]! + ALPHABET[((a & 3) << 4) | ((b ?? 0) >> 4)]!;
    if (b !== undefined) out += ALPHABET[((b & 15) << 2) | ((c ?? 0) >> 6)]!;
    if (c !== undefined) out += ALPHABET[c & 63]!;
  }
  return out;
}

export interface Trip { server: string; verifier: string }

export const startAddress = (server: string, challenge: string) => `${server}/api/auth/oidc/start?app=${challenge}`;

/** What the address the browser came back with says: a code, a refusal's code, or nothing of ours. */
export type Return = { kind: 'code'; code: string } | { kind: 'refused'; error: string } | { kind: 'other' };

export function readReturn(address: string): Return {
  const at = address.indexOf('?');
  if (at < 0 || address.slice(0, at).replace(/\/$/, '') !== SIGNED_IN_ADDRESS) return { kind: 'other' };
  const query = address.slice(at + 1);
  const code = /^code=([A-Za-z0-9_-]{43})$/.exec(query);
  if (code) return { kind: 'code', code: code[1]! };
  const error = /^error=([a-z_]{1,40})$/.exec(query);
  return error ? { kind: 'refused', error: error[1]! } : { kind: 'other' };
}
