import { Navigate, Outlet, useLocation, useSearchParams } from 'react-router-dom';
import { ApiError } from '../api';
import { signInUrl } from '../api/http';
import { useMe } from '../queries';
import { legacySection, settingsPath } from '../settings/logic';
import { useBodyClass } from '../ui/useBodyClass';
import { Nav } from './Nav';
import { useBudgetGone } from './useBudgetGone';
import { useBudgetViewOnly } from './useBudgetViewOnly';

/**
 * The signed-in frame: the nav bar, then the page. A budget's pages bring their accounts side panel (BudgetFrame);
 * Settings has its own section list in place of it. On a desktop-width screen only the inner frames scroll.
 */
export function AppShell() {
  useBodyClass('app');
  useBudgetGone();
  useBudgetViewOnly();
  const me = useMe();
  const location = useLocation();
  const [params] = useSearchParams();

  // The session check on load: no session goes to sign-in, remembering where it was.
  if (me.error instanceof ApiError && me.error.status === 401) return <Navigate to={signInUrl(location)} replace />;
  if (me.error) return <p className="pane pad" role="alert" style={{ margin: 20 }}>{me.error.message} Reload the page to try again.</p>;
  if (!me.data) return null;

  // A single-sign-on round trip started from the old settings dialog comes back with ?settings=<tab>: carry it to the page.
  const legacy = legacySection(params.get('settings'));
  if (legacy) {
    const error = params.get('error');
    return <Navigate to={settingsPath(legacy, error ? { error } : {})} replace />;
  }

  return (
    <>
      <Nav />
      <Outlet />
    </>
  );
}

/** Settings sits in the same frame as a budget's pages, with its section list where the accounts panel would be. */
export function SettingsFrame() {
  return <main className="shell side top"><Outlet /></main>;
}
