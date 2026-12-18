import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../api';
import type { VersionView } from '../api/types';
import { L } from '../labels';
import { keys } from '../queries';

/** How long after one read has answered the next is made. */
export const CHECK_POLL_MS = 2000;
/** Each read's deadline: a read with no answer by then counts as nothing read (the read itself is left to end). */
export const CHECK_READ_MS = 5000;
/** After this long with no read carrying the check, it says the check failed and reads nothing more. */
export const CHECK_GIVE_UP_MS = 3 * 60 * 1000;
/** How long Up to date shows before it fades. */
export const UP_TO_DATE_MS = 5000;

/** The read's value, or `missed` when it has not answered by `ms` or was refused. */
function within<T>(read: Promise<T>, ms: number): Promise<{ value: T } | 'missed'> {
  return new Promise((resolve) => {
    const timer = window.setTimeout(() => resolve('missed'), ms);
    read.then((value) => { window.clearTimeout(timer); resolve({ value }); }, () => { window.clearTimeout(timer); resolve('missed'); });
  });
}

/** The mock-up's circular arrow (`mockups/assets/common.js`, `CHECK_ICON`). */
const CheckIcon = () => (
  <svg viewBox="0 0 16 16" width="14" height="14" aria-hidden="true">
    <path d="M13 8a5 5 0 1 1-1.5-3.55" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" />
    <path d="M13.2 2.6v2.9h-2.9" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round" />
  </svg>
);

type Said = { kind: 'idle' } | { kind: 'checking' } | { kind: 'upToDate' } | { kind: 'failed'; words: string };
const IDLE: Said = { kind: 'idle' };

/**
 * Check for updates beside the version (docs/SPEC.md 4.36, owner 19 December 2026), drawn only while the read's `canCheck`
 * (an administrator, where this copy checks). A press asks the server once (`POST /update/check`; a press while it checks,
 * or a held key, does nothing) and says Checking… with the arrow spinning, the button `aria-disabled` so the focus stays on
 * it. It then reads the version, one read at a time `CHECK_POLL_MS` apart, each within `CHECK_READ_MS`, until a read's
 * `lastCheck` ended at or after the server's `since`: Up to date (fading after `UP_TO_DATE_MS`), the failure words in red,
 * or for a newer version found, nothing beside the arrow: the read becomes the version read, so the update box shows above.
 * No read carrying it within `CHECK_GIVE_UP_MS` is the failure words; a refused press says the server's words. Nothing is
 * read once the panel has gone.
 */
export function VersionCheck() {
  const qc = useQueryClient();
  const [said, setSaid] = useState<Said>(IDLE);
  const busy = useRef(false);
  const live = useRef(true);

  useEffect(() => {
    live.current = true;
    return () => { live.current = false; };
  }, []);

  useEffect(() => {
    if (said.kind !== 'upToDate') return;
    const timer = window.setTimeout(() => setSaid(IDLE), UP_TO_DATE_MS);
    return () => window.clearTimeout(timer);
  }, [said]);

  const finish = (next: Said) => {
    busy.current = false;
    if (live.current) setSaid(next);
  };

  const check = async () => {
    if (busy.current) return;
    busy.current = true;
    setSaid({ kind: 'checking' });
    let since: number;
    try {
      since = Date.parse((await api.checkForUpdates()).since);
    } catch (e) {
      finish({ kind: 'failed', words: errorText(e) });
      return;
    }
    const began = Date.now();
    while (live.current) {
      const read = await within<VersionView>(api.getVersion(), CHECK_READ_MS);
      if (!live.current) return;
      const last = read === 'missed' ? null : read.value.lastCheck;
      if (read !== 'missed' && last !== null && Date.parse(last.at) >= since) {
        qc.setQueryData(keys.version, read.value);
        finish(last.outcome === 'upToDate' ? { kind: 'upToDate' } : last.outcome === 'failed' ? { kind: 'failed', words: L.checkFailed } : IDLE);
        return;
      }
      if (Date.now() - began >= CHECK_GIVE_UP_MS) {
        finish({ kind: 'failed', words: L.checkFailed });
        return;
      }
      await new Promise((resolve) => window.setTimeout(resolve, CHECK_POLL_MS));
    }
    busy.current = false;
  };

  // A held key never presses again (its default, the click, is prevented); the first press is the button's own.
  const onKeyDown = (e: KeyboardEvent<HTMLButtonElement>) => {
    if (e.repeat && (e.key === 'Enter' || e.key === ' ')) e.preventDefault();
  };

  const checking = said.kind === 'checking';
  return (
    <>
      <button type="button" className={checking ? 'vcheck spinning' : 'vcheck'} aria-label={L.checkForUpdates} title={L.checkForUpdates}
        aria-disabled={checking || undefined} onKeyDown={onKeyDown} onClick={() => { void check(); }}>
        <CheckIcon />
      </button>
      {said.kind === 'checking' && <span className="vcheck-said" role="status">{L.checking}</span>}
      {said.kind === 'upToDate' && <span className="vcheck-said" role="status">{L.upToDate}</span>}
      {said.kind === 'failed' && <span className="vcheck-said vcheck-fail" role="status">{said.words}</span>}
    </>
  );
}
