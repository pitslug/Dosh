import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api, ApiError, errorText } from '../../api';
import type { BankFeed } from '../../api/types';
import { BankFeedPreview } from '../../dev/preview';
import { keys } from '../../queries';
import { FreshProof } from '../../shell/FreshSignIn';
import { useToast } from '../../ui/Toast';
import { InfoTip } from '../../ui/InfoTip';
import { SectionHead, type SectionProps } from './SectionHead';
import { useCopy, useGuarded } from './useGuarded';

/**
 * Bank feed (docs/SPEC.md 4.17), for an administrator: what openfeed's developer portal asks for before this
 * instance can be registered as an app, namely a privacy notice address and the address of the public key it checks.
 * Every address and every word of state comes from the server (GET /bank-feed): the Replace question, the not-kept and
 * unreadable words and the address warning are its own fields, and the client keeps no copy of them.
 */
export function BankFeedSection({ titleRef, notice }: SectionProps) {
  const { data, error } = useQuery({ queryKey: keys.bankFeed, queryFn: () => api.getBankFeed() });
  return (
    <section aria-labelledby="sec-title">
      <SectionHead title="Bank feed" intro="" titleRef={titleRef} notice={notice} tip={
        <InfoTip label="About setting up the bank feed"><span>Register this instance as an app in openfeed’s developer portal; it asks for the two addresses below.</span></InfoTip>} />
      <BankFeedPreview />
      {error && <p className="err" role="alert">{error.message}</p>}
      {!data && !error && <p aria-busy="true">Loading</p>}
      {data && <BankFeedBody feed={data} />}
    </section>
  );
}

/**
 * Where the focus goes next: held as state, so asking for it renders even when nothing else changes (an answer equal to
 * the read lands without a render), and kept until the element exists (the address appears with the new read).
 */
function useFocusTarget() {
  const target = useRef<string | null>(null);
  const [, render] = useState(0);
  useEffect(() => {
    const el = target.current ? document.getElementById(target.current) : null;
    if (el) { target.current = null; el.focus(); }
  });
  return useCallback((id: string) => { target.current = id; render((n) => n + 1); }, []);
}

function BankFeedBody({ feed }: { feed: BankFeed }) {
  const qc = useQueryClient();
  const focus = useFocusTarget();
  /** Every write answers the GET shape: it becomes the read. */
  const landed = (answer: BankFeed) => qc.setQueryData(keys.bankFeed, answer);
  /** A refused write reads again, so a page another tab left stale catches up instead of offering what no longer applies. */
  const stale = () => void qc.invalidateQueries({ queryKey: keys.bankFeed });

  return (
    <>
      <div className="card"><Operator feed={feed} onSaved={(a) => { landed(a); focus('bf-priv'); }} onRefused={stale} /></div>
      <div className="card">
        <h2 id="bf-priv" tabIndex={-1}>
          Privacy notice{!feed.privacyLive && <> <InfoTip label="About the privacy notice"><span>Published once you fill in who runs this instance.</span></InfoTip></>}
        </h2>
        {feed.privacyLive ? (
          <>
            <CopyField id="bf-purl" url={feed.privacyUrl} label="Privacy notice address" />
            <p className="note"><a href={feed.privacyUrl} target="_blank" rel="noopener noreferrer">Open the notice</a></p>
          </>
        ) : <p className="note">Not published yet.</p>}
      </div>
      <div className="card"><Keys feed={feed} onMade={landed} onRefused={stale} /></div>
      <div className="card"><AppIds feed={feed} onSaved={(a) => { landed(a); focus('bf-app'); }} onRefused={stale} /></div>
      {feed.addressWarning && <div className="warnbox" role="note"><p>{feed.addressWarning}</p></div>}
      <p className="note">Both addresses must be reachable from the internet over HTTPS without signing in. Behind a reverse proxy with its own sign-in, let <code>/privacy</code> and <code>/.well-known/jwks.json</code> through.</p>
    </>
  );
}

/** Who runs this instance: both values sent as typed, trimmed; the server judges them and its words show on a refusal. */
function Operator({ feed, onSaved, onRefused }: { feed: BankFeed; onSaved: (answer: BankFeed) => void; onRefused: () => void }) {
  const toast = useToast();
  const [name, setName] = useState(feed.operatorName);
  const [contact, setContact] = useState(feed.operatorContact);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  const changed = name.trim() !== feed.operatorName || contact.trim() !== feed.operatorContact;

  async function save(e: FormEvent) {
    e.preventDefault();
    if (busy || !changed) return;
    setBusy(true);
    setProblem('');
    try {
      const answer = await api.setBankFeedOperator({ operatorName: name.trim(), operatorContact: contact.trim() });
      setName(answer.operatorName);
      setContact(answer.operatorContact);
      toast(answer.privacyLive ? 'Saved. The privacy notice is published.' : 'Cleared. The privacy notice is no longer published.');
      onSaved(answer);
    } catch (err) {
      setProblem(errorText(err));
      onRefused();
    } finally {
      setBusy(false);
    }
  }

  return (
    // noValidate: the browser's own email check would judge the contact before the server does.
    <form noValidate aria-labelledby="bf-op" onSubmit={(e) => void save(e)}>
      <h2 id="bf-op">Who runs this instance <InfoTip label="About who runs this instance"><span>Shown on the privacy notice.</span></InfoTip></h2>
      {problem && <p className="err" role="alert">{problem}</p>}
      <div className="field sm">
        <label htmlFor="bf-name">Name</label>
        <input id="bf-name" autoComplete="name" value={name} onChange={(e) => setName(e.target.value)} />
      </div>
      <div className="field sm">
        <label htmlFor="bf-contact">Contact email</label>
        <input id="bf-contact" type="email" autoComplete="email" value={contact} onChange={(e) => setContact(e.target.value)} />
      </div>
      <div className="btnrow"><button type="submit" className="btn blue sm" disabled={busy || !changed}>Save</button></div>
    </form>
  );
}

/**
 * The two IDs openfeed's developer portal shows once this instance is registered (docs/SPEC.md 4.18, Set-up). Both are
 * sent as typed, trimmed and lower-cased; the server judges them and its words show on a refusal. Whether a bank can be
 * connected is the server's `connectReady`; the client works nothing out.
 */
function AppIds({ feed, onSaved, onRefused }: { feed: BankFeed; onSaved: (answer: BankFeed) => void; onRefused: () => void }) {
  const toast = useToast();
  const [clientId, setClientId] = useState(feed.clientId);
  const [appId, setAppId] = useState(feed.appId);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  const changed = clientId.trim().toLowerCase() !== feed.clientId || appId.trim().toLowerCase() !== feed.appId;

  async function save(e: FormEvent) {
    e.preventDefault();
    if (busy || !changed) return;
    setBusy(true);
    setProblem('');
    try {
      const answer = await api.setBankFeedApp({ clientId: clientId.trim().toLowerCase(), appId: appId.trim().toLowerCase() });
      setClientId(answer.clientId);
      setAppId(answer.appId);
      toast(answer.clientId ? 'Saved' : 'Cleared');
      onSaved(answer);
    } catch (err) {
      setProblem(errorText(err));
      onRefused();
    } finally {
      setBusy(false);
    }
  }

  return (
    <form aria-labelledby="bf-app" onSubmit={(e) => void save(e)}>
      <h2 id="bf-app" tabIndex={-1}>
        App IDs from openfeed <InfoTip label="About the App IDs"><span>Once this instance is registered, copy both from openfeed’s developer portal.</span></InfoTip>
      </h2>
      {problem && <div className="error" role="alert">{problem}</div>}
      <div className="field sm">
        <label htmlFor="bf-client">Client ID</label>
        <input id="bf-client" autoComplete="off" spellCheck={false} value={clientId} onChange={(e) => setClientId(e.target.value)} />
        <small>Starts with app-.</small>
      </div>
      <div className="field sm">
        <label htmlFor="bf-appid">App ID</label>
        <input id="bf-appid" autoComplete="off" spellCheck={false} value={appId} onChange={(e) => setAppId(e.target.value)} />
      </div>
      <div className="btnrow"><button type="submit" className="btn blue sm" disabled={busy || !changed}>Save</button></div>
      {feed.connectReady
        ? <p className="okbox" role="status">Ready. An administrator can now connect a bank from any budget.</p>
        : <p className="note">Banks can be connected once the public key is set up and both IDs are saved.</p>}
    </form>
  );
}

/**
 * The public key. With none (or unreadable ones), Set up; once ready, its address and Replace keys, which asks first
 * with the server's question in a confirm of its own. Both go through a fresh sign-in; Confirm resends only the held
 * request, which carries nothing but `replace`. While the signing keys are not kept, the server's words stand in for
 * the button.
 */
function Keys({ feed, onMade, onRefused }: { feed: BankFeed; onMade: (answer: BankFeed) => void; onRefused: () => void }) {
  const toast = useToast();
  const g = useGuarded();
  const focus = useFocusTarget();
  const [replacing, setReplacing] = useState(false);
  // When the keys change underneath (another tab, a read after a refusal), a request held for a fresh sign-in belongs to
  // the old state: drop it, so Confirm never sends it. A refusal's words stay (nothing is held after one).
  const [shownKeys, setShownKeys] = useState(feed.keys);
  if (shownKeys !== feed.keys) { setShownKeys(feed.keys); setReplacing(false); }
  const droppedFor = useRef(feed.keys);
  useEffect(() => {
    if (droppedFor.current === feed.keys) return;
    droppedFor.current = feed.keys;
    if (g.holding()) g.drop();
  });
  // The question takes the focus when it opens, so it is read before its buttons.
  useEffect(() => { if (replacing) document.getElementById('bf-rq')?.focus(); }, [replacing]);

  const make = (replace: boolean) => g.act(
    (proof) => api.makeBankFeedKeys(proof ? { replace, currentPassword: proof } : { replace }),
    (answer) => {
      setReplacing(false);
      toast(replace ? 'Bank feed keys replaced' : 'Bank feed keys made. Copy the public key address into openfeed.');
      onMade(answer);
      focus('bf-jurl');
    },
    // Any refusal but the request for a fresh sign-in (which is held for Confirm) reads again.
    (e) => { if (!(e instanceof ApiError && e.status === 403 && e.freshSignIn)) onRefused(); });
  const keep = () => { g.drop(); setReplacing(false); focus('bf-keys'); };
  const proof = <FreshProof fresh={g.fresh} idPrefix="bf-keys" section="bankfeed" onRetry={() => void g.retry()} onCancel={g.drop} />;
  const notKept = <p className="err" role="alert">{feed.keysNotKeptText}</p>;

  if (feed.keys === 'ready') {
    return (
      <>
        <h2 id="bf-keys" tabIndex={-1}>
          Public key <InfoTip label="About the public key"><span>The other key, which proves each request is this instance’s own, is never published.</span></InfoTip>
        </h2>
        <CopyField id="bf-jurl" url={feed.jwksUrl} label="Public key address" />
        {!feed.keysInDataDir ? notKept : replacing ? (
          <div className="proof" role="group" aria-labelledby="bf-rq">
            <p id="bf-rq" tabIndex={-1}><b>Replace the keys?</b> {feed.keysExistQuestion}</p>
            <div className="btnrow" style={{ marginTop: 0 }}>
              {/* The second click of a double click on Replace keys would land here: only a single click confirms. */}
              <button type="button" className="btn blue sm" disabled={g.fresh.busy} onClick={(e) => { if (e.detail <= 1) void make(true); }}>Replace keys</button>
              <button type="button" className="btn ghost sm" onClick={keep}>Keep them</button>
            </div>
          </div>
        ) : <p className="note"><button type="button" className="linkbtn" onClick={() => setReplacing(true)}>Replace keys</button></p>}
        {/* Also outside the question: a Set up refused because keys appeared meanwhile keeps its words here. */}
        {feed.keysInDataDir && proof}
      </>
    );
  }
  return (
    <>
      <h2 id="bf-keys" tabIndex={-1}>
        Public key <InfoTip label="About the public key"><span>Makes this instance’s keys and publishes the public one for openfeed.</span></InfoTip>
      </h2>
      {!feed.keysInDataDir ? notKept : (
        <>
          {feed.keys === 'unreadable' && <p className="err" role="alert">{feed.keysUnreadableText}</p>}
          <div className="btnrow"><button type="button" className="btn blue sm" disabled={g.fresh.busy} onClick={() => void make(false)}>Set up bank feed</button></div>
          {proof}
        </>
      )}
    </>
  );
}

/** An address the server built, read-only, with a Copy button that copies exactly it. */
function CopyField({ id, url, label }: { id: string; url: string; label: string }) {
  const copy = useCopy();
  return (
    <div className="field sm">
      <label htmlFor={id}>{label}</label>
      <div className="inline">
        <input id={id} value={url} readOnly onFocus={(e) => e.currentTarget.select()} />
        <button type="button" className="btn ghost sm" aria-label={`Copy ${label.toLowerCase()}`} onClick={() => void copy(url, id, label)}>Copy</button>
      </div>
    </div>
  );
}
