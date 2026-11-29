import { useState } from 'react';
import { Outlet, useMatch } from 'react-router-dom';
import { useMe } from '../queries';
import { useBodyClass } from '../ui/useBodyClass';
import { Nav } from './Nav';
import { AccountsPanel } from './AccountsPanel';
import { AccountDialog, type DialogTarget } from './AccountDialog';

/**
 * The signed-in frame: nav bar, then the accounts side panel from the top with
 * the page beside it (brief 9, "side panel from the top"). The page fills the
 * `.col` column; on a desktop-width screen only the inner frames scroll.
 */
export function AppShell() {
  useBodyClass('app');
  const me = useMe();
  const onBudget = useMatch('/budget') !== null;
  const accountMatch = useMatch('/accounts/:accountId');
  const [dialog, setDialog] = useState<DialogTarget | null>(null);

  // A 401 sends the browser to the sign-in page; until then, draw nothing.
  if (!me.data) return null;

  return (
    <>
      <Nav active={onBudget ? 'budget' : 'accounts'} />
      <main className={'shell side top' + (onBudget ? ' budget' : '')}>
        <aside className="pane accounts" aria-label="Accounts">
          <AccountsPanel activeId={accountMatch?.params.accountId} onAdd={() => setDialog({ mode: 'add' })} onEdit={(id) => setDialog({ mode: 'edit', id })} />
        </aside>
        <Outlet />
      </main>
      {dialog && <AccountDialog target={dialog} onClose={() => setDialog(null)} />}
    </>
  );
}
