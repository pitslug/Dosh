import { useEffect, useState } from 'react';
import { Navigate, Outlet, useLocation, useMatch, useSearchParams } from 'react-router-dom';
import { ApiError } from '../api';
import { signInUrl } from '../api/http';
import { useMe } from '../queries';
import { useBodyClass } from '../ui/useBodyClass';
import { Nav } from './Nav';
import { AccountsPanel } from './AccountsPanel';
import { AccountDialog, type DialogTarget } from './AccountDialog';
import { signInErrorText } from '../labels';
import { SettingsDialog, type SettingsTab } from './SettingsDialog';

const TABS: readonly SettingsTab[] = ['budget', 'me', 'people', 'signin'];
const asTab = (v: string | null): SettingsTab | null => (TABS.find((t) => t === v) ?? null);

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
  // Coming back from a single-sign-on round trip: ?settings=<tab> reopens Settings, and ?error=<code> says why it failed.
  const [params, setParams] = useSearchParams();
  const [settings, setSettings] = useState<{ tab: SettingsTab; notice: string } | null>(() => {
    const tab = asTab(params.get('settings'));
    return tab ? { tab, notice: signInErrorText(params.get('error')) } : null;
  });
  useEffect(() => {
    if (!params.has('settings')) return;
    const rest = new URLSearchParams(params);
    rest.delete('settings');
    rest.delete('error');
    setParams(rest, { replace: true });
  }, [params, setParams]);

  // The session check on load: no session goes to sign-in, remembering where it was.
  if (me.error instanceof ApiError && me.error.status === 401) return <Navigate to={signInUrl(location)} replace />;
  if (me.error) return <p className="pane pad" role="alert" style={{ margin: 20 }}>{me.error.message} Reload the page to try again.</p>;
  if (!me.data) return null;

  return (
    <>
      <Nav active={onBudget ? 'budget' : 'accounts'} onSettings={() => setSettings({ tab: 'budget', notice: '' })} />
      <main className={'shell side top' + (onBudget ? ' budget' : '')}>
        <aside className="pane accounts" aria-label="Accounts">
          <AccountsPanel activeId={accountMatch?.params.accountId} onAdd={() => setDialog({ mode: 'add' })} onEdit={(id) => setDialog({ mode: 'edit', id })} />
        </aside>
        <Outlet />
      </main>
      {dialog && <AccountDialog target={dialog} onClose={() => setDialog(null)} />}
      {settings && <SettingsDialog me={me.data} initialTab={settings.tab} notice={settings.notice} onClose={() => setSettings(null)} />}
    </>
  );
}
