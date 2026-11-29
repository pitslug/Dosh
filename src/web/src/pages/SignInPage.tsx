import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api, ApiError, useFixtures } from '../api';
import { SIGN_IN_ERROR, SIGN_IN_ERROR_UNKNOWN } from '../labels';
import { getSignInCase, setSignInCase, SIGN_IN_CASES, type SignInCase } from '../api/fixtures';
import { safeReturnUrl } from '../api/http';
import { keys, useAuthConfig } from '../queries';
import { useBodyClass } from '../ui/useBodyClass';

function Field({ id, label, type, auto }: { id: string; label: string; type: string; auto: string }) {
  return (
    <div className="field sm">
      <label htmlFor={id}>{label}</label>
      <input id={id} name={id} type={type} autoComplete={auto} />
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
  const refusalText = refusal ? SIGN_IN_ERROR[refusal] ?? SIGN_IN_ERROR_UNKNOWN : '';

  const setup = !!config?.needsSetup && config.passwordEnabled;

  useEffect(() => {
    formRef.current?.querySelector('input')?.focus();
  }, [config, setup]);

  async function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const form = new FormData(e.currentTarget);
    const v = (k: string) => String(form.get(k) ?? '').trim();
    if (setup) {
      if (!v('dn') || !v('un') || !v('pw')) return setError('Fill in every field.');
      if (v('pw').length < 10) return setError('Use a password of at least 10 characters.');
      if (v('pw') !== v('pw2')) return setError('The two passwords do not match.');
    } else if (!v('un') || !v('pw')) {
      return setError('Enter your username and password.');
    }
    setBusy(true);
    try {
      if (setup) await api.setup({ username: v('un'), displayName: v('dn'), password: String(form.get('pw')) });
      else await api.login({ username: v('un'), password: String(form.get('pw')) });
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

  function previewCase(c: SignInCase) {
    setSignInCase(c);
    setError('');
    void qc.invalidateQueries({ queryKey: keys.authConfig });
  }

  if (configError) return <div className="card"><p role="alert">Could not reach the server. Reload the page to try again.</p></div>;
  if (!config) return null;

  const shown = error || refusalText;
  const err = shown ? <div className="error" role="alert">{shown}</div> : null;
  const showPassword = config.passwordEnabled;
  const showSso = config.oidcEnabled;

  return (
    <div>
      <form className="card" ref={formRef} onSubmit={submit} noValidate>
        <div className="wordmark">{config.appName}</div>
        {setup ? (
          <>
            <p>Welcome. Nobody has an account here yet, so create the first one. It will be the administrator.</p>
            {err}
            <Field id="dn" label="Your name" type="text" auto="name" />
            <Field id="un" label="Username" type="text" auto="username" />
            <Field id="pw" label="Password" type="password" auto="new-password" />
            <Field id="pw2" label="Password again" type="password" auto="new-password" />
            <button className="btn blue" type="submit" disabled={busy}>Create account and sign in</button>
          </>
        ) : (
          <>
            <p>Sign in to your household budget.</p>
            {config.needsSetup && showSso && <p>Nobody has an account here yet. The first person to sign in becomes the administrator.</p>}
            {err}
            {showPassword && (
              <>
                <Field id="un" label="Username" type="text" auto="username" />
                <Field id="pw" label="Password" type="password" auto="current-password" />
                <button className="btn blue" type="submit" disabled={busy}>Sign in</button>
              </>
            )}
            {showPassword && showSso && <div className="or">or</div>}
            {showSso && (
              <button className={'btn ' + (showPassword ? 'ghost' : 'blue')} type="button" onClick={sso}>{config.oidcLabel}</button>
            )}
            {!showPassword && !showSso && <p role="alert">Sign-in is not set up on this server. Ask whoever runs it to turn on password or single sign-on.</p>}
          </>
        )}
      </form>
      {useFixtures && (
        <div className="switch" role="group" aria-label="Which set-up to preview">
          {SIGN_IN_CASES.map(([c, text]) => (
            <button key={c} type="button" aria-pressed={c === getSignInCase()} onClick={() => previewCase(c)}>{text}</button>
          ))}
        </div>
      )}
    </div>
  );
}
