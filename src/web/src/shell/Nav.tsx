import { Link, useNavigate } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api } from '../api';
import { SIGN_IN_PATH } from '../api/http';
import { L } from '../labels';
import { useAuthConfig } from '../queries';
import { useToast } from '../ui/Toast';

export function Nav({ active, onSettings }: { active: 'budget' | 'accounts'; onSettings: () => void }) {
  const { data: config } = useAuthConfig();
  const qc = useQueryClient();
  const navigate = useNavigate();
  const toast = useToast();

  async function signOut() {
    try {
      await api.logout();
    } catch {
      toast('Could not reach the server to sign out. You may still be signed in.');
      return;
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
        <button type="button" className="navlink" onClick={onSettings}>{L.settings}</button>
        <button type="button" className="navlink" onClick={() => void signOut()}>{L.signOut}</button>
      </nav>
    </header>
  );
}
