import { useEffect, useId, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { api, ApiError } from '../api';
import { L } from '../labels';
import { pageReload } from './pageReload';
import { installFailed } from './updateInstall';

/** How long after one read has answered the next is made. */
export const POLL_MS = 1000;
/** How long Opening your budget shows before the page reloads. */
export const OPEN_MS = 800;
/** After this long still waiting, while Installing, the note that the app has not come back is added. */
export const SLOW_MS = 3 * 60 * 1000;
/** Each read's deadline: a health read with no answer by then counts as no answer; a version read, as nothing read. */
export const READ_MS = 5000;
/** The old version still answering this long after Install, never seen gone: the tray did not act, so it did not install. */
export const CLOSING_MS = 30 * 1000;

/** The read's value, or `missed` when it has not answered by `ms` (the read itself is left to end on its own). */
function within<T>(read: Promise<T>, ms: number): Promise<{ value: T } | 'missed'> {
  return new Promise((resolve, reject) => {
    const timer = window.setTimeout(() => resolve('missed'), ms);
    read.then((value) => { window.clearTimeout(timer); resolve({ value }); }, (e: unknown) => { window.clearTimeout(timer); reject(e); });
  });
}

type Phase = 'closing' | 'installing' | 'opening';
const PHASES: Phase[] = ['closing', 'installing', 'opening'];

const Tick = () => (
  <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M3.5 8.5l3 3 6-7" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" /></svg>
);

/**
 * Installing an update (docs/SPEC.md 4.36): a screen of its own over everything, from the moment the tray took Install
 * until the page reloads. Each step follows only what the page sees: Closing while the server still answers the old version,
 * Installing once `/api/health` stops answering (the tray has stopped the server; the new version also upgrades the budget
 * then), Opening once the version read answers any version but `from` (the one running before Install; `target` is the one
 * the tray's answer named, shown in the heading), then the page reloads. `from` answering after the server went away, or
 * still answering `CLOSING_MS` after Install, did not install `target` (`installFailed`, which closes this screen). Every read has a deadline (`READ_MS`). After `SLOW_MS` Installing, it says the app has not come back yet and how
 * to start it. A version read refused for want of a session reloads too, so the page can sign in again. One read at a time;
 * nothing is read once it closes.
 */
export function InstallingScreen({ from, target, appName }: { from: string; target: string; appName: string }) {
  const [phase, setPhase] = useState<Phase>('closing');
  const [slow, setSlow] = useState(false);
  const dialog = useRef<HTMLDivElement>(null);
  const titleId = useId();

  // The focus moves in, and the page behind takes none while the screen is up.
  useEffect(() => {
    dialog.current?.focus();
    const page = document.getElementById('app');
    const wasInert = page?.hasAttribute('inert') ?? true;
    page?.setAttribute('inert', '');
    return () => { if (!wasInert) page?.removeAttribute('inert'); };
  }, []);

  useEffect(() => {
    let live = true;
    let timer: number | undefined;
    let seenDown = false;
    let closingOver = false;
    const next = (ms: number) => { timer = window.setTimeout(() => { void poll(); }, ms); };
    const poll = async () => {
      const answer = await within(api.serverAnswers(), READ_MS);
      if (!live) return;
      const up = answer !== 'missed' && answer.value;
      if (!up) {
        seenDown = true;
        setPhase('installing');
        next(POLL_MS);
        return;
      }
      let version: string | null = null;
      try {
        const read = await within(api.pollVersion(), READ_MS);
        version = read === 'missed' ? null : read.value.version;
      } catch (e) {
        if (!live) return;
        if (e instanceof ApiError && e.status === 401) { pageReload.now(); return; }
      }
      if (!live) return;
      // Any version but the one before has installed: updates never go back a version (docs/SPEC.md 4.36).
      if (version !== null && version !== from) {
        setPhase('opening');
        timer = window.setTimeout(() => pageReload.now(), OPEN_MS);
        return;
      }
      if (version === from && (seenDown || closingOver)) { installFailed(); return; }
      next(POLL_MS);
    };
    next(0);
    const slowTimer = window.setTimeout(() => setSlow(true), SLOW_MS);
    const closingTimer = window.setTimeout(() => { closingOver = true; }, CLOSING_MS);
    return () => { live = false; window.clearTimeout(timer); window.clearTimeout(slowTimer); window.clearTimeout(closingTimer); };
  }, [from, target]);

  const at = PHASES.indexOf(phase);
  const labels: Record<Phase, string> = { closing: L.closingApp(appName), installing: L.installingVersion(target), opening: L.openingBudget };
  return createPortal(
    <div className="update-screen" role="dialog" aria-modal="true" aria-labelledby={titleId} tabIndex={-1} ref={dialog}>
      <div className="us-card">
        <img className="us-logo" src="/favicon.svg" alt="" />
        <h1 id={titleId}>{L.updatingTo(target)}</h1>
        <ol className="us-steps" aria-live="polite">
          {PHASES.map((p, i) => {
            const state = i < at ? 'done' : i === at ? 'now' : 'later';
            return (
              <li key={p} className={state} aria-current={state === 'now' ? 'step' : undefined}>
                {state === 'done' ? <Tick /> : state === 'now' ? <span className="spin" aria-hidden="true" /> : <span className="us-wait" aria-hidden="true" />}
                <span>{labels[p]}</span>
              </li>
            );
          })}
        </ol>
        <p className="us-safe">{L.budgetCopied}</p>
        {slow && phase === 'installing' && <p className="us-slow">{L.updateSlow(appName)}</p>}
      </div>
    </div>,
    document.body,
  );
}
