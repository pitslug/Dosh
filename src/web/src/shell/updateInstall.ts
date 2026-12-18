import { useSyncExternalStore } from 'react';

/**
 * Install (docs/SPEC.md 4.36): what the page knows about an update it asked for. The version running before Install
 * (`from`) and the version the tray's answer named (`to`, Install's 202) are carried across the installing screen's reload
 * in session storage, under `INSTALLING_KEY` alone, so the page that loads after it can say "{app} is now X" or show the
 * installing screen again; nothing else is stored. Both come from Install's answer, never the cached version read. A server back on any version other than `from` has installed (updates never
 * go back a version, so it is newer); back on `from`, it did not. In memory, for the life of the page: what the installing
 * screen is showing (`installing`), and a version that did not install (`failed`). Only this module reads or writes the key.
 */
export const INSTALLING_KEY = 'update-installing';

/** The version running before Install, and the one the tray said it installs. */
export interface Installing { from: string; to: string }

export interface InstallState {
  /** What the installing screen is showing, or null when it is closed. */
  installing: Installing | null;
  /** The version that did not install (the server came back on the version before), or null. */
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
function remember(record: Installing | null) {
  try {
    if (record === null) storage()?.removeItem(INSTALLING_KEY);
    else storage()?.setItem(INSTALLING_KEY, JSON.stringify(record));
  } catch { /* storage refused: the page simply says nothing after the reload */ }
}
function recalled(): Installing | null {
  try {
    const value: unknown = JSON.parse(storage()?.getItem(INSTALLING_KEY) ?? 'null');
    if (typeof value !== 'object' || value === null) return null;
    const { from, to } = value as Record<string, unknown>;
    return typeof from === 'string' && typeof to === 'string' ? { from, to } : null;
  } catch {
    return null;
  }
}

/** The state now. */
export const readInstall = (): InstallState => state;

/** The tray took Install: remember the version before and the one it installs across the reload, and show the screen. */
export function startInstalling(from: string, to: string) {
  const record = { from, to };
  remember(record);
  set({ installing: record, failed: null });
}

/** The server came back on the version before: close the screen, say it did not install, forget the key. */
export function installFailed() {
  const version = state.installing?.to ?? null;
  remember(null);
  set({ installing: null, failed: version });
}

/**
 * Once per page load, once the page has the running version (never while this page is installing): what to say about an
 * install the page before the reload asked for. `{ updated }` with the running version when it is not the version before
 * (the key forgotten); `resumed` when it is: the installing screen shows again and its own rules (the 30 seconds, the
 * server seen gone) judge, the key kept; null when nothing was installing.
 */
export function settleAfterLoad(running: string): { updated: string } | 'resumed' | null {
  if (settled || state.installing !== null) return null;
  settled = true;
  let present = false;
  try { present = storage()?.getItem(INSTALLING_KEY) != null; } catch { present = false; }
  if (!present) return null;
  const record = recalled();
  if (record === null || running !== record.from) {
    remember(null);
    return record === null ? null : { updated: running };
  }
  set({ installing: record, failed: null });
  return 'resumed';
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
