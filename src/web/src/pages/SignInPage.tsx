import { Wordmark } from '../ui/Wordmark';
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useLocation, useNavigate, useSearchParams } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api, ApiError } from '../api';
import { SignInCasePreview } from '../dev/preview';
import { signInErrorText } from '../labels';
import { safeReturnUrl } from '../api/http';
import { keys, useAuthConfig } from '../queries';
import { useBodyClass } from '../ui/useBodyClass';
import { SsoButton } from '../ui/SsoButton';
import { PasswordInput } from '../ui/PasswordInput';

/** A box of the form, read from the form when it is sent. A password box has the eye (`PasswordInput`, SPEC 4.44). */
function Field({ id, label, password, auto }: { id: string; label: string; password?: boolean; auto: string }) {
  return (
    <div className="field sm">
      <label htmlFor={id}>{label}</label>
      {password ? <PasswordInput id={id} name={id} autoComplete={auto} /> : <input id={id} name={id} type="text" autoComplete={auto} />}
    </div>
  );
}

export function SignInPage() {
  useBodyClass('signin');
  const { data: config, error: configError } = useAuthConfig();
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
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
    formRef.current?.querySelector('input')?.focus();
  }, [config, setup]);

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
    setBusy(true);
    try {
      if (setup) await api.setup({ username: v('un'), displayName: v('dn'), password: pw });
      else await api.login({ username: v('un'), password: pw });
      await qc.invalidateQueries({ queryKey: keys.authConfig });
      qc.removeQueries({ queryKey: keys.me });
      navigate(returnUrl, { replace: true });
    } catch (err) {
      // A 429 (throttled, or the server busy hashing) carries the server's own "try again" wording; without one the client says to try again shortly.
      setError(err instanceof ApiError ? err.message : 'Could not reach the server. Try again.');
    } finally {
      setBusy(false);
    }
  }

  function sso() {
    window.location.assign(api.oidcStartUrl(returnUrl));
  }

  function previewCase() {
    setError('');
    void qc.invalidateQueries({ queryKey: keys.authConfig });
  }

  if (configError) return <div className="card"><p role="alert">Could not reach the server. Reload the page to try again.</p></div>;
  if (!config) return null;

  const shown = error || refusalText;
  const err = shown ? <div className="error" role="alert">{shown}</div> : notice ? <p role="status"><b>{notice}</b></p> : null;
  const showPassword = config.passwordEnabled;
  const showSso = config.oidcEnabled;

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
                <Field id="un" label="Username" auto="username" />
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
