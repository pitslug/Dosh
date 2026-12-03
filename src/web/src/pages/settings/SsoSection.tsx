import { useEffect, useState, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../../api';
import type { ProviderTest, SignInSettings, UserSummary } from '../../api/types';
import { SignInSetupPreview } from '../../dev/preview';
import { keys } from '../../queries';
import { strandedPeople, wizardStart, type WizardStart } from '../../settings/logic';
import { FreshProof, settingsReturnUrl } from '../../shell/FreshSignIn';
import { changedFields, changesIssuer, DRAFT_KEY, draftOf, formFromSettings, isStaleSettings, settingsRequest, withDraft, type SignInForm, type SignInSettingsChange } from '../../shell/signInSettings';
import { SsoButtonPreview } from '../../ui/SsoButton';
import { useToast } from '../../ui/Toast';
import { SectionHead, type SectionProps } from './SectionHead';
import { useCopy, useGuarded } from './useGuarded';

const FROM_ENV = 'Set by the server’s configuration';

function session(): Storage | null {
  try { return window.sessionStorage; } catch { return null; }
}

type Mode = { kind: 'wizard'; step: 1 | 2 | 3 | 4 } | { kind: 'summary'; panel: 'none' | 'edit' | 'off' };
const modeOf = (start: WizardStart): Mode =>
  typeof start === 'number' ? { kind: 'wizard', step: start } : { kind: 'summary', panel: start === 'edit' ? 'edit' : 'none' };

/**
 * Single sign-on (admin), over the 4.1a endpoints: four guided steps until it is set up, then a summary. Every rule
 * the server enforces is explained where it bites, and the server's own refusal is shown when it says no.
 */
export function SsoSection({ me, titleRef, notice, go, returned, onSpent }: SectionProps & { returned: { step: string | null; error: boolean }; onSpent: () => void }) {
  const { data, error, refetch } = useQuery({ queryKey: keys.signInSettings, queryFn: () => api.getSignInSettings() });
  const users = useQuery({ queryKey: keys.users, queryFn: () => api.listUsers() });
  const [mode, setMode] = useState<Mode | null>(null);
  // Someone else saved first: their settings are loaded into a fresh form (nothing typed into the secret or a
  // password survives), and the server's message stays above it until the next save.
  const [stale, setStale] = useState('');
  const [reloads, setReloads] = useState(0);
  // A draft kept across a single-sign-on confirmation is read once, then dropped from session storage.
  const [draft] = useState(() => session()?.getItem(DRAFT_KEY) ?? null);
  useEffect(() => { session()?.removeItem(DRAFT_KEY); }, []);

  const configured = !!data?.oidc.issuer.value && !!data.oidc.clientId.value;
  // Where the section opens is decided once, when the settings arrive, from what the round trip brought back. That is
  // then spent (onSpent clears it in the page), so leaving the section and coming back opens it afresh.
  const [opening, setOpening] = useState(returned);
  const current: Mode | null = mode ?? (data ? modeOf(wizardStart({ configured, step: opening.step, error: opening.error, linked: me.hasOidc })) : null);
  useEffect(() => {
    if (!data || mode) return;
    setMode(current);
    if (opening.step || opening.error) onSpent();
  }, [data, mode, current, opening, onSpent]);
  const intro = current?.kind === 'summary'
    ? 'People can sign in through your own identity provider instead of, or as well as, a password.'
    : 'Let people sign in through your own identity provider. Four steps; each one opens when the one before it is done. Nothing changes for anyone until step 2 is saved.';

  return (
    <section aria-labelledby="sec-title">
      <SectionHead title="Single sign-on" intro={intro} titleRef={titleRef} notice={notice} />
      <SignInSetupPreview onChange={() => void refetch().then(() => { setOpening({ step: null, error: false }); setMode(null); setReloads((n) => n + 1); })} />
      {error && <p className="err" role="alert">{error.message}</p>}
      {!data && !error && <p aria-busy="true">Loading</p>}
      {stale && <p className="err" role="alert">{stale}</p>}
      {data && current && (
        <SsoBody key={reloads} settings={data} users={users.data ?? []} meLinked={me.hasOidc} mode={current} setMode={setMode} go={go}
          draft={reloads === 0 ? draft : null} returnedError={opening.error}
          onStale={(message) => { setStale(message); void refetch().then(() => setReloads((n) => n + 1)); }}
          onSaved={() => setStale('')} />
      )}
    </section>
  );
}

function SsoBody({ settings, users, meLinked, mode, setMode, go, draft, returnedError, onStale, onSaved }: {
  settings: SignInSettings; users: UserSummary[]; meLinked: boolean; mode: Mode; setMode: (m: Mode) => void; go: SectionProps['go'];
  draft: string | null; returnedError: boolean; onStale: (message: string) => void; onSaved: () => void;
}) {
  const qc = useQueryClient();
  const toast = useToast();
  const [f, setF] = useState<SignInForm>(() => withDraft(formFromSettings(settings), draft));
  const [understood, setUnderstood] = useState(false);
  const [test, setTest] = useState<ProviderTest | null>(null);
  const [testing, setTesting] = useState(false);
  const save = useGuarded();
  const link = useGuarded();
  // Any edit drops a change held for a fresh sign-in, so Confirm only ever sends what the form shows (and a new issuer needs a new tick).
  const set = <K extends keyof SignInForm>(k: K, v: SignInForm[K]) => { save.drop(); setF((p) => ({ ...p, [k]: v })); if (k === 'issuer') { setUnderstood(false); setTest(null); } };
  const o = settings.oidc;
  const keepDraft = () => session()?.setItem(DRAFT_KEY, JSON.stringify(draftOf(f)));

  async function runTest(issuer: string) {
    setTesting(true);
    setTest(null);
    try {
      setTest(await api.testSignInProvider(issuer.trim()));
    } catch (e) {
      setTest({ ok: false, detail: errorText(e) });
    } finally {
      setTesting(false);
    }
  }

  /**
   * Sends a change with the version the form was filled from; the held copy (typed secret included) is what Confirm
   * resends, although the secret box was emptied. Someone else's save meanwhile is refused by the server and reloads the form.
   */
  async function send(change: SignInSettingsChange, done: (s: SignInSettings) => void) {
    const body = settingsRequest(f, change);
    await save.act((pw) => api.updateSignInSettings(pw ? { ...body, currentPassword: pw } : body), (saved) => {
      setUnderstood(false);
      setF(formFromSettings(saved));
      qc.setQueryData(keys.signInSettings, saved);
      void qc.invalidateQueries({ queryKey: keys.authConfig });
      void qc.invalidateQueries({ queryKey: keys.users });
      onSaved();
      done(saved);
    }, (e) => { if (isStaleSettings(e)) onStale(e.message); });
    // The secret box is emptied once a request has been made, whether it worked or not.
    setF((p) => ({ ...p, clientSecret: '' }));
  }

  async function connect() {
    await link.act((pw) => api.startOidcLink({ ...(pw ? { currentPassword: pw } : {}), returnUrl: settingsReturnUrl('sso', { step: '4' }) }),
      ({ url }) => window.location.assign(url));
  }

  const passwordOn = settings.passwordEnabled.value;
  const notes = (
    <>
      {!settings.keysInDataDir && (
        <p className="failbox" role="note">
          The server is not keeping its signing keys in its data folder, so a client secret cannot be saved and password sign-in cannot be turned off.
          Make the server&rsquo;s data folder writable, then restart it.
        </p>
      )}
      {settings.warnings.map((w) => <p key={w} className="warnbox" role="note">{w}</p>)}
    </>
  );

  const offPanel = (where: 'step' | 'sum') => (
    <OffPanel where={where} settings={settings} users={users} meLinked={meLinked}
      onFinish={where === 'step' ? () => { setMode({ kind: 'summary', panel: 'none' }); toast('Single sign-on is set up. Passwords still work.'); } : () => setMode({ kind: 'summary', panel: 'none' })}
      onTurnedOff={() => setMode({ kind: 'summary', panel: 'none' })} onStale={onStale} />
  );

  if (mode.kind === 'wizard') {
    const cur = mode.step;
    const STEPS: readonly [string, string][] = [
      ['Provider details', 'The application you created at your provider'],
      ['Test the connection', 'Check this server can reach the provider'],
      ['Connect your own account', 'Sign in at the provider once, as yourself'],
      ['Turn off password sign-in', 'Optional, and only after step 3'],
    ];
    const saved = !!o.issuer.value && !!o.clientId.value;
    const doneLine = [`${f.issuer.trim() || o.issuer.value || ''}, client ${f.clientId.trim() || o.clientId.value || ''}`,
      saved ? 'Connection works. Saved and switched on.' : 'Connection works.', 'Your account is connected.', ''];
    const body = (n: number): ReactNode => {
      if (n === 1) {
        return (
          <>
            <ProviderFields prefix="w" settings={settings} f={f} set={set} locked={false} />
            <IconField prefix="w" settings={settings} label={f.label.trim() || 'Single sign-on'} />
            {notes}
            <div className="btnrow" style={{ marginTop: 0 }}>
              <button type="button" className="btn blue sm" disabled={!f.issuer.trim() || !f.clientId.trim()} onClick={() => { setTest(null); setMode({ kind: 'wizard', step: 2 }); }}>
                Next: test the connection
              </button>
            </div>
            <p className="note">Nothing is saved until step 2 passes.</p>
          </>
        );
      }
      if (n === 2) {
        const changes = changedFields(settings, f);
        return (
          <>
            <p>Checks that <b>{f.issuer.trim()}</b> answers as a sign-in provider and names itself with exactly that address. It cannot check the client ID or secret; step 3 does.</p>
            <div className="btnrow" style={{ marginTop: 0 }}>
              <button type="button" className={'btn sm ' + (test?.ok ? 'ghost' : 'blue')} disabled={testing} onClick={() => void runTest(f.issuer)}>{test ? 'Test again' : 'Test connection'}</button>
            </div>
            <TestResult test={test} />
            {test?.ok && (
              <>
                <div className="btnrow" style={{ marginTop: 0 }}>
                  <button type="button" className="btn blue sm" disabled={save.fresh.busy || !changes}
                    onClick={() => changes && void send(changes, () => { toast('Single sign-on saved and switched on'); setMode({ kind: 'wizard', step: 3 }); })}>
                    Save and switch on single sign-on
                  </button>
                </div>
                <p className="note">The sign-in page then shows the {f.label.trim() || 'Single sign-on'} button. Passwords keep working.</p>
              </>
            )}
            <FreshProof fresh={save.fresh} idPrefix="wiz-save" section="sso" step="2" onRetry={() => void save.retry()} onCancel={save.drop} beforeLeave={keepDraft} />
          </>
        );
      }
      if (n === 3) {
        return (
          <>
            <p>Sign in at the provider as yourself. This connects your account and proves the client ID, secret and callback address all work. You come straight back here.</p>
            {returnedError && (
              <div className="failbox" role="status">
                <p><b>The provider refused the sign-in.</b> Check the client ID, the secret and that the provider has the callback address exactly as shown in step 1.</p>
              </div>
            )}
            <div className="btnrow" style={{ marginTop: 0 }}>
              <button type="button" className="btn blue sm" disabled={link.fresh.busy} onClick={() => void connect()}>Connect my account</button>
            </div>
            <FreshProof fresh={link.fresh} idPrefix="wiz-link" section="sso" step="3" onRetry={() => void link.retry()} onCancel={link.drop} />
          </>
        );
      }
      return offPanel('step');
    };
    return (
      <ol className="steps">
        {STEPS.map(([t, s], i) => {
          const n = i + 1;
          const state = n < cur ? 'done' : n === cur ? 'cur' : 'locked';
          const sub = state === 'done' ? doneLine[i] : state === 'locked' ? `Available after step ${n - 1}` : s;
          return (
            <li key={n} className={`step ${state}`} aria-current={state === 'cur' ? 'step' : undefined}>
              <header>
                <span className="snum" aria-hidden="true">{state === 'done' ? '✓' : n}</span>
                <h2 id={`step-${n}`}>Step {n}. {t}<small>{sub}</small></h2>
                {state === 'done' && n < 3 && !saved && (
                  <button type="button" className="btn ghost sm" aria-label={`Change ${t.toLowerCase()}`} onClick={() => { setTest(null); save.drop(); setMode({ kind: 'wizard', step: n as 1 | 2 }); }}>Change</button>
                )}
              </header>
              {state === 'cur' && <div className="sbody">{body(n)}</div>}
            </li>
          );
        })}
      </ol>
    );
  }

  // ---------- summary ----------
  const body = changedFields(settings, f);
  const disconnects = changesIssuer(body) && o.linkedUsers > 0;
  const people = (n: number) => (n === 1 ? '1 person' : `${n} people`);
  const label = o.label.value || 'Single sign-on';
  const fixed = (on: boolean) => (on ? <small className="fixed">{FROM_ENV}</small> : null);
  const closePanel = () => { setF(formFromSettings(settings)); setUnderstood(false); save.drop(); setMode({ kind: 'summary', panel: 'none' }); };

  let panel: ReactNode = null;
  if (mode.panel === 'edit') {
    panel = (
      <div className="panel">
        <h3>Edit provider details</h3>
        <ProviderFields prefix="e" settings={settings} f={f} set={set} locked={!passwordOn} />
        {f.issuer.trim() !== (o.issuer.value ?? '') && !o.issuer.fromEnvironment && (
          <p className="note">
            {people(o.linkedUsers)} {o.linkedUsers === 1 ? 'is' : 'are'} connected through the current provider. A new provider address also removes the saved secret unless you type a new one.
          </p>
        )}
        {disconnects && (
          <div className="warnbox" role="alert">
            <p><b>{people(o.linkedUsers)} will be disconnected.</b> A new provider address is a different provider, so every connection through the current one stops working.
              Anyone who can only sign in that way is signed out and must be given a password, or connect again, before they can get back in.</p>
            <label className="check" htmlFor="e-understood">
              <input type="checkbox" id="e-understood" checked={understood} onChange={(e) => { save.drop(); setUnderstood(e.target.checked); }} />
              <span>I understand {people(o.linkedUsers)} will be disconnected</span>
            </label>
          </div>
        )}
        {notes}
        <div className="btnrow" style={{ marginTop: 0 }}>
          <button type="button" className="btn blue sm" disabled={!body || save.fresh.busy || (disconnects && !understood)}
            onClick={() => body && void send(body, () => { toast(disconnects ? 'Saved. Everyone connected through the old provider has been disconnected.' : 'Single sign-on settings saved'); setMode({ kind: 'summary', panel: 'none' }); })}>
            Save changes
          </button>
          <button type="button" className="btn ghost sm" onClick={closePanel}>Cancel</button>
        </div>
        <FreshProof fresh={save.fresh} idPrefix="edit" section="sso" step="edit" onRetry={() => void save.retry()} onCancel={save.drop} beforeLeave={keepDraft} />
      </div>
    );
  } else if (mode.panel === 'off') {
    panel = <div className="panel"><h3>Turn off password sign-in</h3>{offPanel('sum')}</div>;
  }

  const secretText = o.secretFromEnvironment ? (o.secretSet ? 'Saved, never shown' : 'Not set') : o.secretSet ? 'Saved, never shown' : 'Not saved';
  return (
    <div className="summary" onKeyDown={(e) => { if (e.key === 'Escape' && mode.panel !== 'none' && !save.fresh.need) closePanel(); }}>
      <header>
        <h2 id="sum-title" tabIndex={-1}>{label}</h2>
        <span className="pill on">Switched on</span>
      </header>
      <dl>
        <dt>Provider address</dt><dd>{o.issuer.value}{fixed(o.issuer.fromEnvironment)}</dd>
        <dt>Client ID</dt><dd>{o.clientId.value}{fixed(o.clientId.fromEnvironment)}</dd>
        <dt>Client secret</dt><dd>{secretText}{fixed(o.secretFromEnvironment)}</dd>
        <dt>Callback address</dt><dd><CallbackCopy url={o.callbackUrl} inline /></dd>
        <dt>Button icon</dt><dd><IconField prefix="s" settings={settings} label={label} /></dd>
        <dt>Connected</dt>
        <dd>{o.linkedUsers} of {users.length} {users.length === 1 ? 'person' : 'people'} <button type="button" className="linkbtn" onClick={() => go('people')}>See People</button></dd>
        <dt>Password sign-in</dt>
        <dd>
          {passwordOn
            ? <><span className="pill on">On</span> Passwords and {label} both work.</>
            : <><span className="pill warn">Off</span> Only {label} works. If it breaks, use the recovery file on the server.</>}
          {fixed(settings.passwordEnabled.fromEnvironment)}
        </dd>
        {o.autoCreate.value && <><dt>New people</dt><dd>Anyone the provider lets in gets an account automatically{fixed(o.autoCreate.fromEnvironment)}</dd></>}
      </dl>
      {mode.panel === 'none' && (
        <>
          {notes}
          <div className="btnrow" style={{ marginTop: 0 }}>
            <button type="button" className="btn ghost sm" onClick={() => { setF(formFromSettings(settings)); setMode({ kind: 'summary', panel: 'edit' }); }}>Edit</button>
            <button type="button" className="btn ghost sm" disabled={testing || !o.issuer.value} onClick={() => void runTest(o.issuer.value ?? '')}>Test connection</button>
            {!settings.passwordEnabled.fromEnvironment && (passwordOn
              ? <button type="button" className="btn ghost sm" onClick={() => { setUnderstood(false); setMode({ kind: 'summary', panel: 'off' }); }}>Turn off password sign-in…</button>
              : <button type="button" className="btn ghost sm" disabled={save.fresh.busy} onClick={() => void send({ passwordEnabled: true }, () => toast('Password sign-in is back on'))}>Turn password sign-in back on</button>)}
          </div>
          <TestResult test={test} />
          <FreshProof fresh={save.fresh} idPrefix="sum" section="sso" onRetry={() => void save.retry()} onCancel={save.drop} />
        </>
      )}
      {panel}
    </div>
  );
}

function TestResult({ test }: { test: ProviderTest | null }) {
  if (!test) return null;
  return test.ok
    ? <div className="okbox" role="status"><p><b>Connection works.</b> {test.detail}</p></div>
    : <div className="failbox" role="status"><p><b>That did not work.</b> {test.detail}</p></div>;
}

function CallbackCopy({ url, inline, id }: { url: string; inline?: boolean; id?: string }) {
  const copy = useCopy();
  if (inline) return <>{url} <button type="button" className="linkbtn" onClick={() => void copy(url, '', 'Callback address')}>Copy</button></>;
  return (
    <div className="field sm">
      <label htmlFor={id}>Callback address</label>
      <div className="inline">
        <input id={id} value={url} readOnly onFocus={(e) => e.currentTarget.select()} />
        <button type="button" className="btn ghost sm" aria-label="Copy callback address" onClick={() => void copy(url, id ?? '', 'Callback address')}>Copy</button>
      </div>
    </div>
  );
}

/** The kinds the server takes (SPEC 4.1c). The client offers only these and checks nothing else: the server decides from the bytes. */
const ICON_ACCEPT = 'image/png,image/jpeg,image/webp,image/svg+xml,.png,.jpg,.jpeg,.webp,.svg';

/**
 * "Button icon": a file picker limited to the four kinds, a preview on a button like the real one, and Remove. The icon
 * is saved as soon as a file is chosen, apart from the provider details, and needs no fresh sign-in: it grants nothing.
 * A refused file shows the server's own words.
 */
function IconField({ prefix, settings, label }: { prefix: string; settings: SignInSettings; label: string }) {
  const qc = useQueryClient();
  const toast = useToast();
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  const id = `${prefix}-icon`;
  const icon = settings.iconUrl;

  async function run(call: () => Promise<SignInSettings>, done: string) {
    setBusy(true);
    setProblem('');
    try {
      const saved = await call();
      qc.setQueryData(keys.signInSettings, saved);
      void qc.invalidateQueries({ queryKey: keys.authConfig });
      toast(done);
    } catch (e) {
      setProblem(errorText(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="field sm">
      <span className="lbl" id={`${id}-lbl`}>Button icon</span>
      <div className="iconpick" role="group" aria-labelledby={`${id}-lbl`}>
        <SsoButtonPreview variant="ghost preview" iconUrl={icon}>{label}</SsoButtonPreview>
        <input type="file" id={id} accept={ICON_ACCEPT} disabled={busy} aria-describedby={`${id}-note`}
          onChange={(e) => {
            const file = e.target.files?.[0];
            e.target.value = ''; // choosing the same file again still uploads it
            if (file) void run(() => api.uploadSignInIcon(file), 'Button icon saved');
          }} />
        <label className="btn ghost sm" htmlFor={id}>{icon ? 'Choose another image' : 'Choose an image'}</label>
        {icon && <button type="button" className="btn ghost sm" disabled={busy} onClick={() => void run(() => api.removeSignInIcon(), 'Button icon removed')}>Remove</button>}
      </div>
      {problem && <p className="err" role="alert">{problem}</p>}
      <small id={`${id}-note`}>Shown before the label on the single sign-on button. PNG, JPEG, WebP or SVG, at most 64 KB. Saved as soon as you choose it.</small>
    </div>
  );
}

function Field({ id, label, note, children }: { id: string; label: string; note?: ReactNode; children: ReactNode }) {
  return <div className="field sm"><label htmlFor={id}>{label}</label>{children}{note}</div>;
}

/**
 * The provider's details, shared by step 1 and Edit. A value fixed by the server's environment is read-only and says
 * so; while password sign-in is off the address, client ID and secret are locked (`locked`), so nobody is locked out.
 */
function ProviderFields({ prefix, settings, f, set, locked }: {
  prefix: string; settings: SignInSettings; f: SignInForm; set: <K extends keyof SignInForm>(k: K, v: SignInForm[K]) => void; locked: boolean;
}) {
  const o = settings.oidc;
  const env = (on: boolean) => (on ? <small className="fixed">{FROM_ENV}</small> : null);
  const lockNote = locked ? `${prefix}-lock-note` : undefined;
  return (
    <>
      <CallbackCopy url={o.callbackUrl} id={`${prefix}-cb`} />
      <p className="note" style={{ marginTop: -6 }}>Give this to your provider first, when you create the application there. It may call it the redirect URI.</p>
      {locked && (
        <p className="warnbox" id={lockNote} style={{ margin: 0 }}>
          The provider address, client ID and secret cannot change while password sign-in is off. Turn password sign-in back on first, so nobody is locked out by a mistake.
        </p>
      )}
      <Field id={`${prefix}-issuer`} label="Provider address (issuer)"
        note={<><small>Your provider shows it as the issuer or OpenID configuration address. Leave off /.well-known/openid-configuration.</small>{env(o.issuer.fromEnvironment)}</>}>
        <input id={`${prefix}-issuer`} type="url" placeholder="https://" value={f.issuer} readOnly={locked || o.issuer.fromEnvironment} aria-describedby={lockNote}
          onChange={(e) => set('issuer', e.target.value)} />
      </Field>
      <div className="two">
        <Field id={`${prefix}-client`} label="Client ID" note={env(o.clientId.fromEnvironment)}>
          <input id={`${prefix}-client`} autoComplete="off" value={f.clientId} readOnly={locked || o.clientId.fromEnvironment} aria-describedby={lockNote}
            onChange={(e) => set('clientId', e.target.value)} />
        </Field>
        <Field id={`${prefix}-secret`} label="Client secret"
          note={<><small>{o.secretSet ? 'A secret is saved.' : 'Not saved yet.'} It is never shown again.</small>{env(o.secretFromEnvironment)}</>}>
          <input id={`${prefix}-secret`} type="password" autoComplete="new-password" placeholder={o.secretSet ? 'Saved. Type a new one to replace it' : 'Paste it from the provider'}
            value={f.clientSecret} readOnly={locked || o.secretFromEnvironment} aria-describedby={lockNote} onChange={(e) => set('clientSecret', e.target.value)} />
        </Field>
      </div>
      {o.secretSet && !o.secretFromEnvironment && !locked && (
        <label className="check" htmlFor={`${prefix}-clear`}>
          <input type="checkbox" id={`${prefix}-clear`} checked={f.clearSecret} onChange={(e) => set('clearSecret', e.target.checked)} />
          <span>Remove the saved secret</span>
        </label>
      )}
      <Field id={`${prefix}-label`} label="Button label" note={<><small>The words on the sign-in button, for example the name your household knows the provider by.</small>{env(o.label.fromEnvironment)}</>}>
        <input id={`${prefix}-label`} value={f.label} readOnly={o.label.fromEnvironment} onChange={(e) => set('label', e.target.value)} />
      </Field>
      <details className="more">
        <summary>More options</summary>
        <Field id={`${prefix}-scopes`} label="Scopes" note={<><small>Leave as it is unless your provider says otherwise.</small>{env(o.scopes.fromEnvironment)}</>}>
          <input id={`${prefix}-scopes`} autoComplete="off" value={f.scopes} readOnly={o.scopes.fromEnvironment} onChange={(e) => set('scopes', e.target.value)} />
        </Field>
        <label className="check" htmlFor={`${prefix}-auto`}>
          <input type="checkbox" id={`${prefix}-auto`} checked={f.autoCreate} disabled={o.autoCreate.fromEnvironment} onChange={(e) => set('autoCreate', e.target.checked)} />
          <span>Create an account automatically for anyone the provider lets in</span>
        </label>
        {env(o.autoCreate.fromEnvironment)}
        {f.autoCreate && !o.autoCreate.value && (
          <p className="warnbox" style={{ margin: 0 }}>Once saved, anyone your provider allows to use this application will get an account here without an invite.</p>
        )}
      </details>
    </>
  );
}

/** Turning off password sign-in: what must be true first, who would be stranded, and the recovery file. */
function OffPanel({ where, settings, users, meLinked, onFinish, onTurnedOff, onStale }: {
  where: 'step' | 'sum'; settings: SignInSettings; users: UserSummary[]; meLinked: boolean; onFinish: () => void; onTurnedOff: () => void;
  onStale: (message: string) => void;
}) {
  const qc = useQueryClient();
  const toast = useToast();
  const g = useGuarded();
  const [understood, setUnderstood] = useState(false);
  const label = settings.oidc.label.value || 'Single sign-on';
  const stranded = strandedPeople(users);
  const checks: [boolean, string][] = [
    [!!settings.oidc.issuer.value && !!settings.oidc.clientId.value, 'Single sign-on is switched on'],
    [meLinked, 'Your own account is connected'],
    [settings.keysInDataDir, 'The server keeps its keys in its data folder, so the secret survives a restart'],
  ];
  const fixedOn = settings.passwordEnabled.fromEnvironment;

  async function turnOff() {
    // The version of the settings on screen, which the person judged the checks above from.
    const body = { version: settings.version, passwordEnabled: false };
    await g.act((pw) => api.updateSignInSettings(pw ? { ...body, currentPassword: pw } : body), (saved) => {
      qc.setQueryData(keys.signInSettings, saved);
      void qc.invalidateQueries({ queryKey: keys.authConfig });
      toast(`Password sign-in is off. Everyone signs in with ${label}.`);
      onTurnedOff();
    }, (e) => { if (isStaleSettings(e)) onStale(e.message); });
  }

  return (
    <>
      <p>Everyone would then sign in only through {label}. This step is optional: leaving passwords on as well is fine.</p>
      <ul className="checks">{checks.map(([ok, t]) => <li key={t} className={ok ? '' : 'no'}><span className="sr-only">{ok ? 'Done: ' : 'Not yet: '}</span>{t}</li>)}</ul>
      {fixedOn ? (
        <p className="note">Password sign-in is set by the server&rsquo;s configuration, so it cannot be turned off here.</p>
      ) : (
        <>
          <div className="warnbox" role="note">
            <p><b>Before you turn it off</b></p>
            <ul>
              <li>
                If the provider goes away or its settings break, nobody can sign in. The way back is a recovery file on the server: whoever runs it names a user and a new
                password in the file set by <code>AUTH_RESET_ADMIN_PASSWORD_FILE</code> and restarts. That turns password sign-in back on.
              </li>
              {stranded.length > 0 && (
                <li>
                  <b>{stranded.map((u) => u.displayName).join(', ')} {stranded.length === 1 ? 'has' : 'have'} not connected single sign-on</b> and will not be able to sign in
                  until they do, or until passwords are turned back on.
                </li>
              )}
            </ul>
          </div>
          <label className="check" htmlFor={`${where}-understood`}>
            <input type="checkbox" id={`${where}-understood`} checked={understood} onChange={(e) => { g.drop(); setUnderstood(e.target.checked); }} />
            <span>I know about the recovery file{stranded.length ? ' and the people above' : ''}</span>
          </label>
        </>
      )}
      <div className="btnrow" style={{ marginTop: 0 }}>
        {!fixedOn && <button type="button" className="btn danger sm" disabled={!understood || g.fresh.busy} onClick={() => void turnOff()}>Turn off password sign-in</button>}
        <button type="button" className="btn ghost sm" onClick={onFinish}>{where === 'step' ? 'Keep passwords on and finish' : 'Cancel'}</button>
      </div>
      <FreshProof fresh={g.fresh} idPrefix={`off-${where}`} section="sso" onRetry={() => void g.retry()} onCancel={g.drop} />
    </>
  );
}
