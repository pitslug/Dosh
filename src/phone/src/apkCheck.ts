import { requireOptionalNativeModule } from 'expo';

/** What Android says of an app: its package name, and the certificates that sign it as SHA-256 in hex (`modules/archive-check`). */
export interface Signer { packageName: string; certificates: string[] }
/** The app's own native module: what a file on the phone is, or null when it is no app at all, and what this app is. */
export interface ArchiveCheck { archive(uri: string): Promise<Signer | null>; self(): Promise<Signer> }

export const NOT_THIS_APP = "This download isn't Dosh. It wasn't installed.";

/**
 * Whether a file is this app, signed as this app is. Android's own check covers only a file with this app's package name: one
 * with another name would install beside it, as another app, looking like this one. So both are compared before the installer
 * opens (docs/SPEC.md 4.41, Update).
 */
export function sameApp(file: Signer | null, self: Signer): boolean {
  if (!file || !self.packageName || file.packageName !== self.packageName) return false;
  const theirs = new Set(file.certificates), ours = new Set(self.certificates);
  return ours.size > 0 && theirs.size === ours.size && [...theirs].every((c) => ours.has(c));
}

/** Asks Android about the file at `uri` and about this app. Anything that cannot be asked or read is a no. */
export async function isThisApp(uri: string, check: ArchiveCheck | null = requireOptionalNativeModule<ArchiveCheck>('ArchiveCheck')): Promise<boolean> {
  if (!check) return false;
  try {
    const [file, self] = await Promise.all([check.archive(uri), check.self()]);
    return sameApp(file, self);
  } catch {
    return false;
  }
}
