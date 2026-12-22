import { useCallback, useEffect, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { errorText, type Api } from '../../web/src/api/api';
import type { VersionView } from '../../web/src/api/types';
import { L } from '../../web/src/labels';
import { CANT_REACH } from './refused';
import { APP_VERSION, older } from './versions';

const POLL_MS = 2_000;
const GIVE_UP_MS = 60_000;
export const VERSION = ['version'];

/**
 * Check for updates, from the menu (docs/SPEC.md 4.41). The app follows its server, so a check is the server's own: an administrator's
 * press has it ask GitHub now, as the website's does (4.36), and waits for the outcome. For anyone else, and where the server never
 * asks, only the server's version is read again, and the words claim no more than that. `said` is empty until it is pressed, and again
 * when what it found speaks for itself.
 */
export function useVersionCheck(api: Api, offersApp = true): { said: string; busy: boolean; check: () => void; forget: () => void } {
  const qc = useQueryClient();
  const [said, setSaid] = useState('');
  const [busy, setBusy] = useState(false);
  const running = useRef(false), here = useRef(true);
  useEffect(() => { here.current = true; return () => { here.current = false; }; }, []);

  const ask = useCallback(async (): Promise<string> => {
    const read = () => qc.fetchQuery({ queryKey: VERSION, queryFn: () => api.getVersion(), staleTime: 0 });
    // the Update box says it; the web version is the server's own build and is offered none (docs/SPEC.md 4.44)
    const offered = (v: VersionView) => offersApp && older(APP_VERSION, v.version);
    const now: VersionView = await read();
    if (!now.canCheck) return now.latest || offered(now) ? '' : 'Nothing newer on your server';
    if (!here.current) return '';
    const since = Date.parse((await api.checkForUpdates()).since), until = Date.now() + GIVE_UP_MS;
    for (;;) {
      // Judged before the read, so that there is always one more: Android stops the clock of an app put aside, and the minute may
      // be long gone when the person comes back.
      const last = Date.now() >= until;
      const v = await read().catch(() => null); // one lost read is not the end of it
      if (!here.current || (v && offered(v))) return '';
      if (v?.lastCheck && Date.parse(v.lastCheck.at) >= since) return v.lastCheck.outcome === 'upToDate' ? 'Up to date' : v.lastCheck.outcome === 'found' && v.latest ? '' : L.checkFailed;
      if (last) return L.checkFailed; // whose fault it was is not known
      await new Promise((done) => setTimeout(done, POLL_MS));
    }
  }, [api, offersApp, qc]);

  const check = useCallback(() => {
    if (running.current) return;
    running.current = true;
    setBusy(true);
    setSaid('Checking…');
    void ask().catch((e: unknown) => errorText(e, CANT_REACH)).then((words) => {
      running.current = false;
      if (!here.current) return;
      setBusy(false);
      setSaid(words);
    });
  }, [ask]);
  const forget = useCallback(() => { if (!running.current) setSaid(''); }, []);
  return { said, busy, check, forget };
}
