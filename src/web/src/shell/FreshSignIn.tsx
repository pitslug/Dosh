import { useEffect, useState, type FormEvent, type KeyboardEvent } from 'react';
import { api, ApiError, errorText } from '../api';
import type { FreshSignIn as Proof, SignInProof } from '../api/types';
import { settingsPath, type SettingsSection } from '../settings/logic';
import { CodeField } from '../ui/CodeInput';
import { PasswordInput } from '../ui/PasswordInput';

/** The address to come back to after a single-sign-on round trip: the Settings page, on a section. */
// eslint-disable-next-line react-refresh/only-export-components
export function settingsReturnUrl(section: SettingsSection, extra: Record<string, string> = {}): string {
  return settingsPath(section, extra);
}

/** `codeWrong`: the code just sent was refused, until another is typed. `refusals` counts the answers that asked for proof. */
interface State { need: Proof | null; message: string; codeWrong: boolean; refusals: number }
const NOTHING = { need: null, message: '', codeWrong: false };

/**
 * Changes to who the app trusts need a fresh sign-in (SPEC 4.1a). `run` sends a
 * request without proof first; if the server asks for the password, a code from
 * the person's authenticator app or both (SPEC 4.45), this shows the boxes and
 * the user sends it again; if it asks for single sign-on, it explains and offers
 * the round trip. What was typed goes to the call as one `SignInProof`, is
 * cleared after every request and is never stored anywhere else.
 */
// eslint-disable-next-line react-refresh/only-export-components
export function useFreshSignIn() {
  const [state, setState] = useState<State>({ ...NOTHING, refusals: 0 });
  const [password, setPassword] = useState('');
  const [code, setCodeText] = useState('');
  const [busy, setBusy] = useState(false);

  const clear = () => setState((s) => ({ ...s, ...NOTHING }));
  /** Typing another code takes the mark off the box: that one has not been refused. */
  const setCode = (typed: string) => { setCodeText(typed); setState((s) => (s.codeWrong ? { ...s, codeWrong: false } : s)); };

  /** Sends `send`; resolves to its result, or undefined when it was refused (the message is then shown). */
  async function run<T>(send: (proof?: SignInProof) => Promise<T>, withProof = false, onRefused?: (e: unknown) => void): Promise<T | undefined> {
    setBusy(true);
    const proof = withProof ? { ...(password && { password }), ...(code && { code }) } : undefined;
    setPassword('');
    setCodeText('');
    try {
      const result = await send(proof);
      clear();
      return result;
    } catch (e) {
      if (e instanceof ApiError && e.status === 403 && e.freshSignIn) {
        const { freshSignIn: need, message } = e, codeWrong = e.code === 'second_factor_wrong';
        setState((s) => ({ need, message, codeWrong, refusals: s.refusals + 1 }));
      } else setState((s) => ({ ...s, ...NOTHING, message: errorText(e) }));
      onRefused?.(e);
      return undefined;
    } finally {
      setBusy(false);
    }
  }

  const reset = () => { clear(); setPassword(''); setCodeText(''); };
  return { ...state, password, setPassword, code, setCode, busy, run, reset };
}

/**
 * What the server asked for, where the change was made: the password box, the code box or both, or the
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
  const { need, refusals, codeWrong } = fresh;
  const askPassword = need === 'password' || need === 'password_and_code', askCode = need === 'code' || need === 'password_and_code';
  // Every time the server asks, the focus goes to the box to fill: the code alone when only the code was wrong. (Confirm is
  // disabled while the request is on its way, so it cannot keep the focus.)
  const firstBox = askCode && (codeWrong || !askPassword) ? `${idPrefix}-code` : `${idPrefix}-current`;
  useEffect(() => {
    if (refusals > 0 && (askPassword || askCode)) document.getElementById(firstBox)?.focus();
    // Only a new refusal moves the focus, never the box's own state.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [refusals]);
  if (askPassword || askCode) {
    const ready = (!askPassword || !!fresh.password) && (!askCode || !!fresh.code.trim());
    const submit = (e: FormEvent) => { e.preventDefault(); if (ready) onRetry(); };
    const escape = (e: KeyboardEvent) => { if (e.key === 'Escape') { e.stopPropagation(); cancel(); } };
    return (
      <form className="proof" onSubmit={submit} onKeyDown={escape} aria-labelledby={`${idPrefix}-proof-msg`}>
        <p id={`${idPrefix}-proof-msg`} role="alert"><b>Confirm it is you.</b> {why ? `${why} ` : ''}{fresh.message}</p>
        {askPassword && (
          <div className="field sm">
            <label htmlFor={`${idPrefix}-current`}>Your current password</label>
            <PasswordInput id={`${idPrefix}-current`} autoComplete="current-password" value={fresh.password} onChange={(e) => fresh.setPassword(e.target.value)} />
          </div>
        )}
        {askCode && (
          <CodeField id={`${idPrefix}-code`} value={fresh.code} onChange={fresh.setCode} invalid={codeWrong}
            describedBy={codeWrong ? `${idPrefix}-proof-msg` : undefined} />
        )}
        <div className="btnrow" style={{ marginTop: 0 }}>
          <button type="submit" className="btn blue sm" disabled={!ready || fresh.busy}>Confirm</button>
          <button type="button" className="btn ghost sm" onClick={cancel}>Cancel</button>
        </div>
      </form>
    );
  }
  if (need === 'oidc') {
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
