import { isThisApp, sameApp, type ArchiveCheck, type Signer } from './apkCheck';

// Invented certificates: only whether two are the same matters.
const OURS = 'a1'.repeat(32), OTHER = 'b2'.repeat(32);
const SELF: Signer = { packageName: 'io.github.pitslug.dosh', certificates: [OURS] };
const native = (file: Signer | null | Error, self: Signer | Error = SELF): ArchiveCheck => ({
  archive: jest.fn(async () => { if (file instanceof Error) throw file; return file; }),
  self: jest.fn(async () => { if (self instanceof Error) throw self; return self; }),
});

describe('a downloaded file', () => {
  it('is this app when its package name and its certificates are this app\'s', async () => {
    expect(await isThisApp('file:///cache/update/1/a.apk', native({ ...SELF }))).toBe(true);
  });
  it('is not when its package name is another\'s, though the same key signs it', async () => {
    expect(await isThisApp('file:///a.apk', native({ packageName: 'io.github.pitslug.dosh.other', certificates: [OURS] }))).toBe(false);
  });
  it('is not when another key signs it', async () => {
    expect(await isThisApp('file:///a.apk', native({ ...SELF, certificates: [OTHER] }))).toBe(false);
  });
  it('is not when another key signs it as well as this app\'s, or this app\'s is one of several', () => {
    expect(sameApp({ ...SELF, certificates: [OURS, OTHER] }, SELF)).toBe(false);
    expect(sameApp(SELF, { ...SELF, certificates: [OURS, OTHER] })).toBe(false);
  });
  it('is not when nothing signs it, or nothing is known to sign this app', () => {
    expect(sameApp({ ...SELF, certificates: [] }, SELF)).toBe(false);
    expect(sameApp({ ...SELF, certificates: [] }, { ...SELF, certificates: [] })).toBe(false);
  });
  it('is not when Android cannot read it as an app', async () => {
    expect(await isThisApp('file:///a.apk', native(null))).toBe(false);
  });
  it('is not when the phone cannot say what the file or this app is', async () => {
    expect(await isThisApp('file:///a.apk', native(new Error('NameNotFoundException')))).toBe(false);
    expect(await isThisApp('file:///a.apk', native({ ...SELF }, new Error('ReactContextLost')))).toBe(false);
  });
  it('is not when the app has no module to ask, as a build without it would not', async () => {
    expect(await isThisApp('file:///a.apk', null)).toBe(false);
    expect(await isThisApp('file:///a.apk')).toBe(false); // none in the tests
  });
  it('asks about the very file it was given', async () => {
    const check = native({ ...SELF });
    await isThisApp('file:///data/cache/update/2/Dosh-1.4.0.apk', check);
    expect(check.archive).toHaveBeenCalledWith('file:///data/cache/update/2/Dosh-1.4.0.apk');
  });
});
