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
/** While the tray downloads what it found, how long after one read has answered the next is made. */
export const DOWNLOAD_POLL_MS = 10_000;
/**
 * How long, from the first read saying it downloads, before it says the download failed: the tray's download deadline
 * (`UpdateRules.DownloadDeadline`, 30 minutes) and two more.
 */
export const DOWNLOAD_GIVE_UP_MS = 32 * 60 * 1000;

/** How long Up to date shows before it fades. */
export const UP_TO_DATE_MS = 5000;

/**
 * One read with a deadline: its value, or `missed` when it has not answered by `ms` (it is then aborted, so no read is left
 * on its way when the next begins) or was refused. `abort` holds the read's controller, so leaving the panel aborts it too.
 */
function readWithin(abort: { current: AbortController | null }, ms: number): Promise<{ value: VersionView } | 'missed'> {
  const controller = new AbortController();
  abort.current = controller;
  return new Promise((resolve) => {
    const timer = window.setTimeout(() => { controller.abort(); resolve('missed'); }, ms);
    api.getVersion(controller.signal).then(
      (value) => { window.clearTimeout(timer); resolve({ value }); },
      () => { window.clearTimeout(timer); resolve('missed'); },
    );
  });
}

/** The mock-up's circular arrow (`mockups/assets/common.js`, `CHECK_ICON`). */
const CheckIcon = () => (
  <svg viewBox="0 0 16 16" width="14" height="14" aria-hidden="true">
    <path d="M13 8a5 5 0 1 1-1.5-3.55" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" />
    <path d="M13.2 2.6v2.9h-2.9" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round" />
  </svg>
);

type Said = { kind: 'idle' } | { kind: 'checking' } | { kind: 'downloading' } | { kind: 'upToDate' } | { kind: 'failed'; words: string };
const IDLE: Said = { kind: 'idle' };

/**
 * Check for updates beside the version (docs/SPEC.md 4.36, owner 19 December 2026), drawn only while the read's `canCheck`
 * (an administrator, where this copy checks). A press asks the server once (`POST /update/check`; a press while it checks,
 * or a held key, does nothing) and says Checking… with the arrow spinning, the button `aria-disabled` so the focus stays on
 * it. It then reads the version, one read at a time `CHECK_POLL_MS` apart, each within `CHECK_READ_MS` (aborted
 * then), until a read's `lastCheck` is at or after the server's `since`: Up to date (fading after `UP_TO_DATE_MS`), the
 * failure words in red, or for a newer version found, nothing beside the arrow: the read becomes the version read, so the
 * update box shows above (a found read naming no newer version, so no box, says the failure words). On Windows the tray may
 * say it is downloading what it found: "Update found. Downloading…", the arrow still spinning, a read every
 * `DOWNLOAD_POLL_MS` until a later record (found, or "Could not download the update…" in red), giving up with those words
 * after `DOWNLOAD_GIVE_UP_MS`. No read carrying the check within `CHECK_GIVE_UP_MS` is the failure words; a refused press
 * says the server's words. Nothing is read once the panel has gone, and a read on its way then is aborted.
 */
export function VersionCheck() {
  const qc = useQueryClient();
  const [said, setSaid] = useState<Said>(IDLE);
  const busy = useRef(false);
  const live = useRef(true);
  const reading = useRef<AbortController | null>(null);

  useEffect(() => {
    live.current = true;
    // The read on its way when the panel goes (the newest controller, so the ref object itself is held).
    const onItsWay = reading;
    return () => { live.current = false; onItsWay.current?.abort(); };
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
    let giveUpAt = Date.now() + CHECK_GIVE_UP_MS;
    let downloading = false;
    while (live.current) {
      const read = await readWithin(reading, CHECK_READ_MS);
      if (!live.current) return;
      const last = read === 'missed' ? null : read.value.lastCheck;
      if (read !== 'missed' && last !== null && Date.parse(last.at) >= since) {
        if (last.outcome === 'downloading') {
          // The tray found a newer version and downloads it: the page waits as long as the tray may take.
          if (!downloading) giveUpAt = Date.now() + DOWNLOAD_GIVE_UP_MS;
          downloading = true;
          setSaid({ kind: 'downloading' });
        } else if (last.outcome === 'found' && read.value.latest === null) {
          finish({ kind: 'failed', words: L.checkFailed });
          return;
        } else {
          if (last.outcome === 'found') qc.setQueryData(keys.version, read.value);
          finish(last.outcome === 'upToDate' ? { kind: 'upToDate' }
            : last.outcome === 'failed' ? { kind: 'failed', words: L.checkFailed }
              : last.outcome === 'downloadFailed' ? { kind: 'failed', words: L.downloadFailed } : IDLE);
          return;
        }
      }
      if (Date.now() >= giveUpAt) {
        finish({ kind: 'failed', words: downloading ? L.downloadFailed : L.checkFailed });
        return;
      }
      await new Promise((resolve) => window.setTimeout(resolve, downloading ? DOWNLOAD_POLL_MS : CHECK_POLL_MS));
    }
    busy.current = false;
  };

  // A held key never presses again (its default, the click, is prevented); the first press is the button's own.
  const onKeyDown = (e: KeyboardEvent<HTMLButtonElement>) => {
    if (e.repeat && (e.key === 'Enter' || e.key === ' ')) e.preventDefault();
  };

  const checking = said.kind === 'checking' || said.kind === 'downloading';
  return (
    <>
      <button type="button" className={checking ? 'vcheck spinning' : 'vcheck'} aria-label={L.checkForUpdates} title={L.checkForUpdates}
        aria-disabled={checking || undefined} onKeyDown={onKeyDown} onClick={() => { void check(); }}>
        <CheckIcon />
      </button>
      {said.kind === 'checking' && <span className="vcheck-said" role="status">{L.checking}</span>}
      {said.kind === 'downloading' && <span className="vcheck-said" role="status">{L.downloading}</span>}
      {said.kind === 'upToDate' && <span className="vcheck-said" role="status">{L.upToDate}</span>}
      {said.kind === 'failed' && <span className="vcheck-said vcheck-fail" role="status">{said.words}</span>}
    </>
  );
}
