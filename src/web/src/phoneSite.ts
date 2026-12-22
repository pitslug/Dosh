/**
 * The full-site choice (docs/SPEC.md 4.44): one key, read and written only through this file, by the website and by the phone
 * version on the web. It is shared with the app (4.41's list), so it works with no browser, no React and no package: the
 * storage is passed in, and a storage that throws (private browsing, storage switched off) reads as no choice.
 */
export const PHONE_SITE_KEY = 'phone-site';

/** The few calls of the browser's storage this file makes. */
export interface ChoiceStorage {
  getItem(key: string): string | null;
  setItem(key: string, value: string): void;
  removeItem(key: string): void;
}

/** True when this browser chose the full site, so a phone is not moved to the phone version. */
export function choseFullSite(storage: ChoiceStorage): boolean {
  try {
    return storage.getItem(PHONE_SITE_KEY) === 'full';
  } catch {
    return false;
  }
}

/** The phone version's Full site. */
export function chooseFullSite(storage: ChoiceStorage): void {
  try {
    storage.setItem(PHONE_SITE_KEY, 'full');
  } catch {
    // Nothing kept: the next visit to the bare address moves again.
  }
}

/** The website's Phone version: forget the full-site choice. */
export function choosePhoneVersion(storage: ChoiceStorage): void {
  try {
    storage.removeItem(PHONE_SITE_KEY);
  } catch {
    // Nothing kept either way.
  }
}

/** Where the phone version is served (4.44). */
export const PHONE_PATH = '/phone/';

/** A phone's touch screen: a narrow or zoomed desktop window has no coarse pointer and is not moved. */
export const PHONE_SCREEN_QUERY = '(max-width: 760px) and (pointer: coarse)';

/** What the website knows as its page loads, for the one move to the phone version. */
export interface PhoneMoveFacts {
  /** The address loaded: path, query and fragment. */
  address: string;
  /** `/auth/config`'s answer: a fresh server waiting for its first account (set-up is on the website). */
  needsSetup: boolean;
  /** `/auth/config`'s answer: the server holds the phone version (the Windows app never does). */
  phoneVersion: boolean;
  /** Whether the screen matches `PHONE_SCREEN_QUERY`. */
  phoneScreen: boolean;
  /** `choseFullSite` for this browser. */
  choseFullSite: boolean;
}

/**
 * Whether the website, as its page loads, replaces the address with the phone version (4.44, "Getting phones there"): only
 * from exactly `/`, on a phone, with no full-site choice, once the server has an account and holds the phone version. Signed in or not makes no
 * difference. Nothing else moves: not set-up, `/login?error=`, `/join`, a budget's page, nor anything after the first load.
 */
export function shouldMoveToPhone(f: PhoneMoveFacts): boolean {
  return f.address === '/' && !f.needsSetup && f.phoneVersion && f.phoneScreen && !f.choseFullSite;
}
