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
