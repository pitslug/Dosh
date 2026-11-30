import { Link, useNavigate } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api, ApiError } from '../api';
import { SIGN_IN_PATH } from '../api/http';
import { L } from '../labels';
import { useAuthConfig } from '../queries';
import { SETTINGS_PATH } from '../settings/logic';
import { useToast } from '../ui/Toast';

export function Nav({ active }: { active: 'budget' | 'accounts' | 'settings' }) {
  const { data: config } = useAuthConfig();
  const qc = useQueryClient();
  const navigate = useNavigate();
  const toast = useToast();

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
      <Link className="brand" to="/budget">{config?.appName ?? ''}</Link>
      <nav aria-label="Main">
        <Link to="/budget" aria-current={active === 'budget' ? 'page' : undefined}>{L.budget}</Link>
        <Link to="/accounts" aria-current={active === 'accounts' ? 'page' : undefined}>{L.accounts}</Link>
        <Link to={SETTINGS_PATH} className="right" aria-current={active === 'settings' ? 'page' : undefined}>{L.settings}</Link>
        <button type="button" className="navlink" onClick={() => void signOut()}>{L.signOut}</button>
      </nav>
    </header>
  );
}
