import { Wordmark } from '../ui/Wordmark';
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useLocation, useNavigate, useSearchParams } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api, ApiError, isCodeRefused } from '../api';
import { SignInCasePreview } from '../dev/preview';
import { signInErrorText } from '../labels';
import { safeReturnUrl } from '../api/http';
import { keys, useAuthConfig } from '../queries';
import { CodeBox, SwapCode } from '../ui/CodeInput';
import { useBodyClass } from '../ui/useBodyClass';
import { SsoButton } from '../ui/SsoButton';
import { PasswordInput } from '../ui/PasswordInput';

/** A box of the form, read from the form when it is sent. A password box has the eye (`PasswordInput`, SPEC 4.44). */
function Field({ id, label, password, auto, start }: { id: string; label: string; password?: boolean; auto: string; start?: string }) {
  return (
    <div className="field sm">
      <label htmlFor={id}>{label}</label>
      {password ? <PasswordInput id={id} name={id} autoComplete={auto} /> : <input id={id} name={id} type="text" autoComplete={auto} defaultValue={start} />}
    </div>
  );
}

/** A refusal in the server's own words (a 429 carries its "try again"), or that no answer came. */
const signInProblem = (e: unknown) => (e instanceof ApiError ? e.message : 'Could not reach the server. Try again.');

/** What the first step was sent with, kept in this page's state alone until the sign-in is answered or Back is pressed (SPEC 4.45). */
interface Held { username: string; password: string }

export function SignInPage() {
  useBodyClass('signin');
  const { data: config, error: configError } = useAuthConfig();
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [held, setHeld] = useState<Held | null>(null);
  const [code, setCode] = useState('');
  const [backup, setBackup] = useState(false);
  const [codeRefused, setCodeRefused] = useState(false);
  /** The username put back in its box after a refusal of the second step. */
  const [again, setAgain] = useState('');
  const sending = useRef(false); // the sixth digit and Enter can come before the re-render
  const [asked, setAsked] = useState(0); // raised to put the focus back in the code box after a refusal
  const formRef = useRef<HTMLFormElement>(null);
  const returnUrl = safeReturnUrl(params.get('returnUrl'));
  const refusal = params.get('error');
  // A refused single sign-on arrives as /login?error=<code>. Only known codes have words; the code itself is never shown.
  const refusalText = signInErrorText(refusal);
  // A notice the app itself sent here, such as after an administrator changed their own password.
  const state: unknown = useLocation().state;
  const notice = state && typeof state === 'object' && 'notice' in state && typeof state.notice === 'string' ? state.notice : '';

  const setup = !!config?.needsSetup && config.passwordEnabled;

  useEffect(() => {
    // The code box in the second step; in the first, the first box still empty.
    const boxes = [...(formRef.current?.querySelectorAll('input') ?? [])];
    (boxes.find((b) => !b.value) ?? boxes[0])?.focus();
  }, [config, setup, held, backup, asked]);

  /** To the first step: nothing typed is kept but, after a refusal, the username. */
  function backToFirst(username = '') { setHeld(null); setCode(''); setBackup(false); setCodeRefused(false); setAgain(username); }

  async function signIn(who: Held, typed?: string) {
    if (sending.current) return;
    sending.current = true;
    setBusy(true);
    try {
      await api.login({ ...who, ...(typed !== undefined && { code: typed }) });
      await entered();
    } catch (err) {
      const refused = err instanceof ApiError ? err.code : null;
      if (refused === 'second_factor_needed') { setHeld(who); setError(''); return; }
      setError(signInProblem(err));
      if (typed === undefined) return;
      // Wrong, too many, or a server that has lost its keys: the step stays, because a backup code still signs in.
      if (isCodeRefused(err)) { setCode(''); setCodeRefused(true); setAsked((n) => n + 1); }
      // No answer is not a refusal: the step stays, to send again.
      else if (err instanceof ApiError) backToFirst(who.username);
    } finally {
      sending.current = false;
      setBusy(false);
    }
  }
  async function entered() {
    await qc.invalidateQueries({ queryKey: keys.authConfig });
    qc.removeQueries({ queryKey: keys.me });
    navigate(returnUrl, { replace: true });
  }

  /** The app's code sends itself with its sixth digit, from here and nowhere else, so once for each code typed. */
  function typeCode(typed: string) {
    if (sending.current) return;
    setCode(typed);
    setCodeRefused(false);
    if (held && !backup && typed.length === 6) void signIn(held, typed);
  }
  function submitCode(e: FormEvent) {
    e.preventDefault();
    if (!held) return;
    if (!code.trim()) { setError('Enter the code.'); setAsked((n) => n + 1); return; }
    void signIn(held, code);
  }

  async function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const form = new FormData(e.currentTarget);
    // Name and username are trimmed; a password is judged and sent exactly as typed, so what is compared is what is stored.
    const v = (k: string) => String(form.get(k) ?? '').trim();
    const pw = String(form.get('pw') ?? '');
    if (setup) {
      if (!v('dn') || !v('un') || !pw) return setError('Fill in every field.');
      if (pw.length < 10) return setError('Use a password of at least 10 characters.');
      if (pw !== String(form.get('pw2') ?? '')) return setError('The two passwords do not match.');
    } else if (!v('un') || !pw) {
      return setError('Enter your username and password.');
    }
    if (!setup) return signIn({ username: v('un'), password: pw });
    setBusy(true);
    try {
      await api.setup({ username: v('un'), displayName: v('dn'), password: pw });
      await entered();
    } catch (err) {
      setError(signInProblem(err));
    } finally {
      setBusy(false);
    }
  }

  function sso() {
    window.location.assign(api.oidcStartUrl(returnUrl));
  }

  function previewCase() {
    setError('');
    backToFirst();
    void qc.invalidateQueries({ queryKey: keys.authConfig });
  }

  if (configError) return <div className="card"><p role="alert">Could not reach the server. Reload the page to try again.</p></div>;
  if (!config) return null;

  const shown = error || refusalText;
  const err = shown ? <div className="error" role="alert">{shown}</div> : notice ? <p role="status"><b>{notice}</b></p> : null;
  const showPassword = config.passwordEnabled;
  const showSso = config.oidcEnabled;

  if (held) {
    return (
      <div>
        <form className="card" ref={formRef} onSubmit={submitCode} noValidate>
          <div className="wordmark"><Wordmark name={config.appName} /></div>
          {error && <div className="error" id="code-err" role="alert">{error}</div>}
          <div className="field sm">
            <label htmlFor="code">{backup ? 'Backup code' : 'Code from your authenticator app'}</label>
            <CodeBox id="code" backup={backup} value={code} onChange={typeCode} readOnly={busy} invalid={codeRefused} describedBy={error ? 'code-err' : undefined} />
          </div>
          <button className="btn blue" type="submit" disabled={busy}>Sign in</button>
          <div className="codelinks">
            <SwapCode backup={backup} disabled={busy} onSwap={() => { setBackup(!backup); setCode(''); setCodeRefused(false); setError(''); }} />
            <button type="button" className="linkbtn" disabled={busy} onClick={() => { backToFirst(); setError(''); }}>Back</button>
          </div>
        </form>
        <SignInCasePreview onChange={previewCase} />
      </div>
    );
  }

  return (
    <div>
      <form className="card" ref={formRef} onSubmit={submit} noValidate>
        <div className="wordmark"><Wordmark name={config.appName} /></div>
        {setup ? (
          <>
            <p>Create the first account. It will be the administrator.</p>
            {err}
            <Field id="dn" label="Your name" auto="name" />
            <Field id="un" label="Username" auto="username" />
            <Field id="pw" label="Password" password auto="new-password" />
            <Field id="pw2" label="Password again" password auto="new-password" />
            <button className="btn blue" type="submit" disabled={busy}>Create account and sign in</button>
          </>
        ) : (
          <>
            {config.needsSetup && showSso && <p>Nobody has an account here yet. The first person to sign in becomes the administrator.</p>}
            {err}
            {showPassword && (
              <>
                <Field id="un" label="Username" auto="username" start={again} />
                <Field id="pw" label="Password" password auto="current-password" />
                <button className="btn blue" type="submit" disabled={busy}>Sign in</button>
              </>
            )}
            {showPassword && showSso && <div className="or">or</div>}
            {showSso && (
              <SsoButton variant={showPassword ? 'ghost' : 'blue'} iconUrl={config.oidcIconUrl} onClick={sso}>{config.oidcLabel}</SsoButton>
            )}
            {!showPassword && !showSso && <p role="alert">Sign-in is not set up on this server. Ask whoever runs it to turn on password or single sign-on.</p>}
          </>
        )}
      </form>
      <SignInCasePreview onChange={previewCase} />
    </div>
  );
}
