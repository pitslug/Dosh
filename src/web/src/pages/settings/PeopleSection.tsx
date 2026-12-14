import { useEffect, useRef, useState, type KeyboardEvent, type MouseEvent, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../../api';
import type { Invite, InviteWithToken, UserSummary } from '../../api/types';
import { now } from '../../clock';
import { keys, useAuthConfig } from '../../queries';
import { inviteStatusText, lastSignedInText, lastUsedText } from '../../settings/logic';
import { AddPanel, InvitePanel, OtherPanel, SelfPanel } from './PersonPanels';
import { useFocusTarget } from '../../ui/useFocusTarget';
import { SectionHead, type SectionProps } from './SectionHead';

const LAST_HINT = 'when they last signed in, not when they last used it; a session lasts at most 90 days';

type Sel = { kind: 'user' | 'invite'; id: string } | { kind: 'add' };

/**
 * Users (SPEC 4.1b; its address word stays `people`). An administrator sees everyone, invited people included, in a table with the selected person
 * in a panel beside it; a member sees only their own account.
 */
export function PeopleSection(props: SectionProps) {
  const { me, titleRef, notice, go } = props;
  // Held here, above both views: stepping down swaps the administrator's view for the member's, and the heading of the
  // member's own panel takes the focus once it has drawn.
  const focusTo = useFocusTarget();
  const steppedDown = () => focusTo(() => document.querySelector<HTMLElement>('.ppanel.solo #pp-title'));
  if (!me.isAdmin) {
    return (
      <section aria-labelledby="sec-title">
        <SectionHead title="Your account" intro="How you sign in." titleRef={titleRef} notice={notice} />
        <div className="pane ppanel solo" id="ppanel"><SelfPanel me={me} users={undefined} go={go} onSteppedDown={steppedDown} /></div>
      </section>
    );
  }
  return <AdminPeople {...props} onSteppedDown={steppedDown} />;
}

function NameCell({ id, name, selected, extra, sub, onPick }: {
  id: string; name: string; selected: boolean; extra?: ReactNode; sub: ReactNode; onPick: (byKeyboard: boolean) => void;
}) {
  // The name is a real button, so each row is one tab stop and Enter or Space selects it; arrows move between rows.
  function keys(e: KeyboardEvent<HTMLButtonElement>) {
    if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return;
    e.preventDefault();
    const row = e.currentTarget.closest('tr');
    const next = e.key === 'ArrowDown' ? row?.nextElementSibling : row?.previousElementSibling;
    next?.querySelector<HTMLButtonElement>('button.rowpick')?.focus();
  }
  return (
    <td className="name">
      <button type="button" className="rowpick" id={`pr-${id}`} aria-current={selected ? 'true' : undefined} onKeyDown={keys}
        onClick={(e: MouseEvent) => { e.stopPropagation(); onPick(e.detail === 0); }}>
        <b>{name}</b>
      </button>
      {extra && <> {extra}</>}
      <small>{sub}</small>
    </td>
  );
}

const NA = <span aria-label="Not applicable">—</span>;

function AdminPeople({ me, titleRef, notice, go, onSteppedDown }: SectionProps & { onSteppedDown: () => void }) {
  const qc = useQueryClient();
  const users = useQuery({ queryKey: keys.users, queryFn: () => api.listUsers() });
  const invites = useQuery({ queryKey: keys.invites, queryFn: () => api.listInvites() });
  const ssoOn = useAuthConfig().data?.oidcEnabled ?? false;
  const [sel, setSel] = useState<Sel>({ kind: 'user', id: me.id });
  // The link just made or renewed, shown once in that invite's panel; gone as soon as another row is selected.
  const [shown, setShown] = useState<{ inviteId: string; token: string } | null>(null);
  const focusPanel = useRef<string | null>(null);
  const panelRef = useRef<HTMLElement>(null);

  function pick(next: Sel, byKeyboard = false, focusId = 'pp-title') {
    setSel(next);
    if (!(next.kind === 'invite' && shown?.inviteId === next.id)) setShown(null);
    panelRef.current?.scrollTo?.({ top: 0 });
    focusPanel.current = byKeyboard ? focusId : null;
  }
  useEffect(() => {
    // Kept until the element exists: a new invite's panel appears only once it is in the list.
    const el = focusPanel.current ? document.getElementById(focusPanel.current) : null;
    if (el) { focusPanel.current = null; el.focus(); }
  });

  const userList = users.data ?? [];
  const inviteList = invites.data ?? [];
  const selectedUser = sel.kind === 'user' ? userList.find((u) => u.id === sel.id) : undefined;
  const selectedInvite = sel.kind === 'invite' ? inviteList.find((i) => i.id === sel.id) : undefined;
  const isSel = (kind: 'user' | 'invite', id: string) => sel.kind === kind && sel.id === id;

  const showInvite = (r: InviteWithToken, focusId: string) => {
    // Into the list straight away, so the panel can show the link before the list is fetched again.
    qc.setQueryData<Invite[]>(keys.invites, (old) => [r.invite, ...(old ?? []).filter((i) => i.id !== r.invite.id)]);
    setSel({ kind: 'invite', id: r.invite.id });
    setShown({ inviteId: r.invite.id, token: r.token });
    focusPanel.current = focusId;
  };

  let panel: ReactNode;
  if (sel.kind === 'add') {
    panel = (
      <AddPanel onCancel={() => { setSel({ kind: 'user', id: me.id }); focusPanel.current = 'add-btn'; }}
        onInvited={(r) => showInvite(r, `link-${r.invite.id}`)}
        onAdded={(u: UserSummary) => pick({ kind: 'user', id: u.id }, true, `pr-${u.id}`)} />
    );
  } else if (selectedInvite) {
    panel = (
      <InvitePanel key={selectedInvite.id} inv={selectedInvite} token={shown?.inviteId === selectedInvite.id ? shown.token : null}
        onRenewed={(r) => showInvite(r, `link-${r.invite.id}`)}
        onCancelled={() => pick({ kind: 'user', id: me.id }, true, `pr-${me.id}`)} />
    );
  } else if (selectedUser && selectedUser.id !== me.id) {
    panel = <OtherPanel key={selectedUser.id} u={selectedUser} users={userList} />;
  } else {
    panel = <SelfPanel me={me} users={userList} go={go} onSteppedDown={onSteppedDown} />;
  }

  const error = users.error ?? invites.error;
  return (
    <section aria-labelledby="sec-title">
      <SectionHead title="Users" titleRef={titleRef} notice={notice}
        intro="Select a user to change their role or how they sign in."
        action={<button type="button" className="btn ghost" id="add-btn" onClick={() => pick({ kind: 'add' })}>+ Add a user</button>} />
      <div className="pinner">
        <div className="pane plist">
          {error && <p className="err" role="alert">{error.message}</p>}
          <table aria-label="Users">
            <thead>
              <tr>
                <th scope="col">Name</th><th scope="col">Role</th><th scope="col">Password</th><th scope="col">Single sign-on</th>
                <th scope="col" title={`Last signed in: ${LAST_HINT}`}>Last signed in<span className="sr-only">, {LAST_HINT}</span></th>
                <th scope="col">Last used</th>
                <th scope="col">Status</th>
              </tr>
            </thead>
            <tbody>
              {userList.map((u) => {
                const selected = isSel('user', u.id) && sel.kind !== 'add';
                const last = lastSignedInText(u.lastSignedInAt, now());
                return (
                  <tr key={u.id} className={'row' + (selected ? ' sel' : '') + (u.isDisabled ? ' off' : '')} onClick={() => pick({ kind: 'user', id: u.id })}>
                    <NameCell id={u.id} name={u.displayName} selected={selected} sub={u.username}
                      extra={u.id === me.id ? <span className="tag you">You</span> : undefined} onPick={(k) => pick({ kind: 'user', id: u.id }, k)} />
                    <td>{u.isAdmin ? 'Administrator' : 'Member'}</td>
                    <td>{u.hasPassword ? 'Has one' : 'None'}</td>
                    <td className={ssoOn ? undefined : 'dim'}>{!ssoOn ? NA : u.hasOidc ? 'Connected' : 'Not connected'}</td>
                    <td className={u.lastSignedInAt ? undefined : 'dim'}>{last}</td>
                    <td className={u.lastUsedOn ? undefined : 'dim'}>{lastUsedText(u.lastUsedOn)}</td>
                    <td>{u.isDisabled ? <span className="tag off">Turned off</span> : 'Active'}</td>
                  </tr>
                );
              })}
              {inviteList.map((i: Invite) => {
                const selected = isSel('invite', i.id);
                return (
                  <tr key={i.id} className={'row' + (selected ? ' sel' : '')} onClick={() => pick({ kind: 'invite', id: i.id })}>
                    <NameCell id={i.id} name={i.displayName} selected={selected} sub="No username yet" onPick={(k) => pick({ kind: 'invite', id: i.id }, k)} />
                    <td>{i.isAdmin ? 'Administrator' : 'Member'}</td>
                    <td className="dim">{NA}</td>
                    <td className="dim">{NA}</td>
                    <td className="dim">Never</td>
                    <td className="dim">Never</td>
                    <td><span className={'tag ' + (i.isExpired || i.creatorLapsed ? 'off' : 'wait')}>{inviteStatusText(i)}</span></td>
                  </tr>
                );
              })}
            </tbody>
          </table>
          {(users.isPending || invites.isPending) && !error && <p className="emptynote" aria-busy="true">Loading</p>}
        </div>
        <aside className="pane ppanel" id="ppanel" ref={panelRef} aria-label={sel.kind === 'add' ? 'Add a user' : 'Selected user'}>{panel}</aside>
      </div>
    </section>
  );
}
