import { useRef, useState, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api, ApiError, errorText } from '../api';
import { SignInSetupPreview } from '../dev/preview';
import type { ProviderTest, SignInSettings, SignInSettingsUpdate } from '../api/types';
import { keys } from '../queries';
import { useToast } from '../ui/Toast';
import { FreshProof, useFreshSignIn } from './FreshSignIn';
import { changedFields, changesIssuer, isStaleSettings, DRAFT_KEY, draftOf, formFromSettings, withDraft, type SignInForm } from './signInSettings';

const FROM_ENV = 'Set by the server’s configuration';

function session(): Storage | null {
  try { return window.sessionStorage; } catch { return null; }
}

function Row({ id, label, fixed, children, note }: { id: string; label: string; fixed?: boolean; children: ReactNode; note?: ReactNode }) {
  return (
    <div className="field sm">
      <label htmlFor={id}>{label}</label>
      {children}
      {fixed && <small className="fixed">{FROM_ENV}</small>}
      {note}
    </div>
  );
}

function Editor({ settings, onSaved, onStale }: { settings: SignInSettings; onSaved: (s: SignInSettings) => void; onStale: (message: string) => void }) {
  // A draft kept across the single-sign-on round trip is laid over the saved values once, then dropped.
  const [f, setF] = useState<SignInForm>(() => {
    const store = session();
    const draft = withDraft(formFromSettings(settings), store?.getItem(DRAFT_KEY) ?? null);
    store?.removeItem(DRAFT_KEY);
    return draft;
  });
  const [test, setTest] = useState<ProviderTest | null>(null);
  const [testing, setTesting] = useState(false);
  // Changing the issuer disconnects everyone connected through it: Save waits for an explicit "I understand".
  const [understood, setUnderstood] = useState(false);
  const [copied, setCopied] = useState(false);
  const fresh = useFreshSignIn();
  const toast = useToast();
  const set = <K extends keyof SignInForm>(k: K, v: SignInForm[K]) => { setF((p) => ({ ...p, [k]: v })); if (k === 'issuer') setUnderstood(false); };
  const o = settings.oidc;
  const body = changedFields(settings, f);
  const issuerChange = changesIssuer(body);
  const disconnects = issuerChange && o.linkedUsers > 0;

  // A change the server refused only for want of proof, held in memory (never stored) so Confirm resends exactly
  // it, typed secret included, although the secret box was emptied when it was first sent.
  const pending = useRef<SignInSettingsUpdate | null>(null);

  async function save(withPassword = false) {
    const send = withPassword && pending.current ? pending.current : body;
    if (!send || (!withPassword && disconnects && !understood)) return;
    pending.current = send;
    const saved = await fresh.run((pw) => api.updateSignInSettings(pw ? { ...send, currentPassword: pw } : send), withPassword, (e) => {
      if (!(e instanceof ApiError && e.status === 403 && e.freshSignIn)) pending.current = null;
      if (isStaleSettings(e)) onStale(e.message);
    });
    // The secret box is emptied once a request has been made, whether it worked or not.
    setF((p) => ({ ...p, clientSecret: '' }));
    if (saved) {
      pending.current = null;
      setUnderstood(false);
      setF(formFromSettings(saved));
      onSaved(saved);
      toast('Sign-in settings saved');
    }
  }

  async function runTest() {
    setTesting(true);
    setTest(null);
    try {
      setTest(await api.testSignInProvider(f.issuer.trim()));
    } catch (e) {
      setTest({ ok: false, detail: errorText(e) });
    } finally {
      setTesting(false);
    }
  }

  async function copy() {
    try {
      await navigator.clipboard.writeText(o.callbackUrl);
      setCopied(true);
    } catch {
      toast('Could not copy. Select the address and copy it yourself.');
    }
  }

  return (
    <>
      {!settings.keysInDataDir && (
        <p className="err" role="note">
          The server is not keeping its signing keys in its data folder, so a client secret cannot be saved and password sign-in cannot be turned off.
          Make the server&rsquo;s data folder writable, then restart it.
        </p>
      )}
      <label className="check">
        <input type="checkbox" checked={f.passwordEnabled} disabled={settings.passwordEnabled.fromEnvironment}
          onChange={(e) => set('passwordEnabled', e.target.checked)} />
        Allow signing in with a username and password
      </label>
      {settings.passwordEnabled.fromEnvironment && <small className="fixed">{FROM_ENV}</small>}

      <h3>Single sign-on</h3>
      <Row id="ss-issuer" label="Issuer address" fixed={o.issuer.fromEnvironment}
        note={test && <small className={test.ok ? 'pos' : 'neg'} role="status">{test.detail}</small>}>
        <div className="inline">
          <input id="ss-issuer" type="url" placeholder="https://" value={f.issuer} readOnly={o.issuer.fromEnvironment}
            onChange={(e) => set('issuer', e.target.value)} />
          <button type="button" className="btn ghost sm" disabled={!f.issuer.trim() || testing} onClick={() => void runTest()}>Test</button>
        </div>
      </Row>
      <p className="note">
        {o.linkedUsers === 1 ? '1 person is' : `${o.linkedUsers} people are`} connected through this provider.
      </p>
      <div className="two">
        <Row id="ss-client" label="Client id" fixed={o.clientId.fromEnvironment}>
          <input id="ss-client" value={f.clientId} readOnly={o.clientId.fromEnvironment} onChange={(e) => set('clientId', e.target.value)} />
        </Row>
        <Row id="ss-secret" label="Client secret" fixed={o.secretFromEnvironment}
          note={<small>{o.secretSet ? 'A secret is saved.' : 'No secret saved.'} It is never shown.</small>}>
          <input id="ss-secret" type="password" autoComplete="new-password" placeholder={o.secretSet ? 'Type a new one to replace it' : 'Type the secret'}
            value={f.clientSecret} readOnly={o.secretFromEnvironment} onChange={(e) => set('clientSecret', e.target.value)} />
        </Row>
      </div>
      {o.secretSet && !o.secretFromEnvironment && (
        <label className="check"><input type="checkbox" checked={f.clearSecret} onChange={(e) => set('clearSecret', e.target.checked)} /> Remove the saved secret</label>
      )}
      <div className="two">
        <Row id="ss-scopes" label="Scopes" fixed={o.scopes.fromEnvironment}>
          <input id="ss-scopes" value={f.scopes} readOnly={o.scopes.fromEnvironment} onChange={(e) => set('scopes', e.target.value)} />
        </Row>
        <Row id="ss-label" label="Button label" fixed={o.label.fromEnvironment}>
          <input id="ss-label" value={f.label} readOnly={o.label.fromEnvironment} onChange={(e) => set('label', e.target.value)} />
        </Row>
      </div>
      <label className="check">
        <input type="checkbox" checked={f.autoCreate} disabled={o.autoCreate.fromEnvironment} onChange={(e) => set('autoCreate', e.target.checked)} />
        Create an account automatically for anyone the provider lets in
      </label>
      {o.autoCreate.fromEnvironment && <small className="fixed">{FROM_ENV}</small>}
      {settings.warnings.map((w) => <p key={w} className="err" role="note">{w}</p>)}
      {f.autoCreate && !o.autoCreate.value && <p className="note">Once saved, anyone the provider lets use this client will get an account here.</p>}

      <div className="field sm">
        <label htmlFor="ss-callback">Callback address to give the provider</label>
        <div className="inline">
          <input id="ss-callback" value={o.callbackUrl} readOnly onFocus={(e) => e.currentTarget.select()} />
          <button type="button" className="btn ghost sm" onClick={() => void copy()}>{copied ? 'Copied' : 'Copy'}</button>
        </div>
      </div>

      {disconnects && (
        <div className="warnbox" role="alert">
          <b>{o.linkedUsers === 1 ? '1 person will be disconnected' : `${o.linkedUsers} people will be disconnected`} from single sign-on.</b>
          <p>
            A new issuer is a different provider, so every connection through the current one stops working. Anyone who can only sign in that way is
            signed out and must be given a password, or connect again, before they can get back in.
          </p>
          <label className="check">
            <input type="checkbox" checked={understood} onChange={(e) => setUnderstood(e.target.checked)} />
            I understand {o.linkedUsers === 1 ? '1 person' : `${o.linkedUsers} people`} will be disconnected
          </label>
        </div>
      )}
      <div className="btnrow">
        <button type="button" className="btn blue" disabled={!body || fresh.busy || (disconnects && !understood)} onClick={() => void save()}>
          Save sign-in settings
        </button>
        <button type="button" className="btn ghost" disabled={fresh.busy} onClick={() => { setF(formFromSettings(settings)); setUnderstood(false); fresh.reset(); pending.current = null; }}>
          Undo changes
        </button>
      </div>
      <FreshProof fresh={fresh} idPrefix="ss" tab="signin" onRetry={() => void save(true)}
        beforeLeave={() => session()?.setItem(DRAFT_KEY, JSON.stringify(draftOf(f)))} />
    </>
  );
}

/** "Signing in" (admin): password sign-in and single sign-on, where the server lets the app set them. */
export function SignInPanel() {
  const { data, error, refetch } = useQuery({ queryKey: keys.signInSettings, queryFn: () => api.getSignInSettings() });
  const qc = useQueryClient();
  // Someone else saved first: their settings are loaded into a fresh form (nothing typed into the secret or a
  // password survives), and the server's message stays above it until the next save.
  const [stale, setStale] = useState('');
  const [reloads, setReloads] = useState(0);
  if (error) return <p className="err" role="alert">{error.message}</p>;
  if (!data) return <p aria-busy="true">Loading</p>;
  return (
    <>
      <SignInSetupPreview onChange={() => void refetch()} />
      {stale && <p className="err" role="alert">{stale}</p>}
      <Editor key={`${reloads}:${JSON.stringify(data)}`} settings={data}
        onStale={(message) => { setStale(message); void refetch().then(() => setReloads((n) => n + 1)); }}
        onSaved={(s) => {
          setStale('');
          qc.setQueryData(keys.signInSettings, s);
          void qc.invalidateQueries({ queryKey: keys.authConfig });
          void qc.invalidateQueries({ queryKey: keys.users });
        }} />
    </>
  );
}
