import { useRef, useState, type FormEvent } from 'react';
import { useNavigate } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api, ApiError } from '../api';
import { SIGN_IN_PATH } from '../api/http';
import type { Me, UpdateUserRequest, UserSummary } from '../api/types';
import { keys } from '../queries';
import { useToast } from '../ui/Toast';
import { FreshProof, useFreshSignIn } from './FreshSignIn';

/** After an administrator changes their own password: this browser stays signed in, every other session ends. */
export const OWN_PASSWORD_CHANGED = 'Your password was changed. Other devices have been signed out.';
/** Shown on the sign-in page if, after that, this browser turns out to be signed out too. */
export const OWN_PASSWORD_SIGNED_OUT = 'Your password was changed, so you were signed out. Sign in with the new password.';

type Send = (currentPassword?: string) => Promise<UserSummary>;
type Act = (send: Send, done: (u: UserSummary) => void) => Promise<boolean>;

function UserRow({ u, me, act }: { u: UserSummary; me: Me; act: Act }) {
  const [resetting, setResetting] = useState(false);
  const [password, setPassword] = useState('');
  const qc = useQueryClient();
  const toast = useToast();
  const navigate = useNavigate();
  const self = u.id === me.id;

  function update(body: UpdateUserRequest, done: string) {
    return act((pw) => api.updateUser(u.id, pw ? { ...body, currentPassword: pw } : body), () => {
      void qc.invalidateQueries({ queryKey: keys.users });
      if (self && body.password) {
        // The server keeps this browser signed in and ends the others. Check the session rather than assume it.
        void qc.fetchQuery({ queryKey: keys.me, queryFn: () => api.getMe(), staleTime: 0 })
          .then(() => toast(OWN_PASSWORD_CHANGED))
          .catch((e: unknown) => {
            if (e instanceof ApiError && e.status === 401) {
              qc.clear();
              navigate(SIGN_IN_PATH, { replace: true, state: { notice: OWN_PASSWORD_SIGNED_OUT } });
            } else toast(OWN_PASSWORD_CHANGED);
          });
        return;
      }
      toast(done);
    });
  }
  async function reset(e: FormEvent) {
    e.preventDefault();
    const sent = password;
    setPassword(''); // the box is emptied as the request goes
    if (await update({ password: sent }, `New password set for ${u.displayName}. They have been signed out everywhere.`)) setResetting(false);
  }

  return (
    <li>
      <span>
        <b>{u.displayName}</b> {u.username}
        <small>{[self && 'You', u.isAdmin && 'Administrator', u.isDisabled && 'Turned off', u.hasPassword ? 'Has a password' : 'No password',
          u.hasOidc ? 'Single sign-on connected' : 'Single sign-on not connected'].filter(Boolean).join(', ')}</small>
      </span>
      <span className="acts">
        {resetting ? (
          <form onSubmit={(e) => void reset(e)} className="mname">
            <input type="password" autoComplete="new-password" aria-label={`New password for ${u.displayName}`} placeholder="At least 10 characters" value={password} autoFocus
              onChange={(e) => setPassword(e.target.value)} onKeyDown={(e) => { if (e.key === 'Escape') { e.stopPropagation(); setResetting(false); } }} />
            <button type="submit" className="btn ghost sm" disabled={!password}>Set</button>
            <button type="button" className="btn ghost sm" onClick={() => setResetting(false)}>Cancel</button>
          </form>
        ) : (
          <>
            <button type="button" className="btn ghost sm" onClick={() => setResetting(true)} aria-label={`Set a password for ${u.displayName}`}>Set password</button>
            <button type="button" className="btn ghost sm" aria-label={`${u.isAdmin ? 'Remove administrator from' : 'Make administrator'} ${u.displayName}`}
              onClick={() => void update({ isAdmin: !u.isAdmin }, `${u.displayName} ${u.isAdmin ? 'is no longer an administrator' : 'is now an administrator'}`)}>
              {u.isAdmin ? 'Remove administrator' : 'Make administrator'}
            </button>
            <button type="button" className="btn ghost sm" aria-label={`${u.isDisabled ? 'Turn on' : 'Turn off'} ${u.displayName}`}
              onClick={() => void update({ isDisabled: !u.isDisabled }, `${u.displayName} ${u.isDisabled ? 'turned on' : 'turned off'}`)}>
              {u.isDisabled ? 'Turn on' : 'Turn off'}
            </button>
          </>
        )}
      </span>
    </li>
  );
}

function AddUser({ act }: { act: Act }) {
  const [f, setF] = useState({ username: '', displayName: '', password: '', isAdmin: false });
  const qc = useQueryClient();
  const toast = useToast();
  async function submit(e: FormEvent) {
    e.preventDefault();
    const body = { username: f.username.trim(), displayName: f.displayName.trim(), isAdmin: f.isAdmin, ...(f.password ? { password: f.password } : {}) };
    setF((p) => ({ ...p, password: '' })); // the box is emptied as the request goes
    await act((pw) => api.createUser(pw ? { ...body, currentPassword: pw } : body), (u) => {
      void qc.invalidateQueries({ queryKey: keys.users });
      toast(`${u.displayName} added`);
      setF({ username: '', displayName: '', password: '', isAdmin: false });
    });
  }
  return (
    <form className="subform" onSubmit={(e) => void submit(e)}>
      <h3>Add a person</h3>
      <div className="two">
        <div className="field sm"><label htmlFor="nu-dn">Name</label><input id="nu-dn" value={f.displayName} onChange={(e) => setF({ ...f, displayName: e.target.value })} /></div>
        <div className="field sm"><label htmlFor="nu-un">Username</label><input id="nu-un" autoComplete="off" value={f.username} onChange={(e) => setF({ ...f, username: e.target.value })} /></div>
      </div>
      <div className="field sm">
        <label htmlFor="nu-pw">Temporary password (leave empty for single sign-on only)</label>
        <input id="nu-pw" type="password" autoComplete="new-password" value={f.password} onChange={(e) => setF({ ...f, password: e.target.value })} />
      </div>
      <label className="check"><input type="checkbox" checked={f.isAdmin} onChange={(e) => setF({ ...f, isAdmin: e.target.checked })} /> Administrator</label>
      <div className="btnrow"><button type="submit" className="btn blue" disabled={!f.username.trim() || !f.displayName.trim()}>Add person</button></div>
    </form>
  );
}

/**
 * People (admin). Adding someone, setting a password, making an administrator
 * and turning someone back on need the acting administrator to confirm it is
 * them (SPEC 4.1a); the server says when, and the same step as Signing in asks.
 * A request refused for proof is held in memory only, never stored, until it is
 * confirmed or another action replaces it.
 */
export function People({ me }: { me: Me }) {
  const { data: users, error } = useQuery({ queryKey: keys.users, queryFn: () => api.listUsers() });
  const fresh = useFreshSignIn();
  const pending = useRef<{ send: Send; done: (u: UserSummary) => void } | null>(null);

  const act: Act = async (send, done) => {
    pending.current = { send, done };
    const r = await fresh.run(send);
    if (r === undefined) return false;
    pending.current = null;
    done(r);
    return true;
  };
  async function retry() {
    const p = pending.current;
    if (!p) return;
    const r = await fresh.run(p.send, true);
    if (r === undefined) return;
    pending.current = null;
    p.done(r);
  }

  return (
    <>
      {error && <p className="err" role="alert">{error.message}</p>}
      {users && <ul className="mlist">{users.map((u) => <UserRow key={u.id} u={u} me={me} act={act} />)}</ul>}
      <FreshProof fresh={fresh} idPrefix="people" tab="people" onRetry={() => void retry()} />
      <AddUser act={act} />
    </>
  );
}
