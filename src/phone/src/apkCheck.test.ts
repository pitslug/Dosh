import { checkArchive, REFUSED, sameApp, type ArchiveCheck, type Signer } from './apkCheck';

// Invented certificates: only whether two are the same matters.
const OURS = 'a1'.repeat(32), OTHER = 'b2'.repeat(32), OLD = 'c3'.repeat(32);
const SELF: Signer = { packageName: 'io.github.pitslug.dosh', certificates: [OURS], history: [OURS] };
const native = (file: Signer | null | Error, self: Signer | Error = SELF): ArchiveCheck => ({
  archive: jest.fn(async () => { if (file instanceof Error) throw file; return file; }),
  self: jest.fn(async () => { if (self instanceof Error) throw self; return self; }),
});

describe('a downloaded file', () => {
  it('is this app when its package name and its certificates are this app\'s', async () => {
    expect(await checkArchive('file:///cache/update/1/a.apk', native({ ...SELF }))).toBe('thisApp');
  });
  it('is not when its package name is another\'s, though the same key signs it', async () => {
    expect(await checkArchive('file:///a.apk', native({ ...SELF, packageName: 'io.github.pitslug.dosh.other' }))).toBe('other');
  });
  it('is not when another key signs it', async () => {
    expect(await checkArchive('file:///a.apk', native({ ...SELF, certificates: [OTHER], history: [OTHER] }))).toBe('other');
  });
  it('is not when another key signs it as well as this app\'s, or this app\'s is one of several', () => {
    expect(sameApp({ ...SELF, certificates: [OURS, OTHER], history: [] }, SELF)).toBe(false);
    expect(sameApp(SELF, { ...SELF, certificates: [OURS, OTHER], history: [] })).toBe(false);
  });
  it('is not when nothing signs it, or nothing is known to sign this app', () => {
    expect(sameApp({ ...SELF, certificates: [], history: [] }, SELF)).toBe(false);
    expect(sameApp({ ...SELF, certificates: [], history: [] }, { ...SELF, certificates: [], history: [] })).toBe(false);
  });
  it('is this app when it is signed by a new key that proves it took over from this app\'s', () => {
    expect(sameApp({ ...SELF, certificates: [OTHER], history: [OURS, OTHER] }, SELF)).toBe(true);
  });
  it('is not when the key it took over from is another\'s, or only an older key of this app\'s', () => {
    expect(sameApp({ ...SELF, certificates: [OTHER], history: [OLD, OTHER] }, SELF)).toBe(false);
    // This app has itself moved on from OLD: a file that proves only OLD is from before, or from someone holding OLD.
    expect(sameApp({ ...SELF, certificates: [OTHER], history: [OLD, OTHER] }, { ...SELF, history: [OLD, OURS] })).toBe(false);
  });
  it('takes no proof of a key taken over from a file with several signers', () => {
    expect(sameApp({ ...SELF, certificates: [OTHER, OLD], history: [OURS] }, SELF)).toBe(false);
  });
  it('cannot be checked when Android cannot read it as an app', async () => {
    expect(await checkArchive('file:///a.apk', native(null))).toBe('unknown');
  });
  it('cannot be checked when the phone cannot say what the file or this app is', async () => {
    expect(await checkArchive('file:///a.apk', native(new Error('NameNotFoundException')))).toBe('unknown');
    expect(await checkArchive('file:///a.apk', native({ ...SELF }, new Error('ReactContextLost')))).toBe('unknown');
  });
  it('cannot be checked when the app has no module to ask, as a build without it would not', async () => {
    expect(await checkArchive('file:///a.apk', null)).toBe('unknown');
    expect(await checkArchive('file:///a.apk')).toBe('unknown'); // none in the tests
  });
  it('says something different when it could not check than when it is another app', () => {
    expect(REFUSED.other).toBe("This download isn't Dosh. It wasn't installed.");
    expect(REFUSED.unknown).toBe("This phone couldn't check the download. It wasn't installed.");
  });
  it('asks about the very file it was given', async () => {
    const check = native({ ...SELF });
    await checkArchive('file:///data/cache/update/2/Dosh-1.4.0.apk', check);
    expect(check.archive).toHaveBeenCalledWith('file:///data/cache/update/2/Dosh-1.4.0.apk');
  });
});
