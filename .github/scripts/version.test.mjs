// Tests for version.mjs, run by CI with `node --test .github/scripts/version.test.mjs` (Node's own runner, no packages).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { versionFor } from './version.mjs';

const sha = '84f0219c3a5b7d9e1f2a4c6e8b0d2f4a6c8e0b1d';

test('a release tag vX.Y.Z on main gives version X.Y.Z and image tag X.Y.Z', () => {
  assert.deepEqual(versionFor({ ref: 'refs/tags/v1.2.3', sha, latestTag: 'v1.2.3', onMain: true }), { version: '1.2.3', imageTag: '1.2.3' });
  assert.deepEqual(versionFor({ ref: 'refs/tags/v0.1.0', sha, latestTag: 'v0.1.0', onMain: true }), { version: '0.1.0', imageTag: '0.1.0' });
  assert.deepEqual(versionFor({ ref: 'refs/tags/v10.20.30', sha, latestTag: 'v10.20.30', onMain: true }), { version: '10.20.30', imageTag: '10.20.30' });
});

test('a release tag on a commit that is not on main is refused, so no unreviewed image is published', () => {
  assert.throws(() => versionFor({ ref: 'refs/tags/v1.2.3', sha, latestTag: 'v1.2.3', onMain: false }), /not on main/);
});

test('a tag that is not exactly vX.Y.Z is refused rather than published under a wrong version', () => {
  for (const tag of ['v1.2', 'v1.2.3.4', '1.2.3', 'v1.2.3-rc1', 'v01.2.3', 'v1.02.3', 'v1.2.3+x', 'vx.y.z', 'V1.2.3', 'v1.2.3 ']) {
    assert.throws(() => versionFor({ ref: `refs/tags/${tag}`, sha, latestTag: null, onMain: true }), /vX\.Y\.Z/, tag);
  }
});

test('an untagged commit after a release reports X.Y.Z-dev+ the short commit, with no image tag of its own', () => {
  assert.deepEqual(versionFor({ ref: 'refs/heads/main', sha, latestTag: 'v1.2.3', onMain: true }), { version: '1.2.3-dev+84f0219', imageTag: '' });
  // A pull request build too, whatever its branch.
  assert.deepEqual(versionFor({ ref: 'refs/pull/7/merge', sha, latestTag: 'v0.1.0', onMain: false }), { version: '0.1.0-dev+84f0219', imageTag: '' });
});

test('with no release tag at all an untagged build reports 0.0.0-dev+ the short commit', () => {
  assert.deepEqual(versionFor({ ref: 'refs/heads/main', sha, latestTag: null, onMain: true }), { version: '0.0.0-dev+84f0219', imageTag: '' });
  assert.deepEqual(versionFor({ ref: 'refs/heads/main', sha, latestTag: '', onMain: true }), { version: '0.0.0-dev+84f0219', imageTag: '' });
});

test('a latest tag that is not exactly vX.Y.Z stops an untagged build rather than reporting a wrong version', () => {
  assert.throws(() => versionFor({ ref: 'refs/heads/main', sha, latestTag: 'v1.2', onMain: true }), /vX\.Y\.Z/);
});

test('a commit that is not a hexadecimal hash of at least seven characters is refused', () => {
  for (const bad of ['', 'abc12', 'not-a-commit-hash', '84F0219']) {
    assert.throws(() => versionFor({ ref: 'refs/heads/main', sha: bad, latestTag: 'v1.2.3', onMain: true }), /commit/, bad);
  }
});
