import { useRef, useState, type FormEvent, type ReactNode } from 'react';
import { useNavigate } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api, ApiError } from '../../api';
import { SIGN_IN_PATH } from '../../api/http';
import type { AuthConfig, BudgetGrant, Id, Invite, InviteWithToken, Me, SignInProof, UpdateUserRequest, UserSummary } from '../../api/types';
import { keys, useAuthConfig, useBudgets, useMe, useOwnBudgetsChanged, useSecondFactor } from '../../queries';
import { gainWords, grantsText, inviteExpiryLine, inviteLink, isLastAdmin, lastSignedInText, sameGrants, signsInWith, type SettingsSection } from '../../settings/logic';
import { FreshProof, settingsReturnUrl } from '../../shell/FreshSignIn';
import { NO_BUDGET_TEXT } from '../../shell/OpenBudget';
import { SsoButton } from '../../ui/SsoButton';
import { CodeField } from '../../ui/CodeInput';
import { PasswordInput } from '../../ui/PasswordInput';
import { now } from '../../clock';
import { useToast } from '../../ui/Toast';
import { useFocusTarget } from '../../ui/useFocusTarget';
import { AccessChoice } from './AccessChoice';
import { Row } from './Row';
import { OtherTwoStepRow, TwoStepRow } from './TwoStep';
import { useCopy, useGuarded } from './useGuarded';

/** After you change your own password: this browser stays signed in, every other session ends. */
export const OWN_PASSWORD_CHANGED = 'Your password was changed. Other devices have been signed out.';
/** Shown on the sign-in page if, after that, this browser turns out to be signed out too. */
export const OWN_PASSWORD_SIGNED_OUT = 'Your password was changed, so you were signed out. Sign in with the new password.';
const INVITE_DAYS = 7;
const NO_PASSWORDS = { current: '', code: '', next: '', again: '' };

type Ways = Pick<AuthConfig, 'passwordEnabled' | 'oidcEnabled' | 'oidcLabel' | 'oidcIconUrl'>;
const NO_CONFIG: Ways = { passwordEnabled: false, oidcEnabled: false, oidcLabel: 'Single sign-on', oidcIconUrl: null };
const useWays = (): Ways => useAuthConfig().data ?? NO_CONFIG;
/** Whether the server's sign-in set-up has arrived; until then nothing is explained from it. */
const useWaysLoaded = (): boolean => !!useAuthConfig().data;

/**
 * Which budgets someone else may use, and whether they may change them (SPEC 4.10 and 4.39). An administrator sees every budget,
 * so their panel says so. For a member, a choice for each budget: saving sends the whole set; giving more than they have needs a
 * fresh sign-in, giving less does not (the server decides). As `RoleRow`: the choices are locked while their request is on its
 * way, a change of choice drops one held for proof, and any change of what is stored forgets the choice.
 */
function BudgetsRow({ u }: { u: UserSummary }) {
  const qc = useQueryClient();
  const toast = useToast();
  const g = useGuarded();
  const focusTo = useFocusTarget();
  const { data: budgets } = useBudgets();
  const [chosen, setChosen] = useState<BudgetGrant[] | null>(null);
  const stored = JSON.stringify(u.budgets);
  const [seen, setSeen] = useState(stored);
  if (seen !== stored) { setSeen(stored); setChosen(null); g.drop(); }
  const form = useRef<HTMLFormElement>(null);
  const myId = useMe().data?.id;
  const ownBudgetsChanged = useOwnBudgetsChanged();
  if (u.isAdmin) {
    return (
      <Row label="Budgets">
        <p>Every budget, as an administrator.</p>
      </Row>
    );
  }
  const given = chosen ?? u.budgets;
  const changed = !sameGrants(given, u.budgets);
  async function save(e: FormEvent) {
    e.preventDefault();
    const body = { budgets: given };
    await g.act((proof) => api.setUserBudgets(u.id, { ...body, proof }), (saved) => {
      qc.setQueryData<UserSummary[]>(keys.users, (old) => old?.map((x) => (x.id === saved.id ? saved : x)));
      void qc.invalidateQueries({ queryKey: keys.users });
      // The choice is now what is stored, and is forgotten with the next read that says so.
      // Save goes quiet, and the proof box goes: the first choice takes the focus, once it can.
      focusTo(() => form.current?.querySelector<HTMLSelectElement>('fieldset:not(:disabled) select') ?? null);
      // Your own budgets changed: what you can see changed with them.
      if (saved.id === myId) void ownBudgetsChanged();
      toast(`${u.displayName}'s budgets saved`);
    });
  }
  /** A change of choice drops a request held for proof, so Confirm only ever sends what is chosen. */
  const edit = (next: BudgetGrant[] | null) => { g.drop(); setChosen(next); };
  return (
    <Row label="Budgets">
      <form ref={form} onSubmit={(e) => void save(e)}>
        <AccessChoice idPrefix={`bud-${u.id}`} legend={`Budgets ${u.displayName} can use`} given={given} onChange={edit} disabled={g.fresh.busy} />
        <div className="btnrow" style={{ marginTop: 0 }}>
          <button type="submit" className="btn blue sm" disabled={!changed || g.fresh.busy}>Save budgets</button>
          {changed && <button type="button" className="btn ghost sm" disabled={g.fresh.busy} onClick={() => edit(null)}>Undo changes</button>}
        </div>
      </form>
      <FreshProof fresh={g.fresh} idPrefix={`bud-${u.id}`} section="people" why={gainWords(u.displayName, budgets, u.budgets, given)}
        onRetry={() => void g.retry()} onCancel={g.drop} />
    </Row>
  );
}

export function Avatar({ name, kind }: { name: string; kind: '' | 'self' | 'off' | 'invited' }) {
  return <span className={`avatar ${kind}`} aria-hidden="true">{(name.trim()[0] ?? '?').toUpperCase()}</span>;
}

function PanelTitle({ avatar, title, tags, sub }: { avatar: ReactNode; title: string; tags: ReactNode; sub: ReactNode }) {
  return (
    <div className="ptitle">
      {avatar}
      <div>
        <h2 id="pp-title" tabIndex={-1}>{title} {tags}</h2>
        <small>{sub}</small>
      </div>
    </div>
  );
}

/** "Signs in with ...", as a sentence, with the no-way-in case in the warning colour. */
function SignsIn({ u, ways }: { u: Pick<UserSummary, 'isDisabled' | 'hasPassword' | 'hasOidc'>; ways: Ways }) {
  const text = signsInWith(u, ways);
  return text.startsWith('Has no way') ? <span className="neg">{text}</span> : <>{text}</>;
}

export const ROLE_HINT = 'An administrator can add users and change sign-in, and sees every budget.';

/**
 * A person's role (SPEC 4.1b, "Users and Role"): a box with Administrator and Member. Choosing sends nothing, so moving
 * through the box with the keyboard never changes a role; Change role and Cancel appear while the choice differs from
 * the stored role, and only Change role writes (`send`, the same request the old buttons sent). A change of choice drops
 * the row's own request held for a fresh sign-in (the row has its own guard and proof box), so the box and Cancel are
 * locked while it is on its way. Whenever the stored role changes (a write, a refresh) the choice is forgotten and a
 * request held for proof is dropped, so the box shows what is stored and Confirm cannot send what it no longer shows.
 * The last administrator's box is disabled, with the reason.
 */
function RoleRow({ id, isAdmin, self, last, send }: {
  id: Id; isAdmin: boolean; self: boolean; last: boolean;
  /** Sends the change through the row's guard; `done` runs once the server took it, on the first send or on a resend after a fresh sign-in. */
  send: (isAdmin: boolean, guard: ReturnType<typeof useGuarded>, done: () => void) => void;
}) {
  const guard = useGuarded();
  const focusTo = useFocusTarget();
  const stored = isAdmin ? 'admin' : 'member';
  const [chosen, setChosen] = useState<'admin' | 'member' | null>(null);
  // Any change of the stored role (a write, a refresh) forgets the choice, even one that comes back to where it was.
  const [seen, setSeen] = useState(stored);
  if (seen !== stored) { setSeen(stored); setChosen(null); guard.drop(); }
  const box = useRef<HTMLSelectElement>(null);
  const choice = chosen ?? stored;
  const busy = guard.fresh.busy;
  const changed = choice !== stored;
  function choose(v: string) {
    guard.drop();
    setChosen(v === 'admin' ? 'admin' : 'member');
  }
  function cancel() {
    guard.drop();
    setChosen(null);
    box.current?.focus();
  }
  function save() {
    // Once the server takes it the stored role is the choice, so the buttons (or the proof box) go: the focus goes to the
    // box, after the commit that enables it again (a disabled box cannot take it).
    send(choice === 'admin', guard, () => focusTo(() => (box.current && !box.current.disabled ? box.current : null)));
  }
  const whyId = `la-${id}`;
  return (
    <Row label="Role">
      <div className="inline" style={{ maxWidth: 420 }}>
        <select id={`role-${id}`} ref={box} aria-label="Role" value={choice} disabled={last || busy} aria-describedby={last ? whyId : undefined}
          onChange={(e) => choose(e.target.value)}>
          <option value="admin">Administrator</option>
          <option value="member">Member</option>
        </select>
        {changed && (
          <>
            <button type="button" className="btn blue sm" disabled={busy} onClick={save}>Change role</button>
            <button type="button" className="btn ghost sm" disabled={busy} onClick={cancel}>Cancel</button>
          </>
        )}
      </div>
      {last ? <small id={whyId}>{self ? 'You are' : 'They are'} the only administrator. Make someone else one first.</small>
        : changed && choice === 'member' && !self ? <small>Making them a member also cancels any invite links they made.</small>
        : <small>{ROLE_HINT}</small>}
      <FreshProof fresh={guard.fresh} idPrefix={`role-${id}`} section="people" onRetry={() => void guard.retry()} onCancel={guard.drop} />
    </Row>
  );
}

/** Checks the session after your own password changed; if this browser was signed out after all, says so on the sign-in page. */
function useAfterOwnPassword() {
  const qc = useQueryClient();
  const toast = useToast();
  const navigate = useNavigate();
  return () => {
    void qc.fetchQuery({ queryKey: keys.me, queryFn: () => api.getMe(), staleTime: 0 })
      .then(() => toast(OWN_PASSWORD_CHANGED))
      .catch((e: unknown) => {
        if (e instanceof ApiError && e.status === 401) {
          qc.clear();
          navigate(SIGN_IN_PATH, { replace: true, state: { notice: OWN_PASSWORD_SIGNED_OUT } });
        } else toast(OWN_PASSWORD_CHANGED);
      });
  };
}

/**
 * Your own account: your name and password (PATCH /auth/me), connecting or disconnecting single sign-on, and, for an
 * administrator, stepping down. `users` is the people list when an administrator is looking, for the last-administrator rule.
 */
export function SelfPanel({ me, users, go, onSteppedDown }: {
  me: Me; users: UserSummary[] | undefined; go: (s: SettingsSection) => void;
  /** After you stop being an administrator: the section draws your member view, which takes the focus. */
  onSteppedDown?: () => void;
}) {
  const ways = useWays();
  const loaded = useWaysLoaded();
  const qc = useQueryClient();
  const toast = useToast();
  const afterOwnPassword = useAfterOwnPassword();
  const ownBudgetsChanged = useOwnBudgetsChanged();
  const name = useGuarded();
  const pw = useGuarded();
  const sso = useGuarded();
  const [draftName, setDraftName] = useState(me.displayName);
  const [editingPw, setEditingPw] = useState(false);
  const [f, setF] = useState(NO_PASSWORDS);
  const twoStepOn = useSecondFactor(me).data?.state === 'on';
  const [pwProblem, setPwProblem] = useState('');
  const [ssoAction, setSsoAction] = useState<'connect' | 'disconnect'>('connect');
  const [leaving, setLeaving] = useState(false);
  const leavingNow = useRef(false); // a second click before the re-render still sees it
  const navigate = useNavigate();
  const asUser = users?.find((u) => u.id === me.id);
  // A member's GET /budgets is exactly the budgets they have been given, each with whether they may change it.
  const { data: visible } = useBudgets();
  const ownBudgets = grantsText(visible, (visible ?? []).map((b) => ({ budgetId: b.id, access: b.canEdit ? 'edit' : 'view' })));
  const lastAdmin = !!asUser && !!users && isLastAdmin(asUser, users);
  const label = ways.oidcLabel;

  const refresh = () => Promise.all([qc.invalidateQueries({ queryKey: keys.me }), qc.invalidateQueries({ queryKey: keys.users }), qc.invalidateQueries({ queryKey: keys.secondFactor(me.id) })]);

  async function saveName(e?: FormEvent) {
    e?.preventDefault();
    await name.act(() => api.updateMe({ displayName: draftName.trim() }), (m) => {
      qc.setQueryData(keys.me, m);
      void qc.invalidateQueries({ queryKey: keys.users });
      toast('Name saved');
    });
  }

  async function savePassword(e: FormEvent) {
    e.preventDefault();
    setPwProblem('');
    if (f.next !== f.again) { setF(NO_PASSWORDS); setPwProblem('The two new passwords do not match. Type them again.'); return; }
    const sent = { ...f };
    setF(NO_PASSWORDS); // every box is emptied as the request goes
    // What was typed here, the current password and, with two-step sign-in on, the code, is the proof on the first send; a
    // resend after the server asks uses the proof box.
    const typed: SignInProof = { ...(sent.current && { password: sent.current }), ...(sent.code && { code: sent.code }) };
    let first = true;
    await pw.act((asked) => {
      const proof = first ? typed : asked;
      first = false;
      return api.updateMe({ password: sent.next, ...(proof && Object.keys(proof).length ? { proof } : {}) });
    }, (m) => {
      qc.setQueryData(keys.me, m);
      void qc.invalidateQueries({ queryKey: keys.users });
      void qc.invalidateQueries({ queryKey: keys.secondFactor(me.id) }); // a first password makes it possible; a backup code may have been used
      setEditingPw(false);
      afterOwnPassword();
    }, () => { if (typed.code) void qc.invalidateQueries({ queryKey: keys.secondFactor(me.id) }); });
  }

  /** Typing in the password form drops a request held for proof: Confirm only ever sends what the form shows. */
  function editPw(change: Partial<typeof f>) { pw.drop(); setF((p) => ({ ...p, ...change })); }
  function cancelPw() { pw.drop(); setEditingPw(false); setF(NO_PASSWORDS); setPwProblem(''); }

  async function connect() {
    setSsoAction('connect');
    await sso.act((proof) => api.startOidcLink({ proof, returnUrl: settingsReturnUrl('people') }),
      ({ url }) => window.location.assign(url));
  }
  async function disconnect() {
    setSsoAction('disconnect');
    await sso.act((proof) => api.unlinkOidc({ proof }), () => {
      toast('Single sign-on disconnected. Your other devices have been signed out.');
      // The server re-issued this session and ended the others: check it again.
      void refresh();
    });
  }
  async function stepDown(role: ReturnType<typeof useGuarded>) {
    await role.act((proof) => api.updateUser(me.id, { isAdmin: false, proof }), () => {
      toast('You are no longer an administrator');
      // Become a member on screen first, so the administrator-only lists unmount; then drop them rather than refetch (a member gets 403).
      qc.setQueryData<Me>(keys.me, (old) => (old ? { ...old, isAdmin: false } : old));
      for (const key of [keys.users, keys.invites, keys.signInSettings, keys.bankFeed]) qc.removeQueries({ queryKey: key });
      void qc.invalidateQueries({ queryKey: keys.me });
      // A member sees only the budgets given to them: drop what was read as an administrator.
      void ownBudgetsChanged();
      onSteppedDown?.();
    });
  }

  /**
   * Ends every session of yours, this one included (SPEC 4.1d). Afterwards it does what Sign out does after its request:
   * a 401 means this browser was already signed out, so it goes to the sign-in page all the same.
   */
  async function signOutEverywhere() {
    if (leavingNow.current) return;
    leavingNow.current = true;
    setLeaving(true);
    try {
      await api.logoutEverywhere();
    } catch (e) {
      if (!(e instanceof ApiError && e.status === 401)) {
        leavingNow.current = false;
        setLeaving(false);
        toast('Could not reach the server to sign out everywhere. You may still be signed in.');
        return;
      }
    }
    qc.clear();
    navigate(SIGN_IN_PATH, { replace: true });
  }

  // Explained, not enforced: the server refuses a disconnect that would leave no way in, and its words are shown.
  const stuck = loaded && (!me.hasPassword || !ways.passwordEnabled);
  let ssoBody: ReactNode;
  if (!loaded) {
    ssoBody = <p aria-busy="true">Loading</p>;
  } else if (!ways.oidcEnabled) {
    ssoBody = me.isAdmin
      ? <><p>Single sign-on is not set up yet.</p><div className="btnrow"><button type="button" className="btn ghost sm" onClick={() => go('sso')}>Set up single sign-on</button></div></>
      : <p className="note">Single sign-on is not set up on this server.</p>;
  } else if (me.hasOidc) {
    ssoBody = (
      <>
        <p><span className="ok">Connected.</span></p>
        <div className="btnrow">
          <button type="button" className="btn ghost sm" disabled={sso.fresh.busy} aria-describedby={stuck ? 'why-sso' : undefined} onClick={() => void disconnect()}>Disconnect</button>
        </div>
        {stuck && <small id="why-sso">It is your only way in, so it cannot be disconnected{ways.passwordEnabled ? '. Set a password first.' : ' while password sign-in is off.'}</small>}
      </>
    );
  } else {
    ssoBody = (
      <>
        <p>Not connected.</p>
        <div className="btnrow"><SsoButton variant="blue sm" iconUrl={ways.oidcIconUrl} disabled={sso.fresh.busy} onClick={() => void connect()}>Connect {label}</SsoButton></div>
      </>
    );
  }

  let pwBody: ReactNode;
  if (!ways.passwordEnabled) pwBody = <p className="note">Password sign-in is turned off.</p>;
  else if (editingPw) {
    pwBody = (
      <form onSubmit={(e) => void savePassword(e)} onKeyDown={(e) => { if (e.key === 'Escape') cancelPw(); }}>
        {me.hasPassword && (
          <div className="field sm"><label htmlFor="pw-cur">Current password</label>
            <PasswordInput id="pw-cur" autoComplete="current-password" value={f.current} autoFocus onChange={(e) => editPw({ current: e.target.value })} /></div>
        )}
        {twoStepOn && <CodeField id="pw-code" value={f.code} onChange={(code) => editPw({ code })} />}
        <div className="field sm"><label htmlFor="pw-new">New password</label>
          <PasswordInput id="pw-new" autoComplete="new-password" value={f.next} autoFocus={!me.hasPassword} onChange={(e) => editPw({ next: e.target.value })} />
          <small>At least 10 characters.</small></div>
        <div className="field sm"><label htmlFor="pw-new2">New password again</label>
          <PasswordInput id="pw-new2" autoComplete="new-password" value={f.again} onChange={(e) => editPw({ again: e.target.value })} /></div>
        {pwProblem && <p className="err" role="alert">{pwProblem}</p>}
        <div className="btnrow" style={{ marginTop: 0 }}>
          <button className="btn blue sm" type="submit" disabled={!f.next || pw.fresh.busy}>{me.hasPassword ? 'Change password' : 'Set password'}</button>
          <button type="button" className="btn ghost sm" onClick={cancelPw}>Cancel</button>
        </div>
      </form>
    );
  } else {
    pwBody = (
      <>
        <p>{me.hasPassword ? 'You have a password.' : 'You have no password.'}</p>
        <div className="btnrow"><button type="button" className="btn ghost sm" onClick={() => setEditingPw(true)}>{me.hasPassword ? 'Change password' : 'Set a password'}</button></div>
        <small>Changing it signs you out on your other devices.</small>
      </>
    );
  }

  const tags = <><span className="tag you">You</span>{me.isAdmin && <span className="tag">Administrator</span>}</>;
  return (
    <>
      <PanelTitle avatar={<Avatar name={me.displayName} kind="self" />} title={me.displayName} tags={tags}
        sub={`${me.username}. Last signed in: ${lastSignedInText(me.lastSignedInAt, now())}.`} />
      <Row label="Display name">
        <form className="inline" style={{ maxWidth: 420 }} onSubmit={(e) => void saveName(e)}>
          <input id="self-name" aria-label="Display name" value={draftName} autoComplete="name" onChange={(e) => { name.drop(); setDraftName(e.target.value); }} />
          <button type="submit" className="btn ghost sm" disabled={name.fresh.busy || draftName.trim() === me.displayName}>Save</button>
        </form>
        <small>Your username, <b>{me.username}</b>, cannot be changed.</small>
        <FreshProof fresh={name.fresh} idPrefix="self-name" section="people" onRetry={() => void name.retry()} onCancel={name.drop} />
      </Row>
      <Row label="Password">
        {pwBody}
        <FreshProof fresh={pw.fresh} idPrefix="self-pw" section="people" onRetry={() => void pw.retry()} onCancel={pw.drop} />
      </Row>
      <TwoStepRow me={me} />
      <Row label="Single sign-on">
        {ssoBody}
        <FreshProof fresh={sso.fresh} idPrefix={`self-${ssoAction}`} section="people" onRetry={() => void sso.retry()} onCancel={sso.drop} />
      </Row>
      <Row label="Budgets">
        <p>{me.isAdmin ? 'Every budget, as an administrator.' : ownBudgets ? `You can use ${ownBudgets}.` : NO_BUDGET_TEXT}</p>
      </Row>
      {me.isAdmin ? (
        <RoleRow id={me.id} isAdmin self last={lastAdmin} send={(admin, guard) => { if (!admin) void stepDown(guard); }} />
      ) : (
        <Row label="Role"><p>Member.</p></Row>
      )}
      <Row label="Sessions">
        <div className="btnrow"><button type="button" className="btn ghost sm" aria-disabled={leaving || undefined} onClick={() => void signOutEverywhere()}>Sign out everywhere</button></div>
        <small>Signs you out on every device, this one included.</small>
      </Row>
    </>
  );
}

/** Someone else, for an administrator: their role, whether they can sign in, and a new password. */
export function OtherPanel({ u, users }: { u: UserSummary; users: UserSummary[] }) {
  const ways = useWays();
  const qc = useQueryClient();
  const toast = useToast();
  const g = useGuarded();
  const access = useGuarded(); // Turn off and Turn back on: typing a new password never drops one of these
  const [resetting, setResetting] = useState(false);
  const [password, setPassword] = useState('');
  const last = isLastAdmin(u, users);
  const label = ways.oidcLabel;

  function update(body: UpdateUserRequest, done: string, after?: (saved: UserSummary) => void, guard = g) {
    return guard.act((proof) => api.updateUser(u.id, { ...body, proof }), (saved) => {
      after?.(saved);
      void qc.invalidateQueries({ queryKey: keys.users });
      void qc.invalidateQueries({ queryKey: keys.invites });
      toast(done);
    });
  }
  /** Cancelling the reset form also drops a password held for proof, so a later Confirm cannot set it. */
  function cancelReset() { g.drop(); setResetting(false); setPassword(''); }
  async function reset(e: FormEvent) {
    e.preventDefault();
    const sent = password;
    setPassword(''); // the box is emptied as the request goes
    if (await update({ password: sent }, `New password set for ${u.displayName}. They have been signed out everywhere.`)) setResetting(false);
  }

  const tags = <>{u.isAdmin && <span className="tag">Administrator</span>}{u.isDisabled && <span className="tag off">Turned off</span>}</>;
  return (
    <>
      <PanelTitle avatar={<Avatar name={u.displayName} kind={u.isDisabled ? 'off' : ''} />} title={u.displayName} tags={tags}
        sub={u.username} />
      <Row label="Signing in">
        <p><SignsIn u={u} ways={ways} />.</p>
        {ways.oidcEnabled && (u.hasOidc
          ? <p><span className="ok">Has connected {label}.</span></p>
          : <p>Has not connected {label}. Only they can, from Settings.</p>)}
      </Row>
      <RoleRow id={u.id} isAdmin={u.isAdmin} self={false} last={last}
        send={(isAdmin, guard, done) => void update({ isAdmin }, isAdmin ? `${u.displayName} is now an administrator` : `${u.displayName} is no longer an administrator`,
          (saved) => {
            // The stored role on screen at once, so the box shows what the server now holds.
            qc.setQueryData<UserSummary[]>(keys.users, (old) => old?.map((x) => (x.id === saved.id ? saved : x)));
            done();
          }, guard)} />
      <BudgetsRow key={String(u.isAdmin)} u={u} />
      <Row label="Access">
        {u.isDisabled ? (
          <>
            <p>Turned off.</p>
            <div className="btnrow"><button type="button" className="btn ghost sm" disabled={access.fresh.busy} onClick={() => void update({ isDisabled: false }, `${u.displayName} turned back on`, undefined, access)}>Turn back on</button></div>
          </>
        ) : (
          <>
            <p>Can sign in.</p>
            <div className="btnrow"><button type="button" className="btn ghost sm" disabled={access.fresh.busy} onClick={() => void update({ isDisabled: true }, `${u.displayName} turned off and signed out everywhere`, undefined, access)}>Turn off</button></div>
            <small>Turning off signs them out everywhere. Their history stays.</small>
          </>
        )}
        <FreshProof fresh={access.fresh} idPrefix={`access-${u.id}`} section="people" onRetry={() => void access.retry()} onCancel={access.drop} />
      </Row>
      <Row label="Password">
        {!ways.passwordEnabled ? <p className="note">Password sign-in is turned off.</p>
          : resetting ? (
            <form onSubmit={(e) => void reset(e)}>
              <div className="field sm">
                <label htmlFor={`reset-${u.id}`}>New password for {u.displayName}</label>
                <PasswordInput id={`reset-${u.id}`} autoComplete="new-password" value={password} autoFocus onChange={(e) => { g.drop(); setPassword(e.target.value); }}
                  onKeyDown={(e) => { if (e.key === 'Escape') { e.stopPropagation(); cancelReset(); } }} />
                <small>At least 10 characters. They can change it after signing in.</small>
              </div>
              <div className="btnrow" style={{ marginTop: 0 }}>
                <button className="btn blue sm" type="submit" disabled={!password || g.fresh.busy}>Set password</button>
                <button type="button" className="btn ghost sm" onClick={cancelReset}>Cancel</button>
              </div>
            </form>
          ) : (
            <>
              <p>{u.hasPassword ? 'Has a password.' : 'Has no password.'}</p>
              <div className="btnrow"><button type="button" className="btn ghost sm" onClick={() => setResetting(true)}>{u.hasPassword ? 'Reset password' : 'Give them a password'}</button></div>
            </>
          )}
      </Row>
      <OtherTwoStepRow key={u.id} u={u} />
      <FreshProof fresh={g.fresh} idPrefix={`row-${u.id}`} section="people" onRetry={() => void g.retry()} onCancel={g.drop} />
    </>
  );
}

function waysIn(ways: Ways): string {
  return [ways.oidcEnabled && ways.oidcLabel, ways.passwordEnabled && 'a username and password'].filter(Boolean).join(' or ') || 'how to sign in';
}

/**
 * Someone invited who has not joined. The link is shown only straight after it was made or renewed (`token`), never
 * again: the server keeps only a hash of it.
 */
export function InvitePanel({ inv, token, onRenewed, onCancelled }: {
  inv: Invite; token: string | null; onRenewed: (r: InviteWithToken) => void; onCancelled: () => void;
}) {
  const ways = useWays();
  const qc = useQueryClient();
  const toast = useToast();
  const copy = useCopy();
  const g = useGuarded();
  const link = token ? inviteLink(window.location.origin, token) : '';
  const { data: budgets } = useBudgets();
  const names = grantsText(budgets, inv.budgets);
  const expiry = inviteExpiryLine(inv);

  async function renew() {
    await g.act((proof) => api.renewInvite(inv.id, { proof }), (r) => {
      void qc.invalidateQueries({ queryKey: keys.invites });
      toast('New link made. The old one no longer works.');
      onRenewed(r);
    });
  }
  async function cancel() {
    await g.act(() => api.cancelInvite(inv.id), () => {
      void qc.invalidateQueries({ queryKey: keys.invites });
      toast(`Invite for ${inv.displayName} cancelled. The link no longer works.`);
      onCancelled();
    });
  }

  const tags = <>{inv.isAdmin && <span className="tag">Administrator</span>}{inv.isExpired ? <span className="tag off">Invite expired</span> : inv.creatorLapsed ? <span className="tag off">Invite no longer works</span> : <span className="tag wait">Invited, not yet joined</span>}</>;
  return (
    <>
      <PanelTitle avatar={<Avatar name={inv.displayName} kind="invited" />} title={inv.displayName} tags={tags} sub={expiry} />
      <Row label="Invite link">
        {token ? (
          <div className="linkout">
            <div className="inline">
              <input id={`link-${inv.id}`} aria-label={`Invite link for ${inv.displayName}`} value={link} readOnly onFocus={(e) => e.currentTarget.select()} />
              <button type="button" className="btn blue sm" onClick={() => void copy(link, `link-${inv.id}`, 'Invite link')}>Copy link</button>
            </div>
            <small>
              Shown only now: copy it before you leave. Works once, {expiry.replace(/^Invite link /, '')}. Anyone holding it can join as {inv.displayName}.
            </small>
          </div>
        ) : (
          <p className="note">
            {inv.isExpired ? 'Expired. Make a new link.'
              : inv.creatorLapsed ? 'Made by someone who can no longer invite, or in an earlier term as administrator. Make a new link.'
              : 'Shown once, when made. If it was lost, make a new link.'}
          </p>
        )}
      </Row>
      <Row label="Joins as">
        <p>{inv.isAdmin ? 'An administrator' : 'A member'}. They choose {waysIn(ways)} when they open the link.</p>
      </Row>
      <Row label="Budgets">
        <p>{inv.isAdmin ? 'Every budget, as an administrator.' : names ? `${names}.` : 'None yet. Give them budgets from their row once they have joined.'}</p>
      </Row>
      <Row label="Invite">
        <div className="btnrow">
          <button type="button" className="btn ghost sm" disabled={g.fresh.busy} onClick={() => void renew()}>Make a new link</button>
          <button type="button" className="btn ghost sm" disabled={g.fresh.busy} onClick={() => void cancel()}>Cancel invite</button>
        </div>
        <small>A new link replaces the old one and lasts {INVITE_DAYS} days.</small>
      </Row>
      <FreshProof fresh={g.fresh} idPrefix={`inv-${inv.id}`} section="people" onRetry={() => void g.retry()} onCancel={g.drop} />
    </>
  );
}

/**
 * Add a user: an invite link by default, or a username and temporary password (the existing POST /users).
 * Both need the administrator's fresh sign-in.
 */
export function AddPanel({ onInvited, onAdded, onCancel }: {
  onInvited: (r: InviteWithToken) => void; onAdded: (u: UserSummary) => void; onCancel: () => void;
}) {
  const ways = useWays();
  const qc = useQueryClient();
  const toast = useToast();
  const { data: budgets } = useBudgets();
  const g = useGuarded();
  const [f, setF] = useState({ name: '', isAdmin: false, mode: 'invite' as 'invite' | 'password', username: '', password: '', budgets: [] as BudgetGrant[] });
  const pwMode = f.mode === 'password' && ways.passwordEnabled;

  async function submit(e: FormEvent) {
    e.preventDefault();
    const displayName = f.name.trim();
    if (pwMode) {
      const body = { username: f.username.trim(), displayName, isAdmin: f.isAdmin, ...(f.password ? { password: f.password } : {}) };
      setF((p) => ({ ...p, password: '' })); // the box is emptied as the request goes
      await g.act((proof) => api.createUser({ ...body, proof }), (u) => {
        void qc.invalidateQueries({ queryKey: keys.users });
        toast(`${u.displayName} added`);
        onAdded(u);
      });
    } else {
      // An administrator sees every budget, so an administrator's invite carries none.
      const body = { displayName, isAdmin: f.isAdmin, budgets: f.isAdmin ? [] : f.budgets };
      await g.act((proof) => api.createInvite({ ...body, proof }), (r) => {
        void qc.invalidateQueries({ queryKey: keys.invites });
        toast(`Invite link made for ${r.invite.displayName}`);
        onInvited(r);
      });
    }
  }
  const cancel = () => { g.drop(); setF((p) => ({ ...p, password: '' })); onCancel(); };
  /** Any change to the form drops a request held for proof, so Confirm only ever sends what the form shows. */
  const edit = (change: Partial<typeof f>) => { g.drop(); setF((p) => ({ ...p, ...change })); };

  return (
    <div style={{ display: 'grid', gap: 12 }} onKeyDown={(e) => { if (e.key === 'Escape' && !g.fresh.need) cancel(); }}>
      <form className="addcard" role="group" aria-labelledby="add-title" onSubmit={(e) => void submit(e)}>
        <h2 id="add-title">Add a user</h2>
        <div className="field sm">
          <label htmlFor="add-name">Their name</label>
          <input id="add-name" autoComplete="off" value={f.name} autoFocus onChange={(e) => edit({ name: e.target.value })} />
          <small>They can change it later.</small>
        </div>
        <div className="field sm">
          <label htmlFor="add-role">Role</label>
          <select id="add-role" value={f.isAdmin ? 'admin' : 'member'} onChange={(e) => edit({ isAdmin: e.target.value === 'admin' })}>
            <option value="member">Member</option>
            <option value="admin">Administrator</option>
          </select>
          <small>{ROLE_HINT}</small>
        </div>
        <fieldset className="choice">
          <legend>How they get in</legend>
          <label>
            <input type="radio" name="add-mode" value="invite" checked={!pwMode} onChange={() => edit({ mode: 'invite' })} />
            <span><b>Send them an invite link</b><small>They choose {waysIn(ways)} themselves.</small></span>
          </label>
          <label>
            <input type="radio" name="add-mode" value="password" checked={pwMode} disabled={!ways.passwordEnabled} onChange={() => edit({ mode: 'password' })} />
            <span>
              <b>Give them a username and temporary password</b>
              <small>{ways.passwordEnabled ? 'For someone beside you. They change it after signing in.' : 'Not available while password sign-in is off.'}</small>
            </span>
          </label>
        </fieldset>
        {f.isAdmin ? <p className="note">Every budget, as an administrator.</p>
          : pwMode ? <p className="note">Give them budgets from their row once they are added.</p>
          : <AccessChoice idPrefix="add-b" legend="Budgets they can use" given={f.budgets} onChange={(budgets) => edit({ budgets })} disabled={g.fresh.busy} />}
        {pwMode && (
          <div className="two">
            <div className="field sm"><label htmlFor="add-user">Username</label>
              <input id="add-user" autoComplete="off" value={f.username} onChange={(e) => edit({ username: e.target.value })} /></div>
            <div className="field sm"><label htmlFor="add-temp">Temporary password</label>
              <PasswordInput id="add-temp" autoComplete="new-password" value={f.password} onChange={(e) => edit({ password: e.target.value })} />
              <small>At least 10 characters.</small></div>
          </div>
        )}
        <div className="btnrow" style={{ marginTop: 0 }}>
          <button type="submit" className="btn blue sm" disabled={!f.name.trim() || (pwMode && !f.username.trim()) || g.fresh.busy}>
            {pwMode ? 'Add user' : 'Create invite link'}
          </button>
          <button type="button" className="btn ghost sm" onClick={cancel}>Cancel</button>
        </div>
      </form>
      <FreshProof fresh={g.fresh} idPrefix="add" section="people" why={f.isAdmin || pwMode ? undefined : gainWords(f.name.trim(), budgets, [], f.budgets)} onRetry={() => void g.retry()} onCancel={g.drop} />
    </div>
  );
}
