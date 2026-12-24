// Tests for release-files.mjs, run in CI's Web client job: node --test .github/scripts/release-files.test.mjs
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { basename, join } from 'node:path';
import { afterEach, beforeEach, test } from 'node:test';
import { releaseFiles } from './release-files.mjs';

const version = '1.6.0';
const full = `Dosh-${version}-full.nupkg`;
const delta = `Dosh-${version}-delta.nupkg`;
const setup = `Dosh-${version}-Setup.exe`;
const apk = `Dosh-${version}.apk`;
const sha = (kind, text) => createHash(kind).update(text).digest('hex');

let root, windows, phone;
beforeEach(() => {
  root = mkdtempSync(join(tmpdir(), 'release-files-'));
  windows = join(root, 'windows');
  phone = join(root, 'phone');
  mkdirSync(windows);
  mkdirSync(phone);
  writeFileSync(join(windows, setup), 'setup');
  writeFileSync(join(windows, full), 'package');
  feed([entry(full, 'package', 'Full')]);
  // Velopack starts RELEASES with a byte order mark.
  writeFileSync(join(windows, 'RELEASES'), `\uFEFF${sha('sha1', 'package').toUpperCase()} ${full} 7`);
  writeFileSync(join(phone, apk), 'app');
});
afterEach(() => rmSync(root, { recursive: true, force: true }));

const entry = (name, text, type) => ({
  PackageId: 'Dosh', Version: version, Type: type, FileName: name, SHA256: sha('sha256', text).toUpperCase(), Size: text.length,
});
const feed = (assets) => writeFileSync(join(windows, 'releases.win.json'), JSON.stringify({ Assets: assets }));
const windowsOnly = () => releaseFiles({ version, windows });
const withApp = (hash = sha('sha256', 'app')) => releaseFiles({ version, windows, phone, apkSha256: hash });
const names = (files) => files.map((f) => basename(f)).sort();

test('the four Windows files, and nothing else', () => {
  assert.deepEqual(names(windowsOnly()), [setup, full, 'RELEASES', 'releases.win.json'].sort());
});

test('a delta package of this version comes along', () => {
  writeFileSync(join(windows, delta), 'delta');
  feed([entry(full, 'package', 'Full'), entry(delta, 'delta', 'Delta')]);
  assert.ok(names(windowsOnly()).includes(delta));
});

test('the Android app comes along when its hash is the signing job\'s', () => {
  assert.ok(names(withApp()).includes(apk));
});

for (const missing of [setup, full, 'RELEASES', 'releases.win.json']) {
  test(`a missing file is refused: ${missing}`, () => {
    rmSync(join(windows, missing));
    assert.throws(windowsOnly, new RegExp(`${missing.replaceAll('.', '\\.')} is missing`));
  });
}

test('a file nobody expects is refused', () => {
  writeFileSync(join(windows, 'Dosh-9.9.9-Setup.exe'), 'setup');
  assert.throws(windowsOnly, /Dosh-9\.9\.9-Setup\.exe is not a file of this release/);
});

test('a delta package of another version is refused', () => {
  writeFileSync(join(windows, 'Dosh-9.9.9-delta.nupkg'), 'delta');
  assert.throws(windowsOnly, /Dosh-9\.9\.9-delta\.nupkg is not a file of this release/);
});

test('a folder under an expected name is refused', () => {
  rmSync(join(windows, setup));
  mkdirSync(join(windows, setup));
  assert.throws(windowsOnly, /is not a plain file/);
});

test('an update feed for another version is refused', () => {
  feed([{ ...entry(full, 'package', 'Full'), Version: '9.9.9' }]);
  assert.throws(windowsOnly, /releases\.win\.json names version 9\.9\.9/);
});

test('an update feed for another package is refused', () => {
  feed([{ ...entry(full, 'package', 'Full'), PackageId: 'Other' }]);
  assert.throws(windowsOnly, /releases\.win\.json names the package Other/);
});

test('an update feed naming a file that is not here is refused', () => {
  feed([entry(full, 'package', 'Full'), entry(delta, 'delta', 'Delta')]);
  assert.throws(windowsOnly, /releases\.win\.json names Dosh-1\.6\.0-delta\.nupkg/);
});

test('an update feed whose hash is not the file\'s is refused', () => {
  feed([entry(full, 'another', 'Full')]);
  assert.throws(windowsOnly, /is not the file releases\.win\.json describes/);
});

test('an update feed without the full package is refused', () => {
  feed([]);
  assert.throws(windowsOnly, /releases\.win\.json does not name Dosh-1\.6\.0-full\.nupkg/);
});

test('an update feed that is not JSON is refused', () => {
  writeFileSync(join(windows, 'releases.win.json'), 'no');
  assert.throws(windowsOnly, /releases\.win\.json could not be read/);
});

test('a RELEASES line for another file is refused', () => {
  writeFileSync(join(windows, 'RELEASES'), `${sha('sha1', 'package')} Dosh-9.9.9-full.nupkg 7`);
  assert.throws(windowsOnly, /RELEASES names Dosh-9\.9\.9-full\.nupkg/);
});

test('an Android app that is not the one the signing job signed is refused', () => {
  assert.throws(() => withApp(sha('sha256', 'another')), /is not the app the signing job signed/);
});

test('an Android app with no hash from the signing job is refused', () => {
  assert.throws(() => withApp(''), /gave no SHA-256/);
});

test('an Android app of another version is refused', () => {
  writeFileSync(join(phone, 'Dosh-9.9.9.apk'), 'app');
  assert.throws(() => withApp(), /Dosh-9\.9\.9\.apk is not a file of this release/);
});

test('a version of any other shape is refused', () => {
  assert.throws(() => releaseFiles({ version: '../1.6.0', windows }), /not a version/);
});

// The publishing job must run nobody else's code, and the building one must hold no write token.
test('windows-release.yml keeps its write token away from everything it builds with', () => {
  const text = readFileSync(new URL('../workflows/windows-release.yml', import.meta.url), 'utf8');
  const [, build, publish] = text.split(/^  (?:build|publish):$/m);
  assert.ok(build && publish);
  const code = (job) => job.split('\n').filter((line) => !/^\s*#/.test(line)).join('\n');
  assert.doesNotMatch(code(build), /contents: write|secrets\./);
  assert.match(code(build), /contents: read/);
  assert.match(code(publish), /contents: write/);
  assert.doesNotMatch(code(publish), /\b(npm|npx|dotnet|vpk|pwsh|setup-node|setup-dotnet)\b/);
  assert.deepEqual([...code(publish).matchAll(/uses: ([^@\s]+)/g)].map((m) => m[1]).filter((a) => !a.startsWith('actions/')), []);
});
