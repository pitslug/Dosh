/**
 * The choice between the phone version and the website (docs/SPEC.md 4.44): one key, read and written only through this file,
 * by the website and by the phone version on the web. It is shared with the app (4.41's list), so it works with no browser, no
 * React and no package: the storage is passed in, and a storage that throws (private browsing, storage switched off) reads as
 * no choice.
 */
export const PHONE_SITE_KEY = 'phone-site';

/** The few calls of the browser's storage this file makes. */
export interface ChoiceStorage {
  getItem(key: string): string | null;
  setItem(key: string, value: string): void;
  removeItem(key: string): void;
}

/** What a browser chose: the phone version or the full site. It wins over what its screen looks like. */
export type Site = 'phone' | 'full';

/** This browser's choice, or null when it made none (any other stored value is none). */
export function chosenSite(storage: ChoiceStorage): Site | null {
  try {
    const kept = storage.getItem(PHONE_SITE_KEY);
    return kept === 'phone' || kept === 'full' ? kept : null;
  } catch {
    return null;
  }
}

function choose(storage: ChoiceStorage, site: Site): void {
  try {
    storage.setItem(PHONE_SITE_KEY, site);
  } catch {
    // Nothing kept: the next visit to the bare address goes by the screen again.
  }
}

/** The phone version's Full site, and Web under This device in Settings. */
export const chooseFullSite = (storage: ChoiceStorage): void => choose(storage, 'full');

/** The website's Phone version, and App under This device in Settings. */
export const choosePhoneVersion = (storage: ChoiceStorage): void => choose(storage, 'phone');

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
  /** `chosenSite` for this browser. */
  chosen: Site | null;
}

/**
 * Whether the website, as its page loads, replaces the address with the phone version (4.44, "Getting phones there"): only
 * from exactly `/`, once the server has an account and holds the phone version, in a browser that chose the phone version or,
 * having made no choice, on a phone. Signed in or not makes no difference. Nothing else moves: not set-up, `/login?error=`, `/join`, a budget's page, nor anything after the first load.
 */
export function shouldMoveToPhone(f: PhoneMoveFacts): boolean {
  return f.address === '/' && !f.needsSetup && f.phoneVersion && (f.chosen === null ? f.phoneScreen : f.chosen === 'phone');
}
