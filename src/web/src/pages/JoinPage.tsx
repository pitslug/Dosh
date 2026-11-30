import { Wordmark } from '../ui/Wordmark';
import { useEffect, useLayoutEffect, useState, type FormEvent } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api, ApiError, errorText } from '../api';
import type { InviteLookup } from '../api/types';
import { keys, useAuthConfig, useMe } from '../queries';
import { joinErrorText, readInviteToken } from '../settings/logic';
import { useBodyClass } from '../ui/useBodyClass';
import { SsoButton } from '../ui/SsoButton';

type Look = { state: 'loading' } | { state: 'ok'; invite: InviteLookup } | { state: 'dead'; message: string } | { state: 'none' };

/**
 * The invited person's landing page, `/join#<token>` (SPEC 4.1b). The token is read from the fragment once, taken
 * out of the address before any request is made, and kept in this component's state only: never in browser
 * storage, never in a URL the server sees. The page does not say who sent the invite.
 */
export function JoinPage() {
  // Opening another invite link while this page is showing changes only the fragment: start again with it.
  const [opened, setOpened] = useState(0);
  useEffect(() => {
    const again = () => { if (window.location.hash) setOpened((n) => n + 1); };
    window.addEventListener('hashchange', again);
    return () => window.removeEventListener('hashchange', again);
  }, []);
  return <JoinCard key={opened} />;
}

function JoinCard() {
  useBodyClass('signin');
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const { data: config } = useAuthConfig();
  const me = useMe();
  // Reading only: the address is cleared in the layout effect below, which runs before any request starts.
  const [token] = useState(() => readInviteToken(window.location.hash));
  const [look, setLook] = useState<Look>(() => (token ? { state: 'loading' } : { state: 'none' }));
  const [f, setF] = useState({ name: '', username: '', password: '', again: '' });
  const [problem, setProblem] = useState('');
  const [busy, setBusy] = useState(false);
  const refusal = params.get('error');
  const refusalText = joinErrorText(refusal);

  useLayoutEffect(() => {
    if (window.location.hash) window.history.replaceState(window.history.state, '', window.location.pathname + window.location.search);
  }, []);

  useEffect(() => {
    if (!token) return;
    let live = true;
    api.lookupInvite(token).then(
      (invite) => {
        if (!live) return;
        setLook({ state: 'ok', invite });
        setF((p) => ({ ...p, name: invite.displayName, username: invite.suggestedUsername }));
      },
      (e: unknown) => { if (live) setLook({ state: 'dead', message: errorText(e) }); },
    );
    return () => { live = false; };
  }, [token]);

  const signedIn = !!me.data;
  // A single-sign-on join comes back here signed in, with no fragment and no error: go on to the budget.
  const arrived = !token && !refusal && signedIn;
  useEffect(() => { if (arrived) navigate('/budget', { replace: true }); }, [arrived, navigate]);

  async function signOut() {
    try {
      await api.logout();
    } catch (e) {
      // A 401 means the session had already ended: that is signed out, and the token in memory is still good.
      if (!(e instanceof ApiError && e.status === 401)) {
        setProblem('Could not reach the server to sign out. You may still be signed in.');
        return;
      }
    }
    qc.removeQueries({ queryKey: keys.me });
    await me.refetch();
  }

  function joined() {
    void qc.invalidateQueries({ queryKey: keys.authConfig });
    qc.removeQueries({ queryKey: keys.me });
    navigate('/budget', { replace: true });
  }

  async function withPassword() {
    setProblem('');
    const sent = { ...f };
    setF((p) => ({ ...p, password: '', again: '' })); // the boxes are emptied as the request goes
    if (!sent.name.trim() || !sent.username.trim()) return setProblem('Fill in your name and a username.');
    if (!sent.password) return setProblem('Choose a password.');
    if (sent.password !== sent.again) return setProblem('The two passwords do not match. Type them again.');
    setBusy(true);
    try {
      await api.acceptInvite({ token, username: sent.username.trim(), displayName: sent.name.trim(), password: sent.password });
      joined();
    } catch (err) {
      setProblem(errorText(err));
    } finally {
      setBusy(false);
    }
  }

  /** Enter in the form: the password join when passwords are allowed, otherwise the single-sign-on join. */
  function submit(e: FormEvent) {
    e.preventDefault();
    if (look.state !== 'ok' || signedIn || busy) return;
    if (look.invite.passwordEnabled) void withPassword();
    else if (look.invite.oidcEnabled) void withSso();
  }

  async function withSso() {
    setProblem('');
    if (!f.name.trim() || !f.username.trim()) return setProblem('Fill in your name and a username.');
    setF((p) => ({ ...p, password: '', again: '' }));
    setBusy(true);
    try {
      const { url } = await api.startInviteOidc({ token, username: f.username.trim(), displayName: f.name.trim() });
      window.location.assign(url);
    } catch (err) {
      setProblem(errorText(err));
      setBusy(false);
    }
  }

  const appName = config?.appName ?? '';
  let body;
  if (refusal && !token) {
    body = (
      <>
        <h1>The invite was not used</h1>
        {refusalText
          ? <div className="error" role="alert">{refusalText}</div>
          : <p>Something went wrong. Open the invite link again to try once more.</p>}
      </>
    );
  } else if (look.state === 'none' && (me.isPending || arrived)) {
    body = <p aria-busy="true">Checking</p>;
  } else if (look.state === 'none') {
    body = <><h1>Open your invite link</h1><p>This page needs the whole invite link you were sent. Open it again, exactly as it arrived.</p></>;
  } else if (look.state === 'loading' || me.isPending) {
    body = <p aria-busy="true">Checking your invite</p>;
  } else if (look.state === 'dead') {
    body = <><h1>This invite link does not work</h1><div className="error" role="alert">{look.message}</div></>;
  } else if (signedIn) {
    body = (
      <>
        <h1>You are already signed in</h1>
        <p>You are signed in here as {me.data?.displayName}. Sign out first, then you can use this invite.</p>
        {problem && <div className="error" role="alert">{problem}</div>}
        <button type="button" className="btn blue" onClick={() => void signOut()}>Sign out</button>
        <button type="button" className="btn ghost" onClick={() => navigate('/budget')}>Go to the budget instead</button>
      </>
    );
  } else {
    const inv = look.invite;
    const pw = inv.passwordEnabled, sso = inv.oidcEnabled;
    body = (
      <>
        <h1>You are invited</h1>
        <p>You have been invited to this household’s budgets. Check your name, choose a username, then choose how you will sign in.</p>
        {problem && <div className="error" role="alert">{problem}</div>}
        <div className="field sm"><label htmlFor="lj-name">Your name</label>
          <input id="lj-name" autoComplete="name" value={f.name} onChange={(e) => setF({ ...f, name: e.target.value })} /></div>
        <div className="field sm"><label htmlFor="lj-user">Choose a username</label>
          <input id="lj-user" autoComplete="username" value={f.username} onChange={(e) => setF({ ...f, username: e.target.value })} /></div>
        {sso && <SsoButton variant={pw ? 'ghost' : 'blue'} iconUrl={inv.oidcIconUrl} disabled={busy} onClick={() => void withSso()}>Continue with {inv.oidcLabel}</SsoButton>}
        {sso && pw && <div className="or">or set a password</div>}
        {pw && (
          <>
            <div className="field sm"><label htmlFor="lj-pw">Choose a password</label>
              <input id="lj-pw" type="password" autoComplete="new-password" value={f.password} onChange={(e) => setF({ ...f, password: e.target.value })} />
              <small>At least 10 characters.</small></div>
            <div className="field sm"><label htmlFor="lj-pw2">Password again</label>
              <input id="lj-pw2" type="password" autoComplete="new-password" value={f.again} onChange={(e) => setF({ ...f, again: e.target.value })} /></div>
            <button type="submit" className="btn blue" disabled={busy}>Create my sign-in</button>
          </>
        )}
        {!pw && !sso && <p role="alert">Sign-in is not set up on this server. Ask whoever runs it to turn on password or single sign-on.</p>}
        <p className="note" style={{ fontSize: 13 }}>This link works once. If it stops working, ask for a new one.</p>
      </>
    );
  }

  return (
    <div>
      <form className="card" onSubmit={submit} noValidate aria-busy={busy}>
        <div className="wordmark"><Wordmark name={appName} /></div>
        {body}
      </form>
    </div>
  );
}
