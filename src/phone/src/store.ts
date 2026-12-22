import { Platform } from 'react-native';
import * as SecureStore from 'expo-secure-store';
import { chooseFullSite, type ChoiceStorage } from '../../web/src/phoneSite';

/**
 * Every value the app keeps (docs/SPEC.md 4.41, 4.44), in one place. On Android: the app's own secure store, as before. On the web
 * only the last budget chosen is kept, in the browser's storage under its own key (`phone-last-budget`); every other key is
 * neither kept nor read there, so nothing about the budget or the person stays in the browser. The choice between it
 * and the website is the website's own key, read and written only through `phoneSite.ts`.
 */
export type Key = 'server' | 'trip' | 'signedOut' | 'budget';

/** The keys the web version keeps, by their names in the browser. */
const ON_WEB: Partial<Record<Key, string>> = { budget: 'phone-last-budget' };
const web = Platform.OS === 'web';

/** The browser's storage, or null where there is none to be had (switched off, private browsing). */
function browser(): ChoiceStorage | null {
  try {
    return typeof window === 'undefined' ? null : window.localStorage;
  } catch {
    return null;
  }
}

/** A value that can no longer be read (Android's key store was reset, the browser's storage is off) is no value. */
export async function read(key: Key): Promise<string | null> {
  if (web) {
    const name = ON_WEB[key];
    try { return name ? browser()?.getItem(name) ?? null : null; } catch { return null; }
  }
  try {
    return await SecureStore.getItemAsync(key);
  } catch {
    return null;
  }
}

/** Keeps a value. On the web a key it does not keep is ignored; a browser that refuses keeps nothing. */
export async function write(key: Key, value: string): Promise<void> {
  if (web) {
    const name = ON_WEB[key];
    try { if (name) browser()?.setItem(name, value); } catch { /* nothing kept */ }
    return;
  }
  await SecureStore.setItemAsync(key, value);
}

export async function remove(key: Key): Promise<void> {
  if (web) {
    const name = ON_WEB[key];
    try { if (name) browser()?.removeItem(name); } catch { /* nothing kept */ }
    return;
  }
  await SecureStore.deleteItemAsync(key);
}

/** The web version's Full site: this browser stays on the website from here (docs/SPEC.md 4.44). */
export function chooseTheFullSite(): void {
  const storage = browser();
  if (storage) chooseFullSite(storage);
}
