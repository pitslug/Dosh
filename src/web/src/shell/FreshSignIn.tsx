import { useState, type FormEvent } from 'react';
import { api, ApiError, errorText } from '../api';
import type { FreshSignIn as Proof } from '../api/types';

/** The address to come back to after a single-sign-on round trip: this page, with Settings open on a tab. */
// eslint-disable-next-line react-refresh/only-export-components
export function settingsReturnUrl(tab: string): string {
  return `${window.location.pathname}?settings=${encodeURIComponent(tab)}`;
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
 * What the server asked for, under the form: the password box, or the single
 * sign-on explanation with its button. `beforeLeave` runs before the browser
 * goes to the provider (to keep a draft).
 */
export function FreshProof({ fresh, idPrefix, tab, onRetry, beforeLeave }: {
  fresh: ReturnType<typeof useFreshSignIn>; idPrefix: string; tab: string; onRetry: () => void; beforeLeave?: () => void;
}) {
  if (fresh.need === 'password') {
    const submit = (e: FormEvent) => { e.preventDefault(); if (fresh.password) onRetry(); };
    return (
      <form className="subform" onSubmit={submit}>
        <p className="note" role="alert">{fresh.message}</p>
        <div className="field sm">
          <label htmlFor={`${idPrefix}-current`}>Your current password</label>
          <input id={`${idPrefix}-current`} type="password" autoComplete="current-password" value={fresh.password} autoFocus
            onChange={(e) => fresh.setPassword(e.target.value)} />
        </div>
        <div className="btnrow">
          <button type="submit" className="btn blue" disabled={!fresh.password || fresh.busy}>Confirm</button>
          <button type="button" className="btn ghost" onClick={fresh.reset}>Cancel</button>
        </div>
      </form>
    );
  }
  if (fresh.need === 'oidc') {
    return (
      <div className="subform">
        <p className="note" role="alert">
          {fresh.message} Your account signs in through single sign-on, so the provider is asked to confirm it is you. You come back here afterwards and can save again.
        </p>
        <div className="btnrow">
          <button type="button" className="btn blue" onClick={() => { beforeLeave?.(); window.location.assign(api.oidcReauthUrl(settingsReturnUrl(tab))); }}>
            Confirm with single sign-on
          </button>
          <button type="button" className="btn ghost" onClick={fresh.reset}>Cancel</button>
        </div>
      </div>
    );
  }
  return fresh.message ? <p className="err" role="alert">{fresh.message}</p> : null;
}
