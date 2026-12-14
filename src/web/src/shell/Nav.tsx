import { Wordmark } from '../ui/Wordmark';
import { Link, useLocation, useNavigate } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api, ApiError } from '../api';
import { SIGN_IN_PATH } from '../api/http';
import { budgetIdOf, budgetPath, budgetToOpen, DEFAULT_REPORT_TAB, lastBudget, loanSimulatorPath, reportsPath } from '../budgets/paths';
import { L } from '../labels';
import { useAuthConfig, useBudgets } from '../queries';
import { SETTINGS_PATH } from '../settings/logic';
import { useToast } from '../ui/Toast';

export function Nav() {
  const { data: config } = useAuthConfig();
  const { data: budgets } = useBudgets();
  const { pathname } = useLocation();
  const qc = useQueryClient();
  const navigate = useNavigate();
  const toast = useToast();

  // The budget Budget and Accounts go to: the one in the address, or elsewhere (Settings) the one `/` would open. The
  // budget menu itself is in the side panel of a budget's pages, not here.
  const inAddress = budgetIdOf(pathname);
  const current = budgets ? (inAddress !== null ? budgets.find((b) => b.id === inAddress) : budgetToOpen(budgets, lastBudget())) ?? null : null;
  const active = pathname.startsWith(SETTINGS_PATH) ? 'settings'
    : /^\/b\/[^/]+\/budget/.test(pathname) ? 'budget' : /^\/b\/[^/]+\/accounts/.test(pathname) ? 'accounts'
    : /^\/b\/[^/]+\/loan-simulator/.test(pathname) ? 'simulator' : /^\/b\/[^/]+\/reports/.test(pathname) ? 'reports' : null;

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
    navigate(SIGN_IN_PATH, { replace: true });
  }

  return (
    <header className="nav">
      <Link className="brand" to="/"><Wordmark name={config?.appName ?? ''} /></Link>
      <nav aria-label="Main">
        <Link to={current ? budgetPath(current.id) : '/budget'} aria-current={active === 'budget' ? 'page' : undefined}>{L.budget}</Link>
        <Link to={current ? budgetPath(current.id, 'accounts') : '/accounts'} aria-current={active === 'accounts' ? 'page' : undefined}>{L.accounts}</Link>
        {/* SPEC 4.27: after Accounts (owner). Only a budget's page has it to go to. */}
        {current && <Link to={loanSimulatorPath(current.id)} aria-current={active === 'simulator' ? 'page' : undefined}>{L.loanSimulator}</Link>}
        {/* SPEC 4.28: after Loan simulator, current on any tab. */}
        {current && <Link to={reportsPath(current.id, DEFAULT_REPORT_TAB)} aria-current={active === 'reports' ? 'page' : undefined}>{L.reports}</Link>}
        <Link to={SETTINGS_PATH} className="right" aria-current={active === 'settings' ? 'page' : undefined}>{L.settings}</Link>
        <button type="button" className="navlink" onClick={() => void signOut()}>{L.signOut}</button>
      </nav>
    </header>
  );
}
