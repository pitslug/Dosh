import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { APP_ID, SIGNED_IN_ADDRESS } from './appId';
import { base64Url, readReturn, startAddress } from './handover';
import config from '../app.json';

const CODE = 'A'.repeat(42) + '_';

describe('the handover from the browser', () => {
  it('writes bytes as unpadded base64url, as the server reads them', () => {
    for (const n of [0, 1, 2, 3, 31, 32]) {
      const bytes = createHash('sha512').update(String(n)).digest().subarray(0, n);
      expect(base64Url(new Uint8Array(bytes))).toBe(Buffer.from(bytes).toString('base64url'));
    }
    expect(base64Url(new Uint8Array(32))).toHaveLength(43);
  });
  it('starts the trip at the server with the challenge and nothing else', () => {
    expect(startAddress('https://a.example/x', 'abc')).toBe('https://a.example/x/api/auth/oidc/start?app=abc');
  });
  it('reads a code or a refusal from the app\'s own address only', () => {
    expect(readReturn(`${SIGNED_IN_ADDRESS}?code=${CODE}`)).toEqual({ kind: 'code', code: CODE });
    expect(readReturn(`${SIGNED_IN_ADDRESS}/?code=${CODE}`)).toEqual({ kind: 'code', code: CODE });
    expect(readReturn(`${SIGNED_IN_ADDRESS}?error=oidc_failed`)).toEqual({ kind: 'refused', error: 'oidc_failed' });
  });
  it('ignores anything else sent to it', () => {
    for (const bad of ['', SIGNED_IN_ADDRESS, `${SIGNED_IN_ADDRESS}?code=short`, `${SIGNED_IN_ADDRESS}?code=${CODE}&code=${CODE}`, `${SIGNED_IN_ADDRESS}?error=<b>`,
      `${APP_ID}://other?code=${CODE}`, `https://evil.example/signed-in?code=${CODE}`, `${SIGNED_IN_ADDRESS}.evil?code=${CODE}`]) expect(readReturn(bad)).toEqual({ kind: 'other' });
  });
  it('uses the one name Android knows the app by, everywhere it is written', () => {
    expect(config.expo.scheme).toBe(APP_ID);
    expect(config.expo.android.package).toBe(APP_ID);
    const server = readFileSync(join(__dirname, '../../Api/Auth/AppSignInCodes.cs'), 'utf8');
    expect(/const string Id = "([^"]+)"/.exec(server)?.[1]).toBe(APP_ID);
    expect(/const string SignedIn = Id \+ "([^"]+)"/.exec(server)?.[1]).toBe(SIGNED_IN_ADDRESS.slice(APP_ID.length));
  });
});
