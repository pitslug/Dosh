// Checks the files a release is about to publish (docs/SPEC.md 4.35), in the job that may write to the repository. The job that
// built them runs other people's packages, so nothing it says is taken as true: the version comes from the workflow's
// input, and the folder must hold exactly this version's files, with an update feed that describes them and nothing else.
// The Android app must be the one the signing job signed, by the SHA-256 that job gave.
//
//   node .github/scripts/release-files.mjs <version> <windows folder> [<phone folder> <apk's sha256>]
//
// prints each file's full path, one a line, or stops with why. Tested by release-files.test.mjs. It cannot tell whether what was
// built is honest: only that it is this version's files and no others.
import { createHash } from 'node:crypto';
import { lstatSync, readFileSync, readdirSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const VERSION = /^\d+\.\d+\.\d+(-test\.\d+)?$/;
const FEED = 'releases.win.json';

const sha256 = (file) => createHash('sha256').update(readFileSync(file)).digest('hex');

// The folder's names, once every one of them is expected and a plain file, and none of the required ones is missing.
function held(folder, required, allowed = []) {
  const names = readdirSync(folder);
  for (const name of names) {
    if (!required.includes(name) && !allowed.includes(name)) throw new Error(`${name} is not a file of this release.`);
    if (!lstatSync(join(folder, name)).isFile()) throw new Error(`${name} is not a plain file.`);
  }
  for (const name of required) if (!names.includes(name)) throw new Error(`${name} is missing.`);
  return names;
}

export function releaseFiles({ version, windows, phone, apkSha256 }) {
  if (!VERSION.test(version)) throw new Error(`'${version}' is not a version.`);
  const full = `Dosh-${version}-full.nupkg`;
  // What Velopack's GitHub source reads (releases.win.json, then the package it names) and what a person downloads (the
  // setup program). RELEASES is the older feed, kept for any reader of it.
  const names = held(windows, [`Dosh-${version}-Setup.exe`, FEED, 'RELEASES', full], [`Dosh-${version}-delta.nupkg`]);
  const packages = names.filter((name) => name.endsWith('.nupkg'));

  let assets;
  try {
    assets = JSON.parse(readFileSync(join(windows, FEED), 'utf8').replace(/^\uFEFF/, '')).Assets;
  } catch {
    throw new Error(`${FEED} could not be read.`);
  }
  if (!Array.isArray(assets)) throw new Error(`${FEED} could not be read.`);
  for (const asset of assets) {
    if (asset?.PackageId !== 'Dosh') throw new Error(`${FEED} names the package ${asset?.PackageId}.`);
    if (asset.Version !== version) throw new Error(`${FEED} names version ${asset.Version}.`);
    if (!packages.includes(asset.FileName)) throw new Error(`${FEED} names ${asset.FileName}, which is not here.`);
    if (String(asset.SHA256).toLowerCase() !== sha256(join(windows, asset.FileName))) {
      throw new Error(`${asset.FileName} is not the file ${FEED} describes.`);
    }
  }
  if (!assets.some((asset) => asset.FileName === full)) throw new Error(`${FEED} does not name ${full}.`);

  for (const line of readFileSync(join(windows, 'RELEASES'), 'utf8').replace(/^\uFEFF/, '').split(/\r?\n/)) {
    if (line.trim() === '') continue;
    const name = line.trim().split(/\s+/)[1];
    if (!packages.includes(name)) throw new Error(`RELEASES names ${name}, which is not here.`);
  }

  const files = names.map((name) => resolve(windows, name));
  if (phone) {
    const apk = `Dosh-${version}.apk`;
    held(phone, [apk]);
    if (!/^[0-9a-f]{64}$/.test(apkSha256 ?? '')) throw new Error('The signing job gave no SHA-256 for the Android app.');
    if (sha256(join(phone, apk)) !== apkSha256) throw new Error(`${apk} is not the app the signing job signed.`);
    files.push(resolve(phone, apk));
  }
  return files;
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const [version, windows, phone, apkSha256] = process.argv.slice(2);
  try {
    for (const file of releaseFiles({ version, windows, phone, apkSha256 })) console.log(file);
  } catch (error) {
    // The words can hold a file's name: a line end in one would start a workflow command of its own.
    console.error(`::error::${error.message.replace(/[\r\n]+/g, ' ')}`);
    process.exitCode = 1;
  }
}
