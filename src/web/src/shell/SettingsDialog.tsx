import { useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../api';
import type { Me, UserSummary, Weekday } from '../api/types';
import { WEEKDAY_NAME, WEEKDAYS } from '../dates';
import { L } from '../labels';
import { keys, useSettings } from '../queries';
import { Dialog } from '../ui/Dialog';
import { useToast } from '../ui/Toast';
import { MySignIn } from './MySignIn';
import { SignInPanel } from './SignInPanel';

function WeekdaySetting() {
  const { data, error } = useSettings();
  const qc = useQueryClient();
  const toast = useToast();
  const [problem, setProblem] = useState('');
  async function change(weekCountWeekday: Weekday) {
    setProblem('');
    try {
      await api.updateSettings({ weekCountWeekday });
      await Promise.all([qc.invalidateQueries({ queryKey: keys.settings }), qc.invalidateQueries({ queryKey: keys.budgetAll })]);
      toast(`Weeks are now counted by ${WEEKDAY_NAME[weekCountWeekday]}s`);
    } catch (e) {
      setProblem(errorText(e));
    }
  }
  return (
    <>
      <div className="field sm">
        <label htmlFor="set-weekday">Weekday used to count weeks</label>
        <select id="set-weekday" value={data?.weekCountWeekday ?? ''} disabled={!data} onChange={(e) => void change(e.target.value as Weekday)}>
          {!data && <option value="">Loading</option>}
          {WEEKDAYS.map((w) => <option key={w} value={w}>{WEEKDAY_NAME[w]}</option>)}
        </select>
      </div>
      <p className="note">A weekly amount needs one week of money for each time this weekday falls in the month, so some months need 4 weeks and some 5.</p>
      {(problem || error) && <p className="err" role="alert">{problem || error?.message}</p>}
    </>
  );
}

function UserRow({ u, me, onError }: { u: UserSummary; me: Me; onError: (m: string) => void }) {
  const [resetting, setResetting] = useState(false);
  const [password, setPassword] = useState('');
  const qc = useQueryClient();
  const toast = useToast();
  async function update(body: Parameters<typeof api.updateUser>[1], done: string) {
    onError('');
    try {
      await api.updateUser(u.id, body);
      await qc.invalidateQueries({ queryKey: keys.users });
      toast(done);
      return true;
    } catch (e) {
      onError(errorText(e));
      return false;
    }
  }
  async function reset(e: FormEvent) {
    e.preventDefault();
    const sent = password;
    setPassword(''); // never kept after a request, whatever the answer
    if (await update({ password: sent }, `New password set for ${u.displayName}. Their other sessions have ended.`)) setResetting(false);
  }
  return (
    <li>
      <span>
        <b>{u.displayName}</b> {u.username}
        <small>{[u.id === me.id && 'You', u.isAdmin && 'Administrator', u.isDisabled && 'Turned off', u.hasPassword ? 'Has a password' : 'No password',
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
            <button type="button" className="btn ghost sm" onClick={() => setResetting(true)} aria-label={`Reset password for ${u.displayName}`}>Reset password</button>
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

function AddUser({ onError }: { onError: (m: string) => void }) {
  const [f, setF] = useState({ username: '', displayName: '', password: '', isAdmin: false });
  const [busy, setBusy] = useState(false);
  const qc = useQueryClient();
  const toast = useToast();
  async function submit(e: FormEvent) {
    e.preventDefault();
    onError('');
    setBusy(true);
    const password = f.password;
    setF((p) => ({ ...p, password: '' })); // never kept after a request, whatever the answer
    try {
      const u = await api.createUser({ username: f.username.trim(), displayName: f.displayName.trim(), isAdmin: f.isAdmin, ...(password ? { password } : {}) });
      await qc.invalidateQueries({ queryKey: keys.users });
      toast(`${u.displayName} added`);
      setF({ username: '', displayName: '', password: '', isAdmin: false });
    } catch (err) {
      onError(errorText(err));
    } finally {
      setBusy(false);
    }
  }
  return (
    <form className="subform" onSubmit={(e) => void submit(e)}>
      <h3>Add a person</h3>
      <div className="two">
        <div className="field sm"><label htmlFor="nu-dn">Name</label><input id="nu-dn" value={f.displayName} onChange={(e) => setF({ ...f, displayName: e.target.value })} /></div>
        <div className="field sm"><label htmlFor="nu-un">Username</label><input id="nu-un" autoComplete="off" value={f.username} onChange={(e) => setF({ ...f, username: e.target.value })} /></div>
      </div>
      <div className="field sm">
        <label htmlFor="nu-pw">Password (leave empty for single sign-on only)</label>
        <input id="nu-pw" type="password" autoComplete="new-password" value={f.password} onChange={(e) => setF({ ...f, password: e.target.value })} />
      </div>
      <label className="check"><input type="checkbox" checked={f.isAdmin} onChange={(e) => setF({ ...f, isAdmin: e.target.checked })} /> Administrator</label>
      <div className="btnrow"><button type="submit" className="btn blue" disabled={busy || !f.username.trim() || !f.displayName.trim()}>Add person</button></div>
    </form>
  );
}

function Users({ me }: { me: Me }) {
  const { data: users, error } = useQuery({ queryKey: keys.users, queryFn: () => api.listUsers() });
  const [problem, setProblem] = useState('');
  return (
    <>
      {error && <p className="err" role="alert">{error.message}</p>}
      {users && <ul className="mlist">{users.map((u) => <UserRow key={u.id} u={u} me={me} onError={setProblem} />)}</ul>}
      {problem && <p className="err" role="alert">{problem}</p>}
      <AddUser onError={setProblem} />
    </>
  );
}

export type SettingsTab = 'budget' | 'me' | 'people' | 'signin';
const TABS: readonly (readonly [SettingsTab, string, boolean])[] = [
  ['budget', 'This budget', false], ['me', 'My sign-in', false], ['people', 'People', true], ['signin', 'Signing in', true],
];

/**
 * Settings, in sections: the budget's own settings and the user's own sign-in
 * for everyone; the people who can sign in and how they sign in for an
 * administrator. `notice` is a message brought back from a single-sign-on round trip.
 */
export function SettingsDialog({ me, onClose, initialTab = 'budget', notice = '' }: { me: Me; onClose: () => void; initialTab?: SettingsTab; notice?: string }) {
  const tabs = TABS.filter(([, , adminOnly]) => !adminOnly || me.isAdmin);
  const [tab, setTab] = useState<SettingsTab>(tabs.some(([t]) => t === initialTab) ? initialTab : 'budget');
  return (
    <Dialog label={L.settings} onClose={onClose} wide>
      <h2>{L.settings}</h2>
      <div className="tabs" role="tablist" aria-label="Settings sections">
        {tabs.map(([t, text]) => (
          <button key={t} type="button" role="tab" id={`tab-${t}`} aria-selected={t === tab} aria-controls={`panel-${t}`} onClick={() => setTab(t)}>{text}</button>
        ))}
      </div>
      {notice && <p className="err" role="alert">{notice}</p>}
      <div className="tabpanel" role="tabpanel" id={`panel-${tab}`} aria-labelledby={`tab-${tab}`}>
        {tab === 'budget' && <WeekdaySetting />}
        {tab === 'me' && <MySignIn me={me} />}
        {tab === 'people' && me.isAdmin && (
          <>
            <p className="note">
              To add someone who will sign in with single sign-on, give them a temporary password here. They sign in with it, then choose
              Connect single sign-on under My sign-in themselves.
            </p>
            <Users me={me} />
          </>
        )}
        {tab === 'signin' && me.isAdmin && <SignInPanel />}
      </div>
      <div className="btnrow"><button type="button" className="btn ghost" onClick={onClose}>Close</button></div>
    </Dialog>
  );
}
