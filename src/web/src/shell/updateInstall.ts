import { useSyncExternalStore } from 'react';

/**
 * Install (docs/SPEC.md 4.36): what a page knows about an update. The page that asked stops for good once the tray has taken
 * it: nothing holds the server's address while the update installs, so another program could answer there, and a page that
 * asks nothing and loads nothing cannot be answered by it. The tray opens the app in a new tab once its own server is back,
 * and that tab says how it went.
 *
 * One local storage key, `INSTALLING_KEY`, carries the version before and the one asked for (Install's answer, never the
 * cached version read) from the one tab to the other. The tab the tray opened takes it away as it loads, which is how the old
 * tab hears that the app is open. Only this module reads or writes it.
 */
export const INSTALLING_KEY = 'update-installing';

/** The version running before Install, and the one the tray said it installs. */
export interface Asked { from: string; to: string }

export interface InstallState {
  /** What this page asked for and has stopped for, or null. `app` is the app's name; `opened`, that a new tab has it. */
  installing: { to: string; app: string; opened: boolean } | null;
  /** The version that did not install (the app came back on the version before), or null. */
  failed: string | null;
}

const NOTHING: InstallState = { installing: null, failed: null };
let state: InstallState = NOTHING;
/** In the tab the tray opened: what was asked for, until the running version says how it went. */
let asked: Asked | null = null;
const listeners = new Set<() => void>();

function set(next: InstallState) {
  state = next;
  for (const listener of listeners) listener();
}

function recalled(): Asked | null {
  try {
    const value: unknown = JSON.parse(window.localStorage.getItem(INSTALLING_KEY) ?? 'null');
    if (typeof value !== 'object' || value === null) return null;
    const { from, to } = value as Record<string, unknown>;
    return typeof from === 'string' && typeof to === 'string' ? { from, to } : null;
  } catch {
    return null;
  }
}

/** The state now. */
export const readInstall = (): InstallState => state;

/** The tray took Install: this page stops. A box the person was in is left first, so one that saves on leaving still does. */
export function startInstalling(answer: Asked, app: string) {
  if (document.activeElement instanceof HTMLElement) document.activeElement.blur();
  try {
    window.localStorage.setItem(INSTALLING_KEY, JSON.stringify({ from: answer.from, to: answer.to }));
  } catch { /* storage refused: neither tab hears of the other */ }
  set({ installing: { to: answer.to, app, opened: false }, failed: null });
}

/** This page is one the tray opened: it takes up what was asked for, and the page that asked hears that the app is open. */
export function openedByTray() {
  asked = recalled();
  try { window.localStorage.removeItem(INSTALLING_KEY); } catch { /* storage refused */ }
}

/** Another tab has changed the browser's storage: when it took the key away, the app is open there. */
export function storageChanged(event: StorageEvent) {
  if (event.key === INSTALLING_KEY && event.newValue === null && state.installing !== null) {
    set({ ...state, installing: { ...state.installing, opened: true } });
  }
}

/**
 * Once this page has the running version: the version to say the app is now, when the update the tray opened it after is in,
 * or null. Back on the version before, it did not install (`failed`). Any other version has: updates never go back one.
 */
export function settleAfterLoad(running: string): string | null {
  const was = asked;
  asked = null;
  if (was === null) return null;
  if (running !== was.from) return running;
  set({ installing: null, failed: was.to });
  return null;
}

/** The state, drawn again when it changes. */
export function useUpdateInstall(): InstallState {
  return useSyncExternalStore((listener) => {
    listeners.add(listener);
    return () => { listeners.delete(listener); };
  }, readInstall);
}

/** Tests only: back to nothing, as a fresh page. */
export function resetUpdateInstall() {
  asked = null;
  set(NOTHING);
}
