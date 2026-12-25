import { useEffect, useRef, useState, type ReactNode } from 'react';
import { L } from '../labels';
import { thisTab } from './thisTab';
import { storageChanged, useUpdateInstall } from './updateInstall';

/** After this long with no new tab, the page says how to open the app. */
export const SLOW_MS = 3 * 60 * 1000;

/** The app's icon, drawn here because this page loads nothing (`public/favicon.svg`). */
const Logo = () => (
  <svg className="us-logo" viewBox="0 0 64 64" aria-hidden="true">
    <rect width="64" height="64" rx="14" fill="#14262d" />
    <rect x="14" y="13" width="7" height="38" rx="3.5" fill="#dff1ec" />
    <path d="M30 13A19 19 0 0 1 30 51" fill="none" stroke="#dff1ec" strokeOpacity=".35" strokeWidth="7" />
    <path d="M30 13A19 19 0 0 1 44.56 44.21" fill="none" stroke="#dff1ec" strokeWidth="7" />
    <circle cx="31" cy="32" r="5" fill="#dff1ec" />
  </svg>
);

/**
 * What a page that asked for an update shows from then on (docs/SPEC.md 4.36): that the app will open in a new tab, then that
 * it has. It asks the server nothing and has no address in it, a picture's included, and nothing here loads the page again.
 * When the new tab opens it closes itself where the browser allows, and otherwise says it can be closed.
 */
function InstallingScreen({ to, app, opened }: { to: string; app: string; opened: boolean }) {
  const [slow, setSlow] = useState(false);
  const heading = useRef<HTMLHeadingElement>(null);

  useEffect(() => {
    heading.current?.focus();
    window.addEventListener('storage', storageChanged);
    const timer = window.setTimeout(() => setSlow(true), SLOW_MS);
    return () => { window.removeEventListener('storage', storageChanged); window.clearTimeout(timer); };
  }, []);
  useEffect(() => { if (opened) thisTab.close(); }, [opened]);

  return (
    <main className="update-screen">
      <div className="us-card">
        <Logo />
        <h1 ref={heading} tabIndex={-1}>{L.updatingTo(to)}</h1>
        <p className="us-line" role="status">
          {opened
            ? <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M3.5 8.5l3 3 6-7" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" /></svg>
            : <span className="spin" aria-hidden="true" />}
          <span>{opened ? L.openedInNewTab(app) : L.opensInNewTab(app)}</span>
        </p>
        {!opened && <p className="us-safe">{L.budgetCopied}</p>}
        {!opened && slow && <p className="us-slow">{L.updateSlow(app)}</p>}
      </div>
    </main>
  );
}

/** The app, until this page asks for an update; from then on only the installing screen, so nothing of the app is left to ask. */
export function UntilInstalling({ children }: { children: ReactNode }) {
  const { installing } = useUpdateInstall();
  return installing === null ? children : <InstallingScreen {...installing} />;
}
