// What an installed phone app relies on cannot be taken away unseen (docs/SPEC.md 4.41). CI runs it on every pull request:
//
//   node .github/scripts/phone-contract.mjs
//
// It compares src/phone/contract.json with the file at the last release tag. A request, a field or a word that is no longer
// listed, or a field that may now be of a type the app does not read, fails unless AppVersion.OldestPhoneApp is above that
// release: the app released with it would break and nobody would be told. Raising it is the owner's decision. The history and
// tags must be fetched.
//
// A call's `optional` part is what the app sends, and the refusals it knows, only once a server has asked for it (docs/SPEC.md
// 4.45). It is kept like the rest, but an older server is never sent it, so adding to it does not raise SERVER_NEEDED.
//
//   node .github/scripts/phone-contract.mjs release X.Y.Z
//
// is run before anything of a release is published: neither the oldest app the server allows nor the server the app needs may be
// above it, or the two would refuse each other on the day they come out, and Android must be able to number it.
import { execFileSync } from 'node:child_process';
import { existsSync, readFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';
import { androidCode, nearestReleaseTag } from './version.mjs';

export const CONTRACT = 'src/phone/contract.json';
const numbers = (v) => {
  const m = /^v?(\d+)\.(\d+)\.(\d+)$/.exec(v);
  if (!m) throw new Error(`${JSON.stringify(v)} is not a release's version, X.Y.Z.`);
  return m.slice(1).map(Number);
};
/** Whether release `a` is above release `b`. */
export function above(a, b) {
  const x = numbers(a), y = numbers(b), i = x.findIndex((n, at) => n !== y[at]);
  return i >= 0 && x[i] > y[i];
}

/** What the old list promised that the new one does not, each in words. Anything new is left alone. */
export function broken(old, now) {
  const out = [];
  for (const [kind, words] of Object.entries(old.words ?? {})) for (const w of words) if (!now.words?.[kind]?.includes(w)) out.push(`the word ${w} (${kind})`);
  for (const [name, was] of Object.entries(old.calls)) {
    const is = now.calls[name];
    if (!is) { out.push(name); continue; }
    for (const q of was.queries ?? []) if (!is.queries?.includes(q)) out.push(`${name} asking ${q}`);
    const taken = [...(is.bodies ?? []), ...(is.optional?.bodies ?? [])].map((b) => JSON.stringify(b));
    for (const b of [...(was.bodies ?? []), ...(was.optional?.bodies ?? [])]) if (!taken.includes(JSON.stringify(b))) out.push(`${name} sending ${JSON.stringify(b)}`);
    for (const code of was.optional?.refusals ?? []) if (!is.optional?.refusals?.includes(code)) out.push(`${name} refused with ${code}`);
    for (const [at, types] of Object.entries(was.answer ?? {})) {
      const types2 = is.answer?.[at]?.split(' or ');
      if (!types2) out.push(`${name} answering ${at}`);
      else if (types2.some((t) => !types.split(' or ').includes(t))) out.push(`${name} answering ${at} as ${types} (now ${is.answer[at]})`);
    }
  }
  return out;
}

/** What the app relies on of any server at all: the list without the parts it uses only once a server has asked for them. */
const reliedOn = (list) => ({ ...list, calls: Object.fromEntries(Object.entries(list.calls).map(([name, { optional: _, ...call }]) => [name, call])) });

/** The refusal's words, or null when the change is allowed. `old` is null when the last release had no list. */
export function refusal({ old, now, lastRelease, oldestApp, serverNeeded }) {
  if (!old) return null;
  const added = broken(reliedOn(now), reliedOn(old));
  if (added.length > 0 && !above(serverNeeded, lastRelease)) {
    return `The phone app now relies on what the server released as ${lastRelease} may not have:\n  ${added.join('\n  ')}\nRaise SERVER_NEEDED in src/phone/src/versions.ts (now ${serverNeeded}) to the next release, so that the app says so to a person whose server is older.`;
  }
  const gone = above(oldestApp, lastRelease) ? [] : broken(old, now);
  return gone.length === 0 ? null
    : `The phone app released as ${lastRelease} relies on what ${CONTRACT} no longer lists:\n  ${gone.join('\n  ')}\nKeep it, or ask the owner to raise AppVersion.OldestPhoneApp (now ${oldestApp}) above ${lastRelease}, which stops that app on people's phones.`;
}

export const oldestAppIn = (source) => /OldestPhoneApp = "(\d+\.\d+\.\d+)"/.exec(source)?.[1] ?? (() => { throw new Error('AppVersion.OldestPhoneApp was not found.'); })();
export const serverNeededIn = (source) => /SERVER_NEEDED = '(\d+\.\d+\.\d+)'/.exec(source)?.[1] ?? (() => { throw new Error('SERVER_NEEDED was not found.'); })();
/** Why a release of this version cannot go out, or null. */
export function unready({ version, oldestApp, serverNeeded }) {
  try { androidCode(version); } catch (e) { return e.message; }
  if (above(oldestApp, version)) return `The server would refuse the phone app released with it: AppVersion.OldestPhoneApp is ${oldestApp}, above ${version}.`;
  return above(serverNeeded, version) ? `The phone app would refuse the server released with it: SERVER_NEEDED is ${serverNeeded}, above ${version}.` : null;
}

function at(tag) {
  const git = (...args) => execFileSync('git', args, { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] });
  return git('ls-tree', '--name-only', tag, '--', CONTRACT).trim() ? JSON.parse(git('show', `${tag}:${CONTRACT}`)) : null;
}

function main() {
  const oldestApp = oldestAppIn(readFileSync('src/Api/About/AboutFeature.cs', 'utf8'));
  const serverNeeded = serverNeededIn(readFileSync('src/phone/src/versions.ts', 'utf8'));
  let why;
  if (process.argv[2] === 'release' && !existsSync('src/phone/signing-cert.sha256')) { console.log('There is no signing key yet, so no phone app goes out with this release.'); return; }
  if (process.argv[2] === 'release') why = unready({ version: process.argv[3], oldestApp, serverNeeded });
  else {
    const last = nearestReleaseTag(process.cwd()), old = last && at(last.tag);
    why = refusal({ old, now: JSON.parse(readFileSync(CONTRACT, 'utf8')), lastRelease: last?.tag.slice(1), oldestApp, serverNeeded });
    if (!old) console.log(`No ${CONTRACT} in the last release (${last?.tag ?? 'none'}): nothing to compare.`);
  }
  if (why) { console.log(`::error::${why.replaceAll('\n', '%0A')}`); console.log(why); process.exit(1); }
  console.log('The phone app and the server keep their promises.');
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) main();
