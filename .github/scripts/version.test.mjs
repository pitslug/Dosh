// Tests for version.mjs, run by CI with `node --test .github/scripts/version.test.mjs` (Node's own runner, no packages).
import { test, before, after } from 'node:test';
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { versionFor, nearestReleaseTag, releaseTags, isOnMain, publishedState, testVersionFor, androidCode } from './version.mjs';

const sha = '84f0219c3a5b7d9e1f2a4c6e8b0d2f4a6c8e0b1d';

test('a release tag vX.Y.Z on main gives version X.Y.Z and image tag X.Y.Z', () => {
  assert.deepEqual(versionFor({ ref: 'refs/tags/v1.2.3', sha, latest: { tag: 'v1.2.3', since: 0 }, onMain: true }), { version: '1.2.3', imageTag: '1.2.3' });
  assert.deepEqual(versionFor({ ref: 'refs/tags/v0.1.0', sha, latest: null, onMain: true }), { version: '0.1.0', imageTag: '0.1.0' });
  assert.deepEqual(versionFor({ ref: 'refs/tags/v10.20.30', sha, latest: null, onMain: true }), { version: '10.20.30', imageTag: '10.20.30' });
});

test('a release tag on a commit that is not on main is refused, so no unreviewed image is published', () => {
  assert.throws(() => versionFor({ ref: 'refs/tags/v1.2.3', sha, latest: { tag: 'v1.2.3', since: 0 }, onMain: false }), /not on main/);
});

test('a release tag must be above every other release tag, so latest never moves back to an older version', () => {
  const ok = (tags) => versionFor({ ref: 'refs/tags/v1.3.1', sha, latest: { tag: 'v1.3.1', since: 0 }, onMain: true, tags });
  assert.deepEqual(ok(['v1.3.0', 'v1.2.9', 'v0.99.99', 'v1.3.1']), { version: '1.3.1', imageTag: '1.3.1' });
  assert.deepEqual(ok([]), { version: '1.3.1', imageTag: '1.3.1' });
  // Tags of other shapes are never releases, whatever they would sort as.
  assert.deepEqual(ok(['v9', 'v2.0.0-rc1', '2.0.0', 'v1.3.2-test.4', '1.3.2-test.4']), { version: '1.3.1', imageTag: '1.3.1' });
  for (const newer of ['v1.3.2', 'v1.4.0', 'v2.0.0', 'v1.10.0', 'v1.3.10']) {
    assert.throws(() => ok(['v1.3.0', newer]), new RegExp(`${newer.replace(/\./g, '\\.')}.*newer`), newer);
  }
  // Numbers are compared as numbers, not text: 1.3.1 is above 1.2.10 and 1.10.0 is above it.
  assert.deepEqual(ok(['v1.2.10', 'v0.10.0']), { version: '1.3.1', imageTag: '1.3.1' });
});

test('the newest-release check is for release tags only: a build of main or a pull request is never refused by a later tag', () => {
  assert.deepEqual(versionFor({ ref: 'refs/heads/main', sha, latest: { tag: 'v1.2.3', since: 5 }, onMain: true, tags: ['v9.0.0'] }), { version: '1.2.4-dev.5+84f0219', imageTag: '' });
});

test('a tag that is not exactly vX.Y.Z is refused rather than published under a wrong version', () => {
  for (const tag of ['v1.2', 'v1.2.3.4', '1.2.3', 'v1.2.3-rc1', 'v01.2.3', 'v1.02.3', 'v1.2.3+x', 'vx.y.z', 'V1.2.3', 'v1.2.3 ']) {
    assert.throws(() => versionFor({ ref: `refs/tags/${tag}`, sha, latest: null, onMain: true }), /vX\.Y\.Z/, tag);
  }
});

test('an untagged commit after a release is the next patch, dev and the commits since, so it sorts above the release it follows', () => {
  assert.deepEqual(versionFor({ ref: 'refs/heads/main', sha, latest: { tag: 'v1.2.3', since: 5 }, onMain: true }), { version: '1.2.4-dev.5+84f0219', imageTag: '' });
  assert.deepEqual(versionFor({ ref: 'refs/heads/main', sha, latest: { tag: 'v0.1.9', since: 1 }, onMain: true }), { version: '0.1.10-dev.1+84f0219', imageTag: '' });
  // A pull request build too, whatever its branch.
  assert.deepEqual(versionFor({ ref: 'refs/pull/7/merge', sha, latest: { tag: 'v0.1.0', since: 12 }, onMain: false }), { version: '0.1.1-dev.12+84f0219', imageTag: '' });
});

test('with no release tag at all an untagged build reports 0.0.0-dev+ the short commit', () => {
  assert.deepEqual(versionFor({ ref: 'refs/heads/main', sha, latest: null, onMain: true }), { version: '0.0.0-dev+84f0219', imageTag: '' });
});

test('a nearest tag that is not exactly vX.Y.Z, or a count that is not a whole number, stops an untagged build', () => {
  assert.throws(() => versionFor({ ref: 'refs/heads/main', sha, latest: { tag: 'v1.2', since: 1 }, onMain: true }), /vX\.Y\.Z/);
  assert.throws(() => versionFor({ ref: 'refs/heads/main', sha, latest: { tag: 'v1.2.3', since: -1 }, onMain: true }), /commits since/);
  assert.throws(() => versionFor({ ref: 'refs/heads/main', sha, latest: { tag: 'v1.2.3', since: 1.5 }, onMain: true }), /commits since/);
});

test('a commit that is not a hexadecimal hash of at least seven characters is refused', () => {
  for (const bad of ['', 'abc12', 'not-a-commit-hash', '84F0219']) {
    assert.throws(() => versionFor({ ref: 'refs/heads/main', sha: bad, latest: { tag: 'v1.2.3', since: 1 }, onMain: true }), /commit/, bad);
  }
});

// The image job's check before a release build: `docker manifest inspect`'s exit code and output, classified.
test('a registry that answers the manifest means the version is already published', () => {
  assert.equal(publishedState(0, '{"schemaVersion": 2}'), 'present');
  assert.equal(publishedState(0, ''), 'present');
});

test('only the registry saying there is no such manifest means the version is not published', () => {
  assert.equal(publishedState(1, 'no such manifest: ghcr.io/pitslug/dosh:0.1.0'), 'absent');
  assert.equal(publishedState(1, 'manifest unknown: manifest unknown'), 'absent');
});

test('any other failure to look is unknown, never absent, so a version cannot be published over by mistake', () => {
  for (const output of ['denied: permission_denied: read_package', 'unauthorized: authentication required', '',
    'Get "https://ghcr.io/v2/": dial tcp: i/o timeout', 'error: manifest is not a known kind', 'unknown manifest list']) {
    assert.equal(publishedState(1, output), 'unknown', output);
  }
  assert.equal(publishedState(125, ''), 'unknown');
});

// The git half, in a throwaway repository: main has c1 (v1.0.0), c2 (v1.1.0), c3 (v1.1 and v1.2.0-rc1, neither a
// release), c4; a branch `side` off c4 has b1, which main merges with a merge commit m; a branch `stray` off c4 has s1,
// never merged.
let repo;
let commits;
const git = (...args) => execFileSync('git', ['-c', 'user.email=t@example.test', '-c', 'user.name=t', '-c', 'commit.gpgsign=false', '-c', 'tag.gpgsign=false', ...args],
  { cwd: repo, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] }).trim();
const commit = (message) => { git('commit', '-q', '--allow-empty', '-m', message); return git('rev-parse', 'HEAD'); };

before(() => {
  repo = mkdtempSync(join(tmpdir(), 'version-test-'));
  git('init', '-q', '-b', 'main');
  commits = {};
  commits.c1 = commit('c1'); git('tag', 'v1.0.0');
  commits.c2 = commit('c2'); git('tag', 'v1.1.0');
  commits.c3 = commit('c3'); git('tag', 'v1.1'); git('tag', 'v1.2.0-rc1');
  commits.c4 = commit('c4');
  git('checkout', '-q', '-b', 'side');
  commits.b1 = commit('b1');
  git('checkout', '-q', '-b', 'stray', commits.c4);
  commits.s1 = commit('s1');
  git('checkout', '-q', 'main');
  git('merge', '-q', '--no-ff', '-m', 'm', 'side');
  commits.m = git('rev-parse', 'HEAD');
});

after(() => rmSync(repo, { recursive: true, force: true }));

test('the nearest tag that is exactly vX.Y.Z wins, with the commits since it; other shapes nearer are passed over', () => {
  git('checkout', '-q', commits.c4);
  assert.deepEqual(nearestReleaseTag(repo), { tag: 'v1.1.0', since: 2 });
  git('checkout', '-q', commits.c2);
  assert.deepEqual(nearestReleaseTag(repo), { tag: 'v1.1.0', since: 0 });
});

test('every tag that is exactly vX.Y.Z is a release tag, wherever it is in the history', () => {
  git('checkout', '-q', commits.c1);
  assert.deepEqual(releaseTags(repo).sort(), ['v1.0.0', 'v1.1.0']);
});

test('a commit with no release tag behind it has none', () => {
  git('checkout', '-q', '--orphan', 'bare');
  commit('orphan');
  assert.equal(nearestReleaseTag(repo), null);
});

test('a commit only on a branch off main is not on main, and a merge commit on main is', () => {
  git('checkout', '-q', commits.s1);
  assert.equal(isOnMain(repo, 'main'), false);
  git('checkout', '-q', commits.m);
  assert.equal(isOnMain(repo, 'main'), true);
  git('checkout', '-q', commits.c1);
  assert.equal(isOnMain(repo, 'main'), true);
});

test('a Windows test build is the next patch, test and the run number, so it sorts above the release it follows and below the next', () => {
  assert.equal(testVersionFor({ latest: { tag: 'v0.11.1', since: 7 }, runNumber: 42 }), '0.11.2-test.42');
  assert.equal(testVersionFor({ latest: { tag: 'v1.0.0', since: 0 }, runNumber: 1 }), '1.0.1-test.1');
  assert.equal(testVersionFor({ latest: null, runNumber: 3 }), '0.0.1-test.3');
});

test('a test build version never carries build metadata, which update ordering ignores', () => {
  assert.ok(!testVersionFor({ latest: { tag: 'v0.11.1', since: 2 }, runNumber: 9 }).includes('+'));
});

test('a run number that is not a positive whole number, or a nearest tag of another shape, stops a test build', () => {
  for (const runNumber of [0, -1, 1.5, NaN, '7', undefined]) {
    assert.throws(() => testVersionFor({ latest: { tag: 'v1.0.0', since: 0 }, runNumber }), /run number/, String(runNumber));
  }
  assert.throws(() => testVersionFor({ latest: { tag: 'v1.0', since: 0 }, runNumber: 1 }), /vX\.Y\.Z/);
});

test('Android sees each test build as above the last release and below its own, in the order they were made', () => {
  const order = ['1.1.9', '1.2.0-test.1', '1.2.0-test.98', '1.2.0', '1.2.1-test.99', '1.2.1-test.998', '1.2.1', '1.3.0', '1.99.99', '2.0.0'].map(androidCode);
  assert.deepEqual([...order].sort((a, b) => a - b), order);
  assert.equal(new Set(order).size, order.length);
  assert.equal(androidCode('1.2.0'), 10_200_999);
  assert.equal(androidCode('1.2.1-test.7'), 10_201_007);
});

test("a pull request's build is 1, and a version Android cannot number is refused", () => {
  assert.equal(androidCode('1.2.1-dev.4+abc1234'), 1);
  for (const v of ['1.100.0', '1.0.100', '1.0.1-test.999', '1.0.1-test.0', '201.0.0']) assert.throws(() => androidCode(v), /cannot number/, v);
  assert.ok(androidCode('200.99.99') <= 2_100_000_000); // the most Android takes
});
