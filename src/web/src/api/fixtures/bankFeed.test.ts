import { describe, expect, it } from 'vitest';
import { createFixtureApi, type FixtureOptions } from '.';

// The server's words (src/Api/BankFeed/BankFeedEndpoints.cs and PublicAddress.cs), copied here and checked against those
// files on disk below, so a change on either side fails.
const KEYS_EXIST = 'Bank feed keys already exist. Replacing them stops any bank connection made with the old ones until it is made again.';
const KEYS_NOT_KEPT = 'Bank feed keys cannot be made while the signing keys are not being kept in the data directory: they could not be read back after a restart. Set DATA_DIR to a kept volume first.';
const KEYS_UNREADABLE = 'The bank feed keys can no longer be read. Set it up again.';
const MISSING = 'Send both the name and the contact email. To clear them, send both empty.';
const BOTH_OR_NEITHER = 'Fill in both the name and the contact email, or clear both.';
const NAME_TOO_LONG = 'Use a name of at most 100 characters.';
const NAME_CHARACTERS = 'The name cannot hold control or formatting characters.';
const CONTACT_TOO_LONG = 'Use a contact email of at most 254 characters.';
const CONTACT_SHAPE = 'The contact must be an email address, such as alex@example.net.';
const NOT_PUBLIC = 'These addresses are not public. openfeed needs addresses it can reach over HTTPS: open Settings through your public address.';
const NOT_HTTPS = 'These addresses are not HTTPS. openfeed needs addresses it can reach over HTTPS: open Settings through your public address.';

/** The two server files, read from disk (Node's types are not in the client's build, hence the casts). */
async function serverSource(): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return ['BankFeedEndpoints.cs', 'PublicAddress.cs'].map((f) => fs.readFileSync(`${cwd}/../Api/BankFeed/${f}`, 'utf8')).join(' ');
}

const admin = (bankFeed?: FixtureOptions['bankFeed']) => createFixtureApi({ signedIn: true, viewer: 'admin', bankFeed });
const invalid = (message: string) => ({ status: 400, code: 'operator_invalid', message });

describe('fixture bank feed', () => {
  it('copies every word from the server’s own source, as one whole string literal there', async () => {
    const source = await serverSource();
    for (const words of [KEYS_EXIST, KEYS_NOT_KEPT, KEYS_UNREADABLE, MISSING, BOTH_OR_NEITHER, NAME_TOO_LONG, NAME_CHARACTERS,
      CONTACT_TOO_LONG, CONTACT_SHAPE, NOT_PUBLIC, NOT_HTTPS]) {
      expect(source, words).toContain(`"${words}"`);
    }
    for (const code of ['operator_invalid', 'bank_feed_keys_exist', 'bank_feed_keys_not_kept']) expect(source, code).toContain(`"${code}"`);
  });

  it('starts with nothing set, no keys, keys kept, public https addresses and the server’s own words', async () => {
    expect(await admin().getBankFeed()).toEqual({
      operatorName: '', operatorContact: '', privacyLive: false, keys: 'none', keysInDataDir: true,
      privacyUrl: 'https://budget.example.net/privacy', jwksUrl: 'https://budget.example.net/.well-known/jwks.json', addressWarning: null,
      keysExistQuestion: KEYS_EXIST, keysNotKeptText: KEYS_NOT_KEPT, keysUnreadableText: KEYS_UNREADABLE,
      clientId: '', appId: '', connectReady: false,
    });
  });

  it('seeds each state the section shows', async () => {
    expect(await admin({ keys: 'ready', operatorName: 'Alex Example', operatorContact: 'alex@example.net' }).getBankFeed())
      .toMatchObject({ keys: 'ready', privacyLive: true, operatorName: 'Alex Example' });
    expect(await admin({ keys: 'unreadable' }).getBankFeed()).toMatchObject({ keys: 'unreadable' });
    expect(await admin({ keysInDataDir: false }).getBankFeed()).toMatchObject({ keysInDataDir: false });
    expect(await admin({ address: 'notPublic' }).getBankFeed()).toMatchObject({ addressWarning: NOT_PUBLIC, privacyUrl: 'http://budget/privacy' });
    expect(await admin({ address: 'notHttps' }).getBankFeed()).toMatchObject({ addressWarning: NOT_HTTPS, privacyUrl: 'http://budget.example.net/privacy' });
  });

  it('is for an administrator only, on all three routes', async () => {
    const member = createFixtureApi({ signedIn: true, viewer: 'member' });
    await expect(member.getBankFeed()).rejects.toMatchObject({ status: 403 });
    await expect(member.setBankFeedOperator({ operatorName: 'A', operatorContact: 'a@example.net' })).rejects.toMatchObject({ status: 403 });
    await expect(member.makeBankFeedKeys({ replace: false, currentPassword: 'right' })).rejects.toMatchObject({ status: 403 });
  });

  it('saves the operator trimmed, publishes the notice, and clears both with two empty values', async () => {
    const api = admin();
    expect(await api.setBankFeedOperator({ operatorName: '  Alex Example ', operatorContact: ' alex@example.net ' }))
      .toMatchObject({ operatorName: 'Alex Example', operatorContact: 'alex@example.net', privacyLive: true });
    expect(await api.setBankFeedOperator({ operatorName: ' ', operatorContact: '' }))
      .toMatchObject({ operatorName: '', operatorContact: '', privacyLive: false });
  });

  it('refuses the operator with the server’s code and words, in the server’s order', async () => {
    const api = admin();
    const put = (operatorName: unknown, operatorContact: unknown) =>
      api.setBankFeedOperator({ operatorName, operatorContact } as { operatorName: string; operatorContact: string });
    await expect(put(null, 'a@example.net')).rejects.toMatchObject(invalid(MISSING));
    await expect(put('Alex', undefined)).rejects.toMatchObject(invalid(MISSING));
    await expect(put('Alex', '')).rejects.toMatchObject(invalid(BOTH_OR_NEITHER));
    await expect(put('', 'a@example.net')).rejects.toMatchObject(invalid(BOTH_OR_NEITHER));
    await expect(put('x'.repeat(101), 'a@example.net')).rejects.toMatchObject(invalid(NAME_TOO_LONG));
    await expect(put('Al\u202Eex', 'a@example.net')).rejects.toMatchObject(invalid(NAME_CHARACTERS));
    await expect(put('Alex', `${'a'.repeat(250)}@b.cd`)).rejects.toMatchObject(invalid(CONTACT_TOO_LONG));
    for (const bad of ['alex', 'alex@', '@example.net', 'a@b@example.net', 'alex@example', 'alex@.net', 'al ex@example.net']) {
      await expect(put('Alex', bad)).rejects.toMatchObject(invalid(CONTACT_SHAPE));
    }
    expect(await api.getBankFeed()).toMatchObject({ operatorName: '', privacyLive: false });
  });

  it('makes keys only with a fresh sign-in, refusing first when keys are not kept or already exist', async () => {
    await expect(admin({ keysInDataDir: false }).makeBankFeedKeys({ replace: false }))
      .rejects.toMatchObject({ status: 409, code: 'bank_feed_keys_not_kept', message: KEYS_NOT_KEPT });

    const api = admin();
    await expect(api.makeBankFeedKeys({ replace: false })).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    expect(await api.getBankFeed()).toMatchObject({ keys: 'none' });
    expect(await api.makeBankFeedKeys({ replace: false, currentPassword: 'right' })).toMatchObject({ keys: 'ready' });

    // Readable keys: asked to replace, before the fresh sign-in.
    await expect(api.makeBankFeedKeys({ replace: false })).rejects.toMatchObject({ status: 409, code: 'bank_feed_keys_exist', message: KEYS_EXIST });
    await expect(api.makeBankFeedKeys({ replace: true })).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    expect(await api.makeBankFeedKeys({ replace: true, currentPassword: 'right' })).toMatchObject({ keys: 'ready' });
  });

  it('sets up again over unreadable keys without being asked to replace them', async () => {
    expect(await admin({ keys: 'unreadable' }).makeBankFeedKeys({ replace: false, currentPassword: 'right' })).toMatchObject({ keys: 'ready' });
  });
});
