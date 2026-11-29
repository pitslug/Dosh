import { useState } from 'react';
import { Navigate, Outlet, useLocation, useMatch } from 'react-router-dom';
import { ApiError } from '../api';
import { signInUrl } from '../api/http';
import { useMe } from '../queries';
import { useBodyClass } from '../ui/useBodyClass';
import { Nav } from './Nav';
import { AccountsPanel } from './AccountsPanel';
import { AccountDialog, type DialogTarget } from './AccountDialog';
import { SettingsDialog } from './SettingsDialog';

/**
 * The signed-in frame: nav bar, then the accounts side panel from the top with
 * the page beside it (brief 9, "side panel from the top"). The page fills the
 * `.col` column; on a desktop-width screen only the inner frames scroll.
 */
export function AppShell() {
  useBodyClass('app');
  const me = useMe();
  const location = useLocation();
  const onBudget = useMatch('/budget') !== null;
  const accountMatch = useMatch('/accounts/:accountId');
  const [dialog, setDialog] = useState<DialogTarget | null>(null);
  const [settings, setSettings] = useState(false);

  // The session check on load: no session goes to sign-in, remembering where it was.
  if (me.error instanceof ApiError && me.error.status === 401) return <Navigate to={signInUrl(location)} replace />;
  if (me.error) return <p className="pane pad" role="alert" style={{ margin: 20 }}>{me.error.message} Reload the page to try again.</p>;
  if (!me.data) return null;

  return (
    <>
      <Nav active={onBudget ? 'budget' : 'accounts'} onSettings={() => setSettings(true)} />
      <main className={'shell side top' + (onBudget ? ' budget' : '')}>
        <aside className="pane accounts" aria-label="Accounts">
          <AccountsPanel activeId={accountMatch?.params.accountId} onAdd={() => setDialog({ mode: 'add' })} onEdit={(id) => setDialog({ mode: 'edit', id })} />
        </aside>
        <Outlet />
      </main>
      {dialog && <AccountDialog target={dialog} onClose={() => setDialog(null)} />}
      {settings && <SettingsDialog me={me.data} onClose={() => setSettings(false)} />}
    </>
  );
}
