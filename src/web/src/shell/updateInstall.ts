import { useSyncExternalStore } from 'react';

/**
 * Install (docs/SPEC.md 4.36): what the page knows about an update it asked for. The version being installed is carried
 * across the installing screen's reload in session storage, under `INSTALLING_KEY` alone, so the page that loads after it
 * can say "{app} is now X" or "X did not install"; nothing else is stored. In memory, for the life of the page: the version
 * the installing screen is showing (`installing`), and one that came back as the old version (`failed`). Only this module
 * reads or writes the key.
 */
export const INSTALLING_KEY = 'update-installing';

export interface InstallState {
  /** The version the installing screen is showing, or null when it is closed. */
  installing: string | null;
  /** The version that did not install (the server came back on the old one), or null. */
  failed: string | null;
}

const NOTHING: InstallState = { installing: null, failed: null };
let state: InstallState = NOTHING;
/** The key has been settled for this page: once per load, never while this page is installing. */
let settled = false;
const listeners = new Set<() => void>();

function set(next: InstallState) {
  state = next;
  for (const listener of listeners) listener();
}

function storage(): Storage | null {
  try { return window.sessionStorage; } catch { return null; }
}
function remember(version: string | null) {
  try {
    if (version === null) storage()?.removeItem(INSTALLING_KEY);
    else storage()?.setItem(INSTALLING_KEY, version);
  } catch { /* storage refused: the page simply says nothing after the reload */ }
}

/** The state now. */
export const readInstall = (): InstallState => state;

/** The server took Install for `version`: remember it across the reload and show the installing screen. */
export function startInstalling(version: string) {
  remember(version);
  set({ installing: version, failed: null });
}

/** The server came back answering the old version: close the screen, say it did not install, forget the key. */
export function installFailed() {
  const version = state.installing;
  remember(null);
  set({ installing: null, failed: version });
}

/**
 * Once per page load, once the page has the running version (never while this page is installing): what to say about an install the page before the reload asked for,
 * and the key forgotten either way. `updated` when the running version is the one installed, `failed` (and `failed` set)
 * when it is not, null when nothing was installing.
 */
export function settleAfterLoad(running: string): 'updated' | 'failed' | null {
  if (settled || state.installing !== null) return null;
  settled = true;
  let version: string | null = null;
  try { version = storage()?.getItem(INSTALLING_KEY) ?? null; } catch { version = null; }
  if (version === null) return null;
  remember(null);
  if (version === running) return 'updated';
  set({ installing: null, failed: version });
  return 'failed';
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
  settled = false;
  set(NOTHING);
}
