import { Link, useNavigate } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api } from '../api';
import { SIGN_IN_PATH } from '../api/http';
import { L } from '../labels';
import { useAuthConfig } from '../queries';

export function Nav({ active }: { active: 'budget' | 'accounts' }) {
  const { data: config } = useAuthConfig();
  const qc = useQueryClient();
  const navigate = useNavigate();

  async function signOut() {
    try { await api.logout(); } finally {
      qc.clear();
      navigate(SIGN_IN_PATH, { replace: true });
    }
  }

  return (
    <header className="nav">
      <Link className="brand" to="/budget">{config?.appName ?? ''}</Link>
      <nav aria-label="Main">
        <Link to="/budget" aria-current={active === 'budget' ? 'page' : undefined}>{L.budget}</Link>
        <Link to="/accounts" aria-current={active === 'accounts' ? 'page' : undefined}>{L.accounts}</Link>
        <button type="button" className="navlink" onClick={() => void signOut()}>{L.signOut}</button>
      </nav>
    </header>
  );
}
