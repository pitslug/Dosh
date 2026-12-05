// The version baked into the image (docs/SPEC.md 4.16, docs/DEPLOY.md "Releases"). CI runs it in the image job:
//
//   node .github/scripts/version.mjs
//
// with GITHUB_REF and GITHUB_SHA set and the history and tags fetched (checkout with fetch-depth: 0). It writes
// `version` (the APP_VERSION build arg) and `image_tag` (an extra image tag, empty unless this is a release) to
// GITHUB_OUTPUT, and stops the job with an error for a tag it will not publish.
//
// - A push of the tag vX.Y.Z on a commit on main: version X.Y.Z, image tag X.Y.Z.
// - Any other build: X.Y.Z-dev+<short commit> from the nearest release tag behind it, or 0.0.0-dev+<short commit>
//   when there is none; no image tag of its own (main still gets `latest` and `sha-<short>` from the workflow).
import { execFileSync } from 'node:child_process';
import { appendFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';

const RELEASE = /^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/;
const COMMIT = /^[0-9a-f]{7,40}$/;
const TAG_REF = 'refs/tags/';

/** Strips the v from a release tag, or throws naming the shape a release tag must have. */
function release(tag) {
  if (!RELEASE.test(tag)) throw new Error(`The tag ${JSON.stringify(tag)} is not a release tag: a release tag is vX.Y.Z, for example v0.1.0.`);
  return tag.slice(1);
}

/**
 * The version and extra image tag for one build. `ref` is GITHUB_REF, `sha` the full commit, `latestTag` the nearest
 * release tag behind the commit (`git describe`, null or empty when there is none), `onMain` whether the commit is on main.
 */
export function versionFor({ ref, sha, latestTag, onMain }) {
  if (!COMMIT.test(sha ?? '')) throw new Error('The commit must be a lowercase hexadecimal hash of at least seven characters.');
  if (ref.startsWith(TAG_REF)) {
    const version = release(ref.slice(TAG_REF.length));
    if (!onMain) throw new Error(`The tag v${version} is on a commit that is not on main. Tag the merged commit on main.`);
    return { version, imageTag: version };
  }
  const base = latestTag ? release(latestTag) : '0.0.0';
  return { version: `${base}-dev+${sha.slice(0, 7)}`, imageTag: '' };
}

function git(...args) {
  return execFileSync('git', args, { encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] }).trim();
}

/**
 * The nearest release tag behind HEAD, or null. Only tags exactly vX.Y.Z are candidates, each named to `git describe`
 * by its own name, so a stray tag of another shape (v0.2, v1.0.0-rc1) is passed over rather than stopping every build.
 */
function nearestReleaseTag() {
  const releases = git('tag', '--merged', 'HEAD', '--list', 'v*').split(/\s+/).filter((t) => RELEASE.test(t));
  if (releases.length === 0) return null;
  return git('describe', '--tags', '--abbrev=0', ...releases.flatMap((t) => ['--match', t]), 'HEAD');
}

function isOnMain() {
  try {
    git('merge-base', '--is-ancestor', 'HEAD', 'origin/main');
    return true;
  } catch {
    return false;
  }
}

function main() {
  const ref = process.env.GITHUB_REF ?? '';
  const sha = process.env.GITHUB_SHA ?? git('rev-parse', 'HEAD');
  try {
    const { version, imageTag } = versionFor({ ref, sha, latestTag: nearestReleaseTag(), onMain: isOnMain() });
    if (process.env.GITHUB_OUTPUT) appendFileSync(process.env.GITHUB_OUTPUT, `version=${version}\nimage_tag=${imageTag}\n`);
    console.log(`version=${version}`);
    console.log(`image_tag=${imageTag}`);
  } catch (e) {
    console.log(`::error::${e.message}`);
    process.exit(1);
  }
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) main();
