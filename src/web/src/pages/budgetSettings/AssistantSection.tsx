import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api, ApiError, errorText } from '../../api';
import type { AssistantKeyMade, AssistantView } from '../../api/types';
import { ignoreHeldEnter } from '../../bankFeed/logic';
import { budgetSettingsPath } from '../../budgets/paths';
import { longDate } from '../../dates';
import { signInErrorText } from '../../labels';
import { keys, refreshAfterWrite, useAssistant } from '../../queries';
import { FreshProof } from '../../shell/FreshSignIn';
import { useFocusTarget } from '../../ui/useFocusTarget';
import { useToast } from '../../ui/Toast';
import { CopyField } from '../settings/BankFeedSection';
import { useGuarded } from '../settings/useGuarded';

/** A change got no answer, and neither did the read after it: what the screen shows may be old. */
const UNKNOWN = "The server can't be reached, so this may or may not have been saved. Reload the page to see.";
/** A request to make a key got no answer, and a read then found another key than the one it would have replaced. */
const KEY_LOST = "The key may have been made, but it can't be shown. Make a new key.";
/** Categorise and approve turned on (SPEC 4.42): an assistant already connected may not see the new tools until it reconnects. */
const RECONNECT = 'It can categorise and approve. You may have to reconnect it.';

/**
 * Budget settings' AI assistant (docs/SPEC.md 4.40 and 4.42, "In the client"; mockups/budget-settings.html), for an admin:
 * the key an AI assistant uses to read this budget, and, with payees, to categorise and approve what is waiting. Off until a
 * key is made. Every fact, and the words about the address, are the server's. Keyed by budget where it is drawn, so nothing
 * here outlives a change of budget.
 */
export function AssistantSection({ budgetId }: { budgetId: string }) {
  const { data: view, error } = useAssistant(budgetId);
  const changes = view?.mayChange ?? false;
  return (
    <section aria-labelledby="ai-title">
      <div className="sechead">
        <h2 id="ai-title" tabIndex={-1}>AI assistant</h2>
        <p>{`Lets an AI assistant you use, such as Claude, answer questions about this budget. It can read the budget, accounts, balances, transactions and reports${changes ? ', and can give a category to bank transactions that are waiting, and approve them. It' : ', and'} can't change anything${changes ? ' else' : ''}. What it reads goes to the company that runs the assistant.`}</p>
      </div>
      {error && !view && <p className="err" role="alert">{errorText(error)}</p>}
      {view && <AssistantBody budgetId={budgetId} view={view} />}
    </section>
  );
}

type Guard = ReturnType<typeof useGuarded>;
const askedForProof = (e: unknown) => e instanceof ApiError && e.status === 403 && e.freshSignIn !== null;

/** Finds the control with this id once it can take the focus: null while it is disabled, the section's heading once it is gone. */
const control = (id: string) => () => {
  const el = document.getElementById(id);
  if (!el) return document.getElementById('ai-title');
  return (el instanceof HTMLButtonElement || el instanceof HTMLInputElement) && el.disabled ? null : el;
};
/** A proof box's password field, or its single sign-on button. */
const proofControl = (prefix: string) => () =>
  document.getElementById(`${prefix}-current`) ?? document.getElementById(`${prefix}-proof-msg`)?.parentElement?.querySelector('button') ?? null;

/** A button that a held Enter never presses, and the second click of a double click neither: it may land on a control the first one drew. */
function Press({ id, primary = false, disabled, onPress, children }: { id?: string; primary?: boolean; disabled: boolean; onPress: () => void; children: ReactNode }) {
  return (
    <button type="button" id={id} className={`btn ${primary ? 'blue' : 'ghost'} sm`} disabled={disabled} onKeyDown={ignoreHeldEnter}
      onClick={(e) => { if (e.detail <= 1) onPress(); }}>{children}</button>
  );
}

function AssistantBody({ budgetId, view }: { budgetId: string; view: AssistantView }) {
  const qc = useQueryClient();
  const toast = useToast();
  const focus = useFocusTarget();
  const [params, setParams] = useSearchParams();
  // The key as just made: held here and nowhere else (never a query, storage or an address), and shown only while it is
  // still the budget's key, so one replaced or turned off meanwhile leaves the page.
  const [made, setMade] = useState<{ keyId: string | null; key: string } | null>(null);
  /** The payees tick: the form's own before a key exists; after, what is being asked for, or null for what is stored. */
  const [want, setWant] = useState<boolean | null>(null);
  /** The categorise and approve tick (SPEC 4.42), the same way: the form's own before a key exists, then what is being asked for. */
  const [wantChange, setWantChange] = useState<boolean | null>(null);
  const [asking, setAsking] = useState<'key' | 'off' | null>(null);
  // A refusal's words, or a refused single-sign-on round trip's. `lostKey` names the key on screen when the request was sent.
  const [problem, setProblem] = useState<{ text: string; lostKey?: string | null }>(() => ({ text: signInErrorText(params.get('error')) }));
  const [sending, setSending] = useState(false);
  const turnOn = useGuarded();
  const newKey = useGuarded();
  const payeesOn = useGuarded();
  const changesOn = useGuarded();
  const guards = [turnOn, newKey, payeesOn, changesOn];
  const busy = sending || guards.some((g) => g.fresh.busy);
  const on = view.keyId !== null;

  useEffect(() => {
    if (!params.has('error')) return;
    if (signInErrorText(params.get('error'))) focus('ai-title'); // the words are drawn well down the page
    const rest = new URLSearchParams(params);
    rest.delete('error');
    setParams(rest, { replace: true });
  }, [params, setParams, focus]);

  // When the key changes underneath (another tab, a read after a refusal), a question and a request held for a fresh
  // sign-in belong to the old one: both go, so Confirm never sends it.
  const [shownKey, setShownKey] = useState(view.keyId);
  if (shownKey !== view.keyId) { setShownKey(view.keyId); setAsking(null); setWant(null); setWantChange(null); }
  const droppedFor = useRef(view.keyId);
  useEffect(() => {
    if (droppedFor.current === view.keyId) return;
    droppedFor.current = view.keyId;
    for (const g of guards) if (g.holding()) g.drop();
  });
  // A request to turn categorise and approve on, held for a fresh sign-in, was made for payees on and it off: when either
  // changes underneath (another tab, a re-read), it goes, so Confirm never sends it, and the tick shows what is stored.
  const changeState = `${view.includePayees}/${view.mayChange}`;
  const [shownChangeState, setShownChangeState] = useState(changeState);
  if (shownChangeState !== changeState) { setShownChangeState(changeState); if (on) setWantChange(null); }
  const droppedChangeFor = useRef(changeState);
  useEffect(() => {
    if (droppedChangeFor.current === changeState) return;
    droppedChangeFor.current = changeState;
    if (changesOn.holding()) changesOn.drop();
  });

  /** Puts a write's answer on screen (never the key), then reads again; a read begun before the write never lands over it. */
  const refresh = (answer?: AssistantView) =>
    refreshAfterWrite(qc, budgetId, [keys.assistant(budgetId)], answer && (() => qc.setQueryData(keys.assistant(budgetId), answer)));
  /** One thing is asked or confirmed at a time: starting another forgets the last. */
  function forget() {
    for (const g of guards) g.drop();
    setProblem({ text: '' });
    if (on) { setWant(null); setWantChange(null); }
  }
  /** Any refusal but the request for proof: its words, what there is now, and the focus back where the press was. */
  async function refused(e: unknown, back: string, lostKey?: string | null) {
    const lost = !(e instanceof ApiError) || e.status >= 500;
    setProblem(lost && lostKey !== undefined ? { text: errorText(e), lostKey } : { text: errorText(e) });
    setAsking(null);
    // Busy until it has read again: another press would be judged on a screen that may be out of date, and would clear the words.
    setSending(true);
    try { await refresh(); } finally { setSending(false); }
    if (lost && qc.getQueryState(keys.assistant(budgetId))?.status === 'error') setProblem((p) => ({ ...p, text: UNKNOWN }));
    // The read may have turned the section round (a key made or gone meanwhile): the focus waits until that is drawn.
    const nowOn = (qc.getQueryData<AssistantView>(keys.assistant(budgetId)) ?? view).keyId !== null;
    focus(() => ((document.getElementById('ai-on') === null) === nowOn ? control(back)() : null));
  }

  function makeKey(g: Guard, prefix: string, back: string) {
    const replaces = view.keyId;
    // The ticks are sent only for a first key, and together (SPEC 4.42): a new key keeps the stored settings.
    const body = replaces === null ? { replaces, includePayees: want ?? false, mayChange: (want ?? false) && (wantChange ?? false) } : { replaces };
    setProblem({ text: '' });
    void g.act(
      (proof) => api.forBudget(budgetId).makeAssistantKey(proof ? { ...body, currentPassword: proof } : body),
      (answer: AssistantKeyMade) => {
        setMade({ keyId: answer.assistant.keyId, key: answer.key });
        setAsking(null);
        setWant(null);
        setWantChange(null);
        void refresh(answer.assistant);
        // Found only once the answer is on screen: until then the box is not drawn.
        focus(() => document.getElementById('ai-key'));
      },
      (e) => { if (!askedForProof(e)) void refused(e, back, replaces); else if (g.holding()) focus(proofControl(prefix)); });
  }

  async function saved(answer: AssistantView, words: string) {
    await refresh(answer);
    setWant((w) => (w === answer.includePayees ? null : w));
    toast(words);
    focus(control('ai-payees'));
  }
  async function payees(include: boolean) {
    forget();
    setAsking(null);
    const { keyId } = view;
    // Before a key, unticking payees takes the second tick with them, as the server would.
    if (keyId === null) { setWant(include); if (!include) setWantChange(null); return; }
    const stored = view.includePayees;
    setWant(include === stored ? null : include);
    if (include === stored) return;   // unticked while being confirmed: nothing was saved, so nothing is sent
    if (include) {
      void payeesOn.act(
        (proof) => api.forBudget(budgetId).setAssistantPayees(proof ? { keyId, includePayees: true, currentPassword: proof } : { keyId, includePayees: true }),
        (answer) => void saved(answer, 'It can read payees and notes'),
        (e) => { if (!askedForProof(e)) { setWant(null); void refused(e, 'ai-payees'); } else if (payeesOn.holding()) focus(proofControl('ai-payees')); });
      return;
    }
    setSending(true);
    try {
      await saved(await api.forBudget(budgetId).setAssistantPayees({ keyId, includePayees: false }), "It can't read payees or notes now");
    } catch (e) {
      setWant(null);
      await refused(e, 'ai-payees');
    } finally {
      setSending(false);
    }
  }

  async function savedChange(answer: AssistantView, words: string) {
    await refresh(answer);
    setWantChange((w) => (w === answer.mayChange ? null : w));
    toast(words);
    focus(control('ai-change'));
  }
  /** The categorise and approve tick (SPEC 4.42): on needs a fresh sign-in, off none; the server says when payees are off. */
  async function changes(allow: boolean) {
    forget();
    setAsking(null);
    const { keyId } = view;
    if (keyId === null) { setWantChange(allow); return; }
    const stored = view.mayChange;
    setWantChange(allow === stored ? null : allow);
    if (allow === stored) return;   // unticked while being confirmed: nothing was saved, so nothing is sent
    if (allow) {
      void changesOn.act(
        (proof) => api.forBudget(budgetId).setAssistantChanges(proof ? { keyId, mayChange: true, currentPassword: proof } : { keyId, mayChange: true }),
        (answer) => void savedChange(answer, RECONNECT),
        // Refused because payees are off: the focus goes to the payees tick, the one that would make this available.
        (e) => { if (!askedForProof(e)) { setWantChange(null); void refused(e, e instanceof ApiError && e.code === 'assistant_needs_payees' ? 'ai-payees' : 'ai-change'); } else if (changesOn.holding()) focus(proofControl('ai-change')); });
      return;
    }
    setSending(true);
    try {
      await savedChange(await api.forBudget(budgetId).setAssistantChanges({ keyId, mayChange: false }), "It can't change anything now");
    } catch (e) {
      setWantChange(null);
      await refused(e, 'ai-change');
    } finally {
      setSending(false);
    }
  }

  async function turnOff() {
    forget();
    setSending(true);
    const isOff = () => {
      setMade(null);
      setAsking(null);
      setProblem({ text: '' });
      toast('AI assistant turned off');
      focus('ai-title');
    };
    try {
      await api.forBudget(budgetId).turnOffAssistant();
      await refresh({ ...view, keyId: null, includePayees: false, mayChange: false, madeOn: null, madeBy: null, lastUsedOn: null });
      isOff();
    } catch (e) {
      await refused(e, 'ai-ask-off');
      // The answer was lost, not the request: the end is the one asked for.
      if (qc.getQueryData<AssistantView>(keys.assistant(budgetId))?.keyId === null) isOff();
    } finally {
      setSending(false);
    }
  }

  const ask = (what: 'key' | 'off') => { forget(); setAsking(what); focus(control('ai-keep')); };
  const keep = () => { const back = asking === 'key' ? 'ai-ask-key' : 'ai-ask-off'; forget(); setAsking(null); focus(control(back)); };
  const proof = (g: Guard, prefix: string, back: string, why: string) => g.fresh.need !== null && (
    <FreshProof fresh={g.fresh} idPrefix={prefix} returnTo={budgetSettingsPath(budgetId)} why={why} onRetry={() => void g.retry()}
      onCancel={() => { g.drop(); if (g === payeesOn) setWant(null); if (g === changesOn) setWantChange(null); focus(control(back)); }} />
  );

  const words = problem.lostKey !== undefined && on && view.keyId !== problem.lostKey ? KEY_LOST : problem.text;
  const tick = (
    <label className="check">
      <input type="checkbox" id="ai-payees" checked={want ?? view.includePayees} disabled={busy} onChange={(e) => void payees(e.target.checked)} />
      <span>Include payees and notes<small className="note" style={{ display: 'block' }}>Off, it can&apos;t see them, or the names of your pays.</small></span>
    </label>
  );
  // Categorise and approve needs payees as stored, or as the form has them before a key (SPEC 4.42).
  const payeesIncluded = on ? view.includePayees : want ?? false;
  const changeTick = (
    <label className="check">
      <input type="checkbox" id="ai-change" checked={payeesIncluded && (wantChange ?? view.mayChange)} disabled={busy || !payeesIncluded}
        onChange={(e) => void changes(e.target.checked)} />
      <span>Let it categorise and approve<small className="note" style={{ display: 'block' }}>
        {payeesIncluded ? 'Only bank transactions waiting for approval. It never replaces a category. All accounts shows what it changed.' : 'Include payees and notes first.'}
      </small></span>
    </label>
  );
  return (
    <>
      {words && <p className="err" role="alert">{words}</p>}
      {!on ? (
        <>
          {tick}
          {changeTick}
          <div className="btnrow"><Press id="ai-on" primary disabled={busy} onPress={() => makeKey(turnOn, 'ai-on', 'ai-on')}>Turn on</Press></div>
          {proof(turnOn, 'ai-on', 'ai-on', 'Anyone who has the key can read this budget without signing in.')}
        </>
      ) : (
        <div className="bcard" style={{ gap: 12, paddingBottom: 14 }}>
          <header style={{ paddingBottom: 0 }}><h2>Connection</h2><span className="pill on">On</span></header>
          <CopyField id="ai-url" url={view.address} label="Address" />
          <p className={view.reach === 'internet' ? 'note' : 'warnbox'} style={{ margin: 0 }}>{view.addressWords}</p>
          {made !== null && made.keyId === view.keyId && (
            <>
              <CopyField id="ai-key" url={made.key} label="Key" />
              <p className="note">Copy the key now: it isn&apos;t shown again. The assistant sends it as <code>Authorization: Bearer</code>.</p>
            </>
          )}
          {view.madeOn !== null && view.madeBy !== null && (
            <p className="note">
              {`Made ${longDate(view.madeOn)} by ${view.madeBy}. It stops working if ${view.madeBy} stops being an administrator. ${view.lastUsedOn ? `Last used ${longDate(view.lastUsedOn)}.` : 'Not used yet.'}`}
            </p>
          )}
          {tick}
          {changeTick}
          {proof(payeesOn, 'ai-payees', 'ai-payees', 'Anyone who has the key will be able to read payees and notes too.')}
          {proof(changesOn, 'ai-change', 'ai-change', 'Anyone who has the key will be able to give categories to bank transactions that are waiting, and approve them.')}
          {asking ? (
            <>
              <div className="warnbox" role="group" aria-labelledby="ai-q">
                <p id="ai-q"><b>{asking === 'key' ? 'Make a new key?' : 'Turn it off?'}</b> {asking === 'key' ? 'The old key stops working at once.' : 'The key stops working at once.'}</p>
                <div className="btnrow" style={{ marginTop: 0 }}>
                  {asking === 'key'
                    ? <Press primary disabled={busy} onPress={() => makeKey(newKey, 'ai-new', 'ai-ask-key')}>Make a new key</Press>
                    : <Press primary disabled={busy} onPress={() => void turnOff()}>Turn off</Press>}
                  <Press id="ai-keep" disabled={busy} onPress={keep}>Keep it</Press>
                </div>
              </div>
              {proof(newKey, 'ai-new', 'ai-keep', 'Anyone who has the new key can read this budget without signing in.')}
            </>
          ) : (
            <div className="btnrow" style={{ marginTop: 0 }}>
              <Press id="ai-ask-key" disabled={busy} onPress={() => ask('key')}>New key</Press>
              <Press id="ai-ask-off" disabled={busy} onPress={() => ask('off')}>Turn off</Press>
            </div>
          )}
        </div>
      )}
    </>
  );
}
