import { describe, expect, it } from 'vitest';
import { createFixtureApi, type FixtureOptions } from '.';

// The server's words (src/Api/BankFeed/BankFeedEndpoints.cs and PublicAddress.cs), copied here and checked against those
// files on disk below, so a change on either side fails.
const KEYS_EXIST = 'Replacing the keys stops every bank connection made with the old ones until each is made again. A key you pasted into openfeed must be pasted again.';
const KEYS_NOT_KEPT = 'Bank feed keys cannot be made until the server keeps its signing keys. Set DATA_DIR to a kept volume first.';
const KEYS_UNREADABLE = 'The bank feed keys can no longer be read. Set it up again.';
const NOT_PUBLIC = 'This key address is not public, so openfeed cannot reach it. Open Settings through your public address, or paste the public key into openfeed instead.';
const NOT_HTTPS = 'This key address is not HTTPS, so openfeed cannot use it. Open Settings through your public HTTPS address, or paste the public key into openfeed instead.';

/** The two server files, read from disk (Node's types are not in the client's build, hence the casts). */
async function serverSource(): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return ['BankFeedEndpoints.cs', 'PublicAddress.cs'].map((f) => fs.readFileSync(`${cwd}/../Api/BankFeed/${f}`, 'utf8')).join(' ');
}

const admin = (bankFeed?: FixtureOptions['bankFeed']) => createFixtureApi({ signedIn: true, viewer: 'admin', bankFeed });

describe('fixture bank feed', () => {
  it('copies every word from the server’s own source, as one whole string literal there', async () => {
    const source = await serverSource();
    for (const words of [KEYS_EXIST, KEYS_NOT_KEPT, KEYS_UNREADABLE, NOT_PUBLIC, NOT_HTTPS]) {
      expect(source, words).toContain(`"${words}"`);
    }
    for (const code of ['bank_feed_keys_exist', 'bank_feed_keys_not_kept']) expect(source, code).toContain(`"${code}"`);
  });

  it('starts with nothing set, no keys, keys kept, public https addresses and the server’s own words', async () => {
    expect(await admin().getBankFeed()).toEqual({
      keys: 'none', keysInDataDir: true,
      jwksUrl: 'https://budget.example.net/.well-known/jwks.json', jwksText: null, addressWarning: null,
      keysExistQuestion: KEYS_EXIST, keysNotKeptText: KEYS_NOT_KEPT, keysUnreadableText: KEYS_UNREADABLE,
      clientId: '', appId: '', connectReady: false,
    });
  });

  it('seeds each state the section shows', async () => {
    expect(await admin({ keys: 'ready' }).getBankFeed()).toMatchObject({ keys: 'ready' });
    expect(await admin({ keys: 'unreadable' }).getBankFeed()).toMatchObject({ keys: 'unreadable', jwksText: null });
    expect(await admin({ keysInDataDir: false }).getBankFeed()).toMatchObject({ keysInDataDir: false });
    expect(await admin({ address: 'notPublic' }).getBankFeed()).toMatchObject({ addressWarning: NOT_PUBLIC, jwksUrl: 'http://budget/.well-known/jwks.json' });
    expect(await admin({ address: 'notHttps' }).getBankFeed()).toMatchObject({ addressWarning: NOT_HTTPS, jwksUrl: 'http://budget.example.net/.well-known/jwks.json' });
  });

  it('answers the key to paste as a key set of one public key while the keys are ready, and a new one after a replace', async () => {
    const api = admin({ keys: 'ready' });
    const text = (await api.getBankFeed()).jwksText;
    const set = JSON.parse(text ?? '') as { keys: Record<string, string>[] };
    expect(set.keys).toHaveLength(1);
    expect(Object.keys(set.keys[0] ?? {})).toEqual(['kty', 'use', 'alg', 'kid', 'n', 'e']);
    const replaced = await api.makeBankFeedKeys({ replace: true, proof: { password: 'right' } });
    expect(replaced.jwksText).toBeTruthy();
    expect(replaced.jwksText).not.toBe(text);
  });

  it('is for an administrator only, on both routes', async () => {
    const member = createFixtureApi({ signedIn: true, viewer: 'member' });
    await expect(member.getBankFeed()).rejects.toMatchObject({ status: 403 });
    await expect(member.makeBankFeedKeys({ replace: false, proof: { password: 'right' } })).rejects.toMatchObject({ status: 403 });
  });

  it('has no operator write: the privacy notice is not the server’s', () => {
    expect('setBankFeedOperator' in admin()).toBe(false);
  });

  it('makes keys only with a fresh sign-in, refusing first when keys are not kept or already exist', async () => {
    await expect(admin({ keysInDataDir: false }).makeBankFeedKeys({ replace: false }))
      .rejects.toMatchObject({ status: 409, code: 'bank_feed_keys_not_kept', message: KEYS_NOT_KEPT });

    const api = admin();
    await expect(api.makeBankFeedKeys({ replace: false })).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    expect(await api.getBankFeed()).toMatchObject({ keys: 'none' });
    expect(await api.makeBankFeedKeys({ replace: false, proof: { password: 'right' } })).toMatchObject({ keys: 'ready' });

    // Readable keys: asked to replace, before the fresh sign-in.
    await expect(api.makeBankFeedKeys({ replace: false })).rejects.toMatchObject({ status: 409, code: 'bank_feed_keys_exist', message: KEYS_EXIST });
    await expect(api.makeBankFeedKeys({ replace: true })).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    expect(await api.makeBankFeedKeys({ replace: true, proof: { password: 'right' } })).toMatchObject({ keys: 'ready' });
  });

  it('sets up again over unreadable keys without being asked to replace them', async () => {
    expect(await admin({ keys: 'unreadable' }).makeBankFeedKeys({ replace: false, proof: { password: 'right' } })).toMatchObject({ keys: 'ready' });
  });
});
