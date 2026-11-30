import { useState } from 'react';
import { Navigate, Outlet, useLocation, useMatch, useSearchParams } from 'react-router-dom';
import { ApiError } from '../api';
import { signInUrl } from '../api/http';
import { useMe } from '../queries';
import { legacySection, settingsPath } from '../settings/logic';
import { useBodyClass } from '../ui/useBodyClass';
import { Nav } from './Nav';
import { AccountsPanel } from './AccountsPanel';
import { AccountDialog, type DialogTarget } from './AccountDialog';

/**
 * The signed-in frame: nav bar, then the accounts side panel from the top with
 * the page beside it (brief 9, "side panel from the top"). The page fills the
 * `.col` column; on a desktop-width screen only the inner frames scroll.
 * Settings has its own section list in place of the accounts panel.
 */
export function AppShell() {
  useBodyClass('app');
  const me = useMe();
  const location = useLocation();
  const [params] = useSearchParams();
  const onBudget = useMatch('/budget') !== null;
  const onSettings = useMatch('/settings') !== null;
  const accountMatch = useMatch('/accounts/:accountId');
  const [dialog, setDialog] = useState<DialogTarget | null>(null);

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
      <Nav active={onSettings ? 'settings' : onBudget ? 'budget' : 'accounts'} />
      {onSettings ? (
        <main className="shell side top">
          <Outlet />
        </main>
      ) : (
        <main className={'shell side top' + (onBudget ? ' budget' : '')}>
          <aside className="pane accounts" aria-label="Accounts">
            <AccountsPanel activeId={accountMatch?.params.accountId} onAdd={() => setDialog({ mode: 'add' })} onEdit={(id) => setDialog({ mode: 'edit', id })} />
          </aside>
          <Outlet />
        </main>
      )}
      {dialog && <AccountDialog target={dialog} onClose={() => setDialog(null)} />}
    </>
  );
}
