import { useCallback, useEffect, useRef, useState } from 'react';
import { AppState, Platform } from 'react-native';
import { Directory, File, Paths } from 'expo-file-system';
import { startActivityAsync } from 'expo-intent-launcher';
import { checkArchive, REFUSED } from './apkCheck';

/**
 * Where an update stands (docs/SPEC.md 4.41): offered, on its way (`percent` null until GitHub says how long the file is), on the
 * phone, or not to be had, with the words for it.
 */
export type Stage = { at: 'offered' } | { at: 'loading'; percent: number | null } | { at: 'ready'; file: File } | { at: 'failed'; words: string };
export interface Update { version: string; stage: Stage; start: () => void; cancel: () => void; install: () => void }

const READ = 1; // FLAG_GRANT_READ_URI_PERMISSION: the installer may read this one file
const folder = () => new Directory(Paths.cache, 'update');
/** A leftover that cannot be deleted is only in the phone's way, never the person's. */
const clear = () => { try { const d = folder(); if (d.exists) d.delete(); } catch { /* as above */ } };

/**
 * Fetches and installs the app's release `version`, or null when there is none to offer. Held by the signed-in person's page, so
 * that closing the menu does not stop it. The address is this repository's own: `version` gives it three numbers and nothing else.
 */
export function useUpdate(version: string | null): Update | null {
  const [stage, setStage] = useState<Stage>({ at: 'offered' });
  const stop = useRef<AbortController | null>(null);
  const opening = useRef(false);
  const attempts = useRef(0);

  // What an earlier start of the app fetched goes, and so does what was on its way to a version no longer offered.
  useEffect(() => {
    if (Platform.OS === 'web') return; // nothing is fetched there, and the browser has no such folder (docs/SPEC.md 4.44)
    clear();
    setStage({ at: 'offered' });
    return () => { stop.current?.abort(); stop.current = null; };
  }, [version]);

  const open = useCallback(async (file: File) => {
    if (opening.current) return;
    // Android may empty an app's cache when it is short of space, and a person may at any time.
    if (!file.exists) { setStage({ at: 'offered' }); return; }
    opening.current = true;
    try {
      // Android's own check would let in an app of another name, signed by anyone, beside this one: so the file is asked first.
      // One that could not be checked goes too: Install would only ask again, and Try again fetches it afresh.
      const verdict = await checkArchive(file.uri);
      if (verdict !== 'thisApp') {
        try { file.delete(); } catch { /* as `clear` */ }
        setStage((now) => (now.at === 'ready' && now.file === file ? { at: 'failed', words: REFUSED[verdict] } : now));
        return;
      }
      await startActivityAsync('android.intent.action.VIEW', { data: file.contentUri, type: 'application/vnd.android.package-archive', flags: READ });
    } catch {
      setStage({ at: 'failed', words: 'This phone could not open its installer.' });
    } finally {
      opening.current = false;
    }
  }, []);

  const start = useCallback(() => {
    if (!version || stop.current) return;
    const mine = new AbortController();
    stop.current = mine;
    setStage({ at: 'loading', percent: null });
    void (async () => {
      let next: Stage;
      try {
        clear();
        // A folder for each attempt: one that was cancelled may still write for a moment.
        const to = new Directory(folder(), String(++attempts.current));
        to.create({ intermediates: true });
        let shown = -1;
        const file = await File.createDownloadTask(`https://github.com/pitslug/Dosh/releases/download/v${version}/Dosh-${version}.apk`, new File(to, `Dosh-${version}.apk`), {
          signal: mine.signal,
          onProgress: ({ bytesWritten, totalBytes }) => {
            const percent = totalBytes > 0 ? Math.floor((bytesWritten * 100) / totalBytes) : -1;
            if (percent === shown || stop.current !== mine) return;
            shown = percent;
            setStage({ at: 'loading', percent: percent < 0 ? null : percent });
          },
        }).downloadAsync();
        if (!file) throw new Error('nothing came');
        next = { at: 'ready', file };
      } catch (e) {
        next = { at: 'failed', words: /\bHTTP 404\b/.test(String(e)) ? `Version ${version} of the app is not on GitHub yet.` : "The download didn't finish." };
      }
      if (stop.current !== mine) return; // cancelled, or another version's
      stop.current = null;
      if (next.at === 'failed') clear(); // part of a file only takes up room
      setStage(next);
      // Android lets an app open another only while it is in front: otherwise Install waits for the person to come back.
      if (next.at === 'ready' && AppState.currentState === 'active') void open(next.file);
    })();
  }, [open, version]);

  const cancel = useCallback(() => { stop.current?.abort(); stop.current = null; clear(); setStage({ at: 'offered' }); }, []);
  const install = useCallback(() => { if (stage.at === 'ready') void open(stage.file); }, [open, stage]);
  return version ? { version, stage, start, cancel, install } : null;
}
