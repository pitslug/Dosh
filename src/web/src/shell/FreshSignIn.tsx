import { useState, type FormEvent } from 'react';
import { api, ApiError, errorText } from '../api';
import type { FreshSignIn as Proof } from '../api/types';
import { settingsPath, type SettingsSection } from '../settings/logic';
import { PasswordInput } from '../ui/PasswordInput';

/** The address to come back to after a single-sign-on round trip: the Settings page, on a section. */
// eslint-disable-next-line react-refresh/only-export-components
export function settingsReturnUrl(section: SettingsSection, extra: Record<string, string> = {}): string {
  return settingsPath(section, extra);
}

interface State { need: Proof | null; message: string }

/**
 * Changes to who the app trusts need a fresh sign-in (SPEC 4.1a). `run` sends a
 * request without proof first; if the server asks for the password, this shows
 * a password box and the user sends it again; if it asks for single sign-on,
 * it explains and offers the round trip. The password is cleared after every
 * request and is never stored anywhere else.
 */
// eslint-disable-next-line react-refresh/only-export-components
export function useFreshSignIn() {
  const [state, setState] = useState<State>({ need: null, message: '' });
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);

  /** Sends `send`; resolves to its result, or undefined when it was refused (the message is then shown). */
  async function run<T>(send: (currentPassword?: string) => Promise<T>, withPassword = false, onRefused?: (e: unknown) => void): Promise<T | undefined> {
    setBusy(true);
    const proof = withPassword ? password : undefined;
    setPassword('');
    try {
      const result = await send(proof);
      setState({ need: null, message: '' });
      return result;
    } catch (e) {
      if (e instanceof ApiError && e.status === 403 && e.freshSignIn) setState({ need: e.freshSignIn, message: e.message });
      else setState({ need: null, message: errorText(e) });
      onRefused?.(e);
      return undefined;
    } finally {
      setBusy(false);
    }
  }

  const reset = () => { setState({ need: null, message: '' }); setPassword(''); };
  return { ...state, password, setPassword, busy, run, reset };
}

/**
 * What the server asked for, where the change was made: the password box, or the
 * single sign-on explanation with its button (the mock-up's "Confirm it is you"
 * box). `section` and `step` say where the round trip comes back to in Settings, or `returnTo` gives another page's path; `beforeLeave`
 * runs before the browser goes to the provider (to keep a draft). It is a form of
 * its own, so never put it inside another form. `why` says what the change does, where the server's words do not name it.
 */
export function FreshProof({ fresh, idPrefix, section, step, returnTo, onRetry, beforeLeave, onCancel, why }: {
  fresh: ReturnType<typeof useFreshSignIn>; idPrefix: string; why?: string; onRetry: () => void; beforeLeave?: () => void;
  /** Runs on Cancel, after the box closes: drop whatever request was being held for the retry. */
  onCancel?: () => void;
} & ({ section: SettingsSection; step?: string; returnTo?: undefined } | { returnTo: string; section?: undefined; step?: undefined })) {
  const cancel = () => { fresh.reset(); onCancel?.(); };
  if (fresh.need === 'password') {
    const submit = (e: FormEvent) => { e.preventDefault(); if (fresh.password) onRetry(); };
    return (
      <form className="proof" onSubmit={submit} aria-labelledby={`${idPrefix}-proof-msg`}>
        <p id={`${idPrefix}-proof-msg`} role="alert"><b>Confirm it is you.</b> {why ? `${why} ` : ''}{fresh.message}</p>
        <div className="field sm">
          <label htmlFor={`${idPrefix}-current`}>Your current password</label>
          <PasswordInput id={`${idPrefix}-current`} autoComplete="current-password" value={fresh.password} autoFocus
            onChange={(e) => fresh.setPassword(e.target.value)} onKeyDown={(e) => { if (e.key === 'Escape') { e.stopPropagation(); cancel(); } }} />
        </div>
        <div className="btnrow" style={{ marginTop: 0 }}>
          <button type="submit" className="btn blue sm" disabled={!fresh.password || fresh.busy}>Confirm</button>
          <button type="button" className="btn ghost sm" onClick={cancel}>Cancel</button>
        </div>
      </form>
    );
  }
  if (fresh.need === 'oidc') {
    return (
      <div className="proof" role="group" aria-labelledby={`${idPrefix}-proof-msg`}>
        <p id={`${idPrefix}-proof-msg`} role="alert"><b>Confirm it is you.</b> {why ? `${why} ` : ''}{fresh.message}</p>
        <p className="note">You come back here afterwards.</p>
        <div className="btnrow" style={{ marginTop: 0 }}>
          <button type="button" className="btn blue sm" onClick={() => {
            beforeLeave?.();
            window.location.assign(api.oidcReauthUrl(returnTo ?? settingsReturnUrl(section, step ? { step } : {})));
          }}>
            Confirm with single sign-on
          </button>
          <button type="button" className="btn ghost sm" onClick={cancel}>Cancel</button>
        </div>
      </div>
    );
  }
  return fresh.message ? <p className="err" role="alert">{fresh.message}</p> : null;
}
