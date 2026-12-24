import { Fragment, useEffect, useRef, useState, type FormEvent } from 'react';
import { useNavigate } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api, ApiError, errorText, isCodeRefused } from '../../api';
import { SIGN_IN_PATH } from '../../api/http';
import type { Me, SecondFactorView, UserSummary } from '../../api/types';
import { keys, useAuthConfig, useSecondFactor } from '../../queries';
import { FreshProof } from '../../shell/FreshSignIn';
import { CodeInput } from '../../ui/CodeInput';
import { Dialog } from '../../ui/Dialog';
import { downloadFile } from '../../ui/downloadFile';
import { PasswordInput } from '../../ui/PasswordInput';
import { useToast } from '../../ui/Toast';
import { useFocusTarget } from '../../ui/useFocusTarget';
import { Row } from './Row';
import { SetupPicture } from './SetupPicture';
import { useCopy, useGuarded } from './useGuarded';

// Two-step sign-in in Settings (docs/SPEC.md 4.45). The setup key and the backup codes are given once and live only in the
// state of what is below: never in a query, storage, an address or a log.

const LABEL = 'Two-step sign-in';
const CODES_LOST = 'No answer came back. The old backup codes may no longer work, and the new ones cannot be shown. Make new ones again.';
const SIGNED_OUT = 'The answer was lost and this browser was signed out, so two-step sign-in is most likely on. Sign in with a code from your authenticator app, then make new backup codes in Settings.';

/** Whether a failure says nothing about what the server did: no answer, or one that is not a decision of its own. */
const noAnswer = (e: unknown) => !(e instanceof ApiError) || e.status >= 500;

/** Your own row: turning it on, new backup codes, turning it off. Not shown where there is no password to add a step to. */
export function TwoStepRow({ me }: { me: Me }) {
  const qc = useQueryClient();
  const toast = useToast();
  const focusTo = useFocusTarget();
  const { data, error, refetch } = useSecondFactor(me);
  const codes = useGuarded();
  const off = useGuarded();
  /** The dialog: from its first step, or straight to a new set of codes. */
  const [open, setOpen] = useState<{ codes?: string[] } | null>(null);

  function show(state: SecondFactorView) {
    qc.setQueryData(keys.secondFactor(me.id), state);
    refresh();
  }
  function refresh() {
    void qc.invalidateQueries({ queryKey: keys.secondFactor(me.id) });
    void qc.invalidateQueries({ queryKey: keys.users });
  }
  async function newCodes() {
    off.drop();
    await codes.act(
      (proof) => api.newBackupCodes({ proof }).catch((e: unknown) => { throw noAnswer(e) ? new ApiError(0, CODES_LOST) : e; }),
      ({ backupCodes }) => { setOpen({ codes: backupCodes }); show({ state: 'on', backupCodesLeft: backupCodes.length }); },
      refresh,
    );
  }
  async function turnOff() {
    codes.drop();
    await off.act((proof) => api.turnOffSecondFactor({ proof }), () => {
      show({ state: 'off', backupCodesLeft: 0 });
      toast('Two-step sign-in is off');
      focusTo('pp-title');
    }, refresh);
  }
  function close(finished: boolean) {
    setOpen(null);
    refresh();
    focusTo(finished ? 'pp-title' : 'sf-on');
  }

  const dialog = open && <TwoStepDialog me={me} codes={open.codes} onOn={(n) => show({ state: 'on', backupCodesLeft: n })} onClose={close} />;
  const busy = codes.fresh.busy || off.fresh.busy;
  let body = null;
  if (data?.state === 'on') {
    const left = data.backupCodesLeft, words = `${left} backup code${left === 1 ? '' : 's'} left.`;
    body = (
      <>
        <p><span className="ok">On.</span> {left <= 2 ? <span className="sf-low">{words}</span> : words}</p>
        <div className="btnrow">
          <button type="button" className="btn ghost sm" disabled={busy} onClick={() => void newCodes()}>New backup codes</button>
          <button type="button" className="btn ghost sm" disabled={busy} onClick={() => void turnOff()}>Turn off</button>
        </div>
      </>
    );
  } else if (data?.state === 'off') {
    body = (
      <>
        <p>Off.</p>
        <div className="btnrow"><button type="button" id="sf-on" className="btn blue sm" onClick={() => setOpen({})}>Turn on</button></div>
        <small>Signing in with your password also asks for a code from an app on your phone.</small>
      </>
    );
  } else if (error && !data) {
    body = (
      <>
        <p className="err" role="alert">{errorText(error)}</p>
        <div className="btnrow"><button type="button" className="btn ghost sm" onClick={() => void refetch()}>Try again</button></div>
      </>
    );
  }
  return (
    <>
      {body && (
        <Row label={LABEL}>
          {body}
          <FreshProof fresh={codes.fresh} idPrefix="sf-new" section="people" why="New backup codes replace the old ones." onRetry={() => void codes.retry()} onCancel={codes.drop} />
          <FreshProof fresh={off.fresh} idPrefix="sf-off" section="people" why="Your password alone will sign you in." onRetry={() => void off.retry()} onCancel={off.drop} />
        </Row>
      )}
      {dialog}
    </>
  );
}

/** Someone else who has it on, for an administrator: turning it off is all there is to do. Nobody sees a code or the key. */
export function OtherTwoStepRow({ u }: { u: UserSummary }) {
  const qc = useQueryClient();
  const toast = useToast();
  const focusTo = useFocusTarget();
  const g = useGuarded();
  const passwords = !!useAuthConfig().data?.passwordEnabled;
  if (!passwords || !u.hasPassword || !u.hasSecondFactor) return null;
  const turnOff = () => g.act((proof) => api.turnOffSecondFactorFor(u.id, { proof }), (saved) => {
    qc.setQueryData<UserSummary[]>(keys.users, (old) => old?.map((x) => (x.id === saved.id ? saved : x)));
    void qc.invalidateQueries({ queryKey: keys.users });
    toast(`Two-step sign-in turned off for ${u.displayName}`);
    focusTo('pp-title');
  });
  return (
    <Row label={LABEL}>
      <p>On.</p>
      <div className="btnrow"><button type="button" className="btn ghost sm" disabled={g.fresh.busy} onClick={() => void turnOff()}>Turn off</button></div>
      <FreshProof fresh={g.fresh} idPrefix={`two-${u.id}`} section="people" why={`${u.displayName}'s password alone will sign them in.`} onRetry={() => void g.retry()} onCancel={g.drop} />
    </Row>
  );
}

type Step =
  | { at: 'who' }
  | { at: 'scan'; secret: string; uri: string }
  | { at: 'codes'; codes: string[] }
  /** The answer to the last code was lost, codes and all: what is known about it, in words. */
  | { at: 'lost'; words: string };

/** Where the focus goes as each step is drawn. */
const FIRST: Record<Step['at'], string> = { who: 'sf-pw', scan: 'sf-code', codes: 'sf-t', lost: 'sf-t' };

/** Turning it on, in three steps: who you are, the key and a first code from the app, the ten backup codes. With `codes`, the last alone. */
function TwoStepDialog({ me, codes, onOn, onClose }: {
  me: Me; codes?: string[];
  /** It is on now, with this many backup codes: before the dialog closes, so a page left open says so. */
  onOn: (left: number) => void;
  onClose: (finished: boolean) => void;
}) {
  const qc = useQueryClient();
  const toast = useToast();
  const copy = useCopy();
  const navigate = useNavigate();
  const appName = useAuthConfig().data?.appName ?? '';
  const [step, setStep] = useState<Step>(codes ? { at: 'codes', codes } : { at: 'who' });
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  const [error, setError] = useState('');
  const [codeRefused, setCodeRefused] = useState(false);
  const [saved, setSaved] = useState(false);
  const [busy, setBusy] = useState(false);
  const sending = useRef(false); // a second press before the re-render still sees it
  /** Raised to put the focus on the step's first box again after a refusal. */
  const [asked, setAsked] = useState(0);
  useEffect(() => { document.getElementById(FIRST[step.at])?.focus(); }, [step.at, asked]);

  async function send(work: () => Promise<void>) {
    if (sending.current) return;
    sending.current = true;
    setBusy(true);
    setError('');
    setCodeRefused(false);
    try { await work(); } finally { sending.current = false; setBusy(false); setAsked((n) => n + 1); }
  }

  function start(e: FormEvent) {
    e.preventDefault();
    if (!password) { setError('Type your current password.'); setAsked((n) => n + 1); return; }
    const typed = password;
    void send(async () => {
      setPassword('');
      try {
        const { secret, uri } = await api.startSecondFactor({ proof: { password: typed } });
        setStep({ at: 'scan', secret, uri });
      } catch (err) { setError(errorText(err)); }
    });
  }

  function confirm(e: FormEvent) {
    e.preventDefault();
    if (code.length < 6) { setError('Enter the six-digit code.'); setAsked((n) => n + 1); return; }
    const typed = code;
    void send(async () => {
      setCode('');
      try {
        const { backupCodes } = await api.confirmSecondFactor(typed);
        setStep({ at: 'codes', codes: backupCodes });
        onOn(backupCodes.length);
        toast('Two-step sign-in is on. Your other devices have been signed out.');
      } catch (err) {
        if (noAnswer(err)) { await afterNoAnswer(); return; }
        setError(errorText(err));
        const refused = err instanceof ApiError ? err.code : null;
        setCodeRefused(isCodeRefused(err));
        // Too late: that key is dead. The next one starts from the password.
        if (refused === 'second_factor_start_again') setStep({ at: 'who' });
      }
    });
  }

  /** The code went and nothing came back: it may be on, with ten codes nobody has seen. Asks the server which. */
  async function afterNoAnswer() {
    try {
      await api.getMe(); // unlike other reads, this one's 401 does not leave the page by itself
      const { state, backupCodesLeft } = await api.getSecondFactor();
      if (state !== 'on') { setError('Could not reach the server. Type a new code and try again.'); return; }
      onOn(backupCodesLeft);
      setStep({ at: 'lost', words: 'Two-step sign-in is on, but the answer with your backup codes was lost, and they cannot be shown again. Close this and choose New backup codes.' });
    } catch (err) {
      if (err instanceof ApiError && err.status === 401) {
        qc.clear();
        navigate(SIGN_IN_PATH, { replace: true, state: { notice: SIGNED_OUT } });
      } else {
        setStep({ at: 'lost', words: 'Could not reach the server, so it is not known whether two-step sign-in is on. Keep the entry in your authenticator app. Once the server is back, look here again: if it is on, choose New backup codes.' });
      }
    }
  }

  /** Escape, or a press outside. Not while a code is on its way, whose answer holds the backup codes; nor before those are said to be saved. */
  function leave() {
    if (sending.current) return;
    if (step.at === 'codes' && !saved) { document.getElementById('sf-saved')?.focus(); return; }
    onClose(step.at === 'codes' || step.at === 'lost');
  }

  const title = step.at === 'codes' ? 'Save your backup codes' : 'Turn on two-step sign-in';
  const cancel = <button type="button" className="btn ghost" disabled={busy} onClick={leave}>Cancel</button>;
  const problem = error && <small className="err" id="sf-err" role="alert">{error}</small>;
  return (
    <Dialog label={title} onClose={leave}>
      <h2 id="sf-t" tabIndex={-1}>{title}</h2>
      {step.at === 'who' && (
        <form className="sf-steps" onSubmit={start}>
          <div className="field sm">
            <label htmlFor="sf-pw">Your current password</label>
            <PasswordInput id="sf-pw" autoComplete="current-password" value={password} readOnly={busy} aria-describedby={error ? 'sf-err' : undefined} onChange={(e) => setPassword(e.target.value)} />
            {problem}
          </div>
          <div className="btnrow"><button className="btn blue" type="submit" disabled={busy}>Continue</button>{cancel}</div>
        </form>
      )}
      {step.at === 'scan' && (
        <form className="sf-steps" onSubmit={confirm}>
          <p className="note">Scan this with an authenticator app, such as Google Authenticator or 1Password.</p>
          <div className="sf-scan">
            <SetupPicture uri={step.uri} />
            <div>
              <div className="field sm">
                <span className="lbl" id="sf-key-l">Setup key</span>
                <div className="sf-key">
                  {/* Text, not a box, so all of it can be read and typed in by hand. No spaces in it: the gaps are drawn. */}
                  <div id="sf-key" role="group" aria-labelledby="sf-key-l">{step.secret.match(/.{1,4}/g)?.map((g, i) => <Fragment key={i}><span>{g}</span><wbr /></Fragment>)}</div>
                  <button type="button" className="btn ghost sm" aria-label="Copy setup key" onClick={() => void copy(step.secret, 'sf-key', 'Setup key')}>Copy</button>
                </div>
              </div>
              <div className="field sm">
                <label htmlFor="sf-code">Code from the app</label>
                <CodeInput id="sf-code" value={code} readOnly={busy} invalid={codeRefused} describedBy={error ? 'sf-err' : undefined} onChange={(v) => { setCode(v); setCodeRefused(false); }} />
                {problem}
              </div>
            </div>
          </div>
          <div className="btnrow"><button className="btn blue" type="submit" disabled={busy}>Turn on</button>{cancel}</div>
        </form>
      )}
      {step.at === 'codes' && (
        <div className="sf-steps">
          <p className="note">Use one of these if you lose your phone. Each works once. They are not shown again.</p>
          <ul className="sf-codes" id="sf-codes" tabIndex={-1}>{step.codes.map((c) => <li key={c}>{c}</li>)}</ul>
          <div className="btnrow">
            <button type="button" className="btn ghost sm" onClick={() => void copy(step.codes.join('\n'), 'sf-codes', 'Backup codes')}>Copy</button>
            <button type="button" className="btn ghost sm" onClick={() => downloadFile(
              [`${appName} backup codes for ${me.username}. Each works once.\r\n\r\n${step.codes.join('\r\n')}\r\n`], 'text/plain;charset=utf-8', 'backup-codes.txt')}>Download</button>
          </div>
          <label className="check" htmlFor="sf-saved"><input type="checkbox" id="sf-saved" checked={saved} onChange={(e) => setSaved(e.target.checked)} /><span>I have saved these</span></label>
          <div className="btnrow"><button type="button" className="btn blue" disabled={!saved} onClick={leave}>Done</button></div>
        </div>
      )}
      {step.at === 'lost' && (
        <div className="sf-steps">
          <p role="alert">{step.words}</p>
          <div className="btnrow"><button type="button" className="btn blue" onClick={leave}>Close</button></div>
        </div>
      )}
    </Dialog>
  );
}
