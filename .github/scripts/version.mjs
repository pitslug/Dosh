// The version baked into the image (docs/SPEC.md 4.16, docs/DEPLOY.md "Releases"). CI runs it in the image job:
//
//   node .github/scripts/version.mjs
//
// with GITHUB_REF and GITHUB_SHA set and the history and tags fetched (checkout with fetch-depth: 0). It writes
// `version` (the APP_VERSION build arg) and `image_tag` (an extra image tag, empty unless this is a release) to
// GITHUB_OUTPUT, and stops the job with an error for a tag it will not publish.
//
// - A push of the tag vX.Y.Z on a commit on main, above every other release tag: version X.Y.Z, image tag X.Y.Z (and
//   the workflow moves `latest` to it, so a tag below the newest release is refused rather than moving it back).
// - Any other build: X.Y.(Z+1)-dev.<n>+<short commit>, where vX.Y.Z is the nearest release tag behind it and n the
//   commits since that tag, so it sorts above the release it follows and below the next one; 0.0.0-dev+<short commit>
//   when there is no release tag at all (below the first release, which is all a build before it needs). No image tag
//   of its own (main still gets `latest` and `sha-<short>` from the workflow).
//
// `node .github/scripts/version.mjs test` (the Windows test build workflow, with GITHUB_RUN_NUMBER set) writes only
// `version`: X.Y.(Z+1)-test.<run number> after the nearest release tag vX.Y.Z (docs/SPEC.md 4.35).
import { execFileSync } from 'node:child_process';
import { appendFileSync, readFileSync, writeFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';

const RELEASE = /^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/;
const COMMIT = /^[0-9a-f]{7,40}$/;
const TAG_REF = 'refs/tags/';

/** The three numbers of a release tag, or throws naming the shape a release tag must have. */
function release(tag) {
  const m = RELEASE.exec(tag);
  if (!m) throw new Error(`The tag ${JSON.stringify(tag)} is not a release tag: a release tag is vX.Y.Z, for example v0.1.0.`);
  return [Number(m[1]), Number(m[2]), Number(m[3])];
}

/** Whether release `a` (three numbers) is above release `b`, comparing the numbers, never the text. */
function above(a, b) {
  for (let i = 0; i < 3; i++) if (a[i] !== b[i]) return a[i] > b[i];
  return false;
}

/**
 * The version and extra image tag for one build. `ref` is GITHUB_REF, `sha` the full commit, `latest` the nearest
 * release tag behind the commit and the commits since it (`{ tag, since }`, null when there is none), `onMain` whether
 * the commit is on main, `tags` every tag in the repository (only those exactly vX.Y.Z count as releases): a release
 * tag must be above every other release tag, because its image becomes `latest`.
 */
export function versionFor({ ref, sha, latest, onMain, tags = [] }) {
  if (!COMMIT.test(sha ?? '')) throw new Error('The commit must be a lowercase hexadecimal hash of at least seven characters.');
  if (ref.startsWith(TAG_REF)) {
    const tag = ref.slice(TAG_REF.length), numbers = release(tag), version = numbers.join('.');
    if (!onMain) throw new Error(`The tag v${version} is on a commit that is not on main. Tag the merged commit on main.`);
    const newer = tags.filter((t) => t !== tag && RELEASE.test(t) && !above(numbers, release(t)));
    if (newer.length > 0) {
      throw new Error(`The release tag ${newer.join(', ')} is the same as or newer than v${version}: a release becomes latest, so it must be above every other release. Tag a higher version.`);
    }
    return { version, imageTag: version };
  }
  const short = sha.slice(0, 7);
  if (!latest) return { version: `0.0.0-dev+${short}`, imageTag: '' };
  const [x, y, z] = release(latest.tag);
  if (!Number.isInteger(latest.since) || latest.since < 0) throw new Error('The commits since the release tag must be a whole number.');
  return { version: `${x}.${y}.${z + 1}-dev.${latest.since}+${short}`, imageTag: '' };
}

/**
 * The version of a Windows test build (docs/SPEC.md 4.16, 4.35): X.Y.(Z+1)-test.<run number>, where vX.Y.Z is the nearest
 * release tag behind the commit (0.0.1-test.<n> when there is none) and the run number is the workflow's own, so test
 * builds from any branch sort in the order they were made, above the release they follow and below the next. No build
 * metadata, which update ordering ignores.
 */
export function testVersionFor({ latest, runNumber }) {
  if (!Number.isInteger(runNumber) || runNumber < 1) throw new Error('The run number must be a whole number of at least 1.');
  const [x, y, z] = latest ? release(latest.tag) : [0, 0, 0];
  return `${x}.${y}.${z + 1}-test.${runNumber}`;
}

/**
 * Android's own whole number for a version (docs/SPEC.md 4.41): it installs an update only when this is higher. A release ends
 * in 999 and a test build in its run number, so a test build sorts above the last release and below its own. Anything else (a
 * pull request's build, which nobody installs) is 1.
 */
export function androidCode(version) {
  const m = /^(\d+)\.(\d+)\.(\d+)(?:-test\.(\d+))?$/.exec(version);
  if (!m) return 1;
  const [x, y, z] = m.slice(1, 4).map(Number), last = m[4] === undefined ? 999 : Number(m[4]);
  if (y > 99 || z > 99 || x > 200) throw new Error(`Android cannot number ${version}: the second and third parts go to 99.`);
  if (m[4] !== undefined && (last < 1 || last > 998)) throw new Error(`Android cannot number ${version}: a test build's number goes from 1 to 998.`);
  return x * 10_000_000 + y * 100_000 + z * 1_000 + last;
}

/** What the registry says when the version has no image: Docker's own words, and the registry API's error code. */
const NO_SUCH_MANIFEST = /no such manifest|manifest unknown/i;

/**
 * Whether a release's image is already published, from `docker manifest inspect`'s exit code and output: `present`
 * when it answered the manifest, `absent` only when the registry said there is no such manifest, and `unknown` for
 * any other failure (denied, unauthorized, unreachable, nothing said), which the image job treats as a stop.
 */
export function publishedState(exitCode, output) {
  if (exitCode === 0) return 'present';
  return NO_SUCH_MANIFEST.test(output ?? '') ? 'absent' : 'unknown';
}

function git(cwd, ...args) {
  return execFileSync('git', args, { cwd, encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] }).trim();
}

/**
 * The nearest release tag behind HEAD in `cwd` and the commits since it (`{ tag, since }`), or null. Only tags exactly
 * vX.Y.Z are candidates, each named to `git describe` by its own name, so a stray tag of another shape (v1.1,
 * v1.2.0-rc1) is passed over rather than stopping every build.
 */
export function nearestReleaseTag(cwd) {
  const releases = git(cwd, 'tag', '--merged', 'HEAD', '--list', 'v*').split(/\s+/).filter((t) => RELEASE.test(t));
  if (releases.length === 0) return null;
  const described = git(cwd, 'describe', '--tags', '--long', ...releases.flatMap((t) => ['--match', t]), 'HEAD');
  const m = /^(v\d+\.\d+\.\d+)-(\d+)-g[0-9a-f]+$/.exec(described);
  if (!m) throw new Error(`git describe answered ${JSON.stringify(described)}, which is not a release tag, a count and a commit.`);
  return { tag: m[1], since: Number(m[2]) };
}

/** Every tag in `cwd` that is exactly vX.Y.Z, wherever it is in the history (the newest-release check). */
export function releaseTags(cwd) {
  return git(cwd, 'tag', '--list', 'v*').split(/\s+/).filter((t) => RELEASE.test(t));
}

/** Whether HEAD in `cwd` is on `mainRef` (HEAD is the commit at its tip or one behind it). */
export function isOnMain(cwd, mainRef = 'origin/main') {
  try {
    git(cwd, 'merge-base', '--is-ancestor', 'HEAD', mainRef);
    return true;
  } catch {
    return false;
  }
}

function main() {
  const cwd = process.cwd();
  const ref = process.env.GITHUB_REF ?? '';
  const sha = process.env.GITHUB_SHA ?? git(cwd, 'rev-parse', 'HEAD');
  try {
    const { version, imageTag } = versionFor({ ref, sha, latest: nearestReleaseTag(cwd), onMain: isOnMain(cwd), tags: releaseTags(cwd) });
    if (process.env.GITHUB_OUTPUT) appendFileSync(process.env.GITHUB_OUTPUT, `version=${version}\nimage_tag=${imageTag}\n`);
    console.log(`version=${version}`);
    console.log(`image_tag=${imageTag}`);
  } catch (e) {
    console.log(`::error::${e.message}`);
    process.exit(1);
  }
}

/** `version.mjs published`: prints publishedState for INSPECT_EXIT and INSPECT_OUTPUT (the image job's check). */
function published() {
  const code = Number.parseInt(process.env.INSPECT_EXIT ?? '', 10);
  console.log(Number.isInteger(code) ? publishedState(code, process.env.INSPECT_OUTPUT ?? '') : 'unknown');
}

/** `version.mjs test`: writes the test build's version for GITHUB_RUN_NUMBER (the Windows test build workflow). */
function testBuild() {
  try {
    const version = testVersionFor({ latest: nearestReleaseTag(process.cwd()), runNumber: Number(process.env.GITHUB_RUN_NUMBER) });
    if (process.env.GITHUB_OUTPUT) appendFileSync(process.env.GITHUB_OUTPUT, `version=${version}\n`);
    console.log(`version=${version}`);
  } catch (e) {
    console.log(`::error::${e.message}`);
    process.exit(1);
  }
}

/** `version.mjs phone X.Y.Z`: writes the version and Android's number for it into the phone app's app.json, before it is built. */
function phone(version) {
  try {
    const file = 'src/phone/app.json', app = JSON.parse(readFileSync(file, 'utf8')), versionCode = androidCode(version);
    app.expo.version = version;
    app.expo.android.versionCode = versionCode;
    writeFileSync(file, `${JSON.stringify(app, null, 2)}\n`);
    console.log(`The phone app is ${version}, Android's ${versionCode}.`);
  } catch (e) {
    console.log(`::error::${e.message}`);
    process.exit(1);
  }
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  if (process.argv[2] === 'published') published();
  else if (process.argv[2] === 'test') testBuild();
  else if (process.argv[2] === 'phone') phone(process.argv[3] ?? '');
  else main();
}
