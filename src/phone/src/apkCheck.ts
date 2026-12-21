import { requireOptionalNativeModule } from 'expo';

/**
 * What Android says of an app (`modules/archive-check`): its package name, the certificates that sign it now, and, for one
 * signer, the keys it proves it took over from, oldest first and ending with its own (empty for several signers). All SHA-256 in hex.
 */
export interface Signer { packageName: string; certificates: string[]; history: string[] }
/** The app's own native module: what a file on the phone is, or null when it is no app at all, and what this app is. */
export interface ArchiveCheck { archive(uri: string): Promise<Signer | null>; self(): Promise<Signer> }

/** `other`: Android read the file and it is not this app signed as it is. `unknown`: it could not be checked at all. */
export type Verdict = 'thisApp' | 'other' | 'unknown';
export const REFUSED: Record<Exclude<Verdict, 'thisApp'>, string> = {
  other: "This download isn't Dosh. It wasn't installed.",
  unknown: "This phone couldn't check the download. It wasn't installed.",
};

const sameSet = (a: string[], b: string[]) => { const x = new Set(a), y = new Set(b); return x.size > 0 && x.size === y.size && [...x].every((c) => y.has(c)); };

/**
 * Whether a file is this app, signed as this app is. Android's own check covers only a file with this app's package name: one
 * with another name would install beside it, as another app, looking like this one. So both are compared before the installer
 * opens (docs/SPEC.md 4.41, Update). A file signed by a new key is this app when it proves it took over from this app's key,
 * as Android itself accepts.
 */
export function sameApp(file: Signer, self: Signer): boolean {
  if (!self.packageName || file.packageName !== self.packageName) return false;
  if (sameSet(file.certificates, self.certificates)) return true;
  const ours = self.certificates.length === 1 ? self.certificates[0] : undefined;
  return !!ours && file.certificates.length === 1 && file.history.includes(ours);
}

/** Asks Android about the file at `uri` and about this app. Anything that cannot be asked or read is `unknown`, never `other`. */
export async function checkArchive(uri: string, check: ArchiveCheck | null = requireOptionalNativeModule<ArchiveCheck>('ArchiveCheck')): Promise<Verdict> {
  if (!check) return 'unknown';
  try {
    const [file, self] = await Promise.all([check.archive(uri), check.self()]);
    if (!file) return 'unknown';
    return sameApp({ ...file, history: file.history ?? [] }, { ...self, history: self.history ?? [] }) ? 'thisApp' : 'other';
  } catch {
    return 'unknown';
  }
}
