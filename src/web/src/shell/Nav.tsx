import { Wordmark } from '../ui/Wordmark';
import { Link, useLocation, useNavigate } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api, ApiError } from '../api';
import { SIGN_IN_PATH } from '../api/http';
import { budgetIdOf, budgetPath, budgetToOpen, lastBudget } from '../budgets/paths';
import { L } from '../labels';
import { useAuthConfig, useBudgets } from '../queries';
import { SETTINGS_PATH } from '../settings/logic';
import { useToast } from '../ui/Toast';
import { useUndoHistory } from './UndoProvider';

export function Nav() {
  const { data: config } = useAuthConfig();
  const { data: budgets } = useBudgets();
  const { pathname } = useLocation();
  const qc = useQueryClient();
  const navigate = useNavigate();
  const toast = useToast();
  const undo = useUndoHistory();

  // The budget Budget and Accounts go to: the one in the address, or elsewhere (Settings) the one `/` would open. The
  // budget menu itself is in the side panel of a budget's pages, not here.
  const inAddress = budgetIdOf(pathname);
  const current = budgets ? (inAddress !== null ? budgets.find((b) => b.id === inAddress) : budgetToOpen(budgets, lastBudget())) ?? null : null;
  const active = pathname.startsWith(SETTINGS_PATH) ? 'settings'
    : /^\/b\/[^/]+\/budget/.test(pathname) ? 'budget' : /^\/b\/[^/]+\/accounts/.test(pathname) ? 'accounts' : null;

  async function signOut() {
    try {
      await api.logout();
    } catch (e) {
      // 401: the session had already ended, so this browser is signed out anyway.
      if (!(e instanceof ApiError && e.status === 401)) {
        toast('Could not reach the server to sign out. You may still be signed in.');
        return;
      }
    }
    qc.clear();
    undo.clear();
    navigate(SIGN_IN_PATH, { replace: true });
  }

  return (
    <header className="nav">
      <Link className="brand" to="/"><Wordmark name={config?.appName ?? ''} /></Link>
      <nav aria-label="Main">
        <Link to={current ? budgetPath(current.id) : '/budget'} aria-current={active === 'budget' ? 'page' : undefined}>{L.budget}</Link>
        <Link to={current ? budgetPath(current.id, 'accounts') : '/accounts'} aria-current={active === 'accounts' ? 'page' : undefined}>{L.accounts}</Link>
        <Link to={SETTINGS_PATH} className="right" aria-current={active === 'settings' ? 'page' : undefined}>{L.settings}</Link>
        <button type="button" className="navlink" onClick={() => void signOut()}>{L.signOut}</button>
      </nav>
    </header>
  );
}
