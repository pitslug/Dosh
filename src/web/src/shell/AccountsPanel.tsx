import { useEffect, useId, useRef, useState, type MouseEvent, type Ref, type KeyboardEvent, type ReactNode, type TouchEvent } from 'react';
import { api, errorText } from '../api';
import { useToast } from '../ui/Toast';
import { InstallingScreen } from './InstallingScreen';
import { VersionCheck } from './VersionCheck';
import { settleAfterLoad, startInstalling, useUpdateInstall } from './updateInstall';
import { Link } from 'react-router-dom';
import { ACCOUNT_GROUP_LABEL, attentionText, GROUP_ATTENTION_TEXT, L } from '../labels';
import { formatMoney } from '../money';
import { useAccounts, useAuthConfig, useVersion } from '../queries';
import { accountPath, allAccountsPath } from '../budgets/paths';
import { useBudgetId } from '../budgets/scope';
import { useMayEdit } from '../budgets/access';
import { PencilIcon } from '../ui/icons';
import { groupAccounts, type PanelGroup } from './accountGroups';
import { FEED_STOPPED_MEMBER_TEXT, FEED_STOPPED_TEXT, GROUP_FEED_TEXT } from '../bankFeed/logic';
import type { Account, VersionView } from '../api/types';

const neg = (c: number) => (c < 0 ? 'neg' : undefined);

/**
 * A small dot saying something here waits for the person. It shows its words as a tooltip and is not read itself: the
 * same words reach screen readers as the description of the link or heading it sits in (`Described`), so that
 * control's name stays just the account's or group's name.
 */
const AttentionDot = ({ label, stop }: { label: string; stop: boolean }) => <span className={stop ? 'att stop' : 'att'} aria-hidden="true" title={label} />;
/** The words a dot stands for, read as a description through `aria-describedby`, outside the control's name. */
const Described = ({ id, text }: { id: string; text: string }) => <span id={id} className="sr-only">{text}</span>;

/**
 * A stopped bank feed (docs/SPEC.md 4.18) turns the same dot red, in the same place (owner, 7 December 2026): red wins
 * over teal, and both descriptions are kept. An admin's account list carries the feed view, a member's only the flag, so a
 * member is told an admin can fix it.
 */
const stoppedText = (a: Account) => (a.bankFeed ? FEED_STOPPED_TEXT : FEED_STOPPED_MEMBER_TEXT);
/** The dot's words: what each kept description says, in the order they are read. */
const dotTitle = (parts: (string | false)[]) =>
  parts.filter((p): p is string => !!p).reduce((all, p) => (all ? `${all}${all.endsWith('.') ? ' ' : '. '}${p}` : p), '');
const ids = (parts: (string | false)[]) => parts.filter((p): p is string => !!p).join(' ') || undefined;

/** How long a touch must stay still on an account before its dialog opens. */
export const LONG_PRESS_MS = 500;
const MOVED_PX = 10;
/** The browser's own contextmenu follows a long press within this long; it must not open the dialog again. */
const CONTEXT_AFTER_PRESS_MS = 1000;
/** How long after the Menu key comes up a browser's own contextmenu is still kept away. */
const KEY_UP_GRACE_MS = 150;
/** Read, hidden, as part of every account link's description: how to reach the edit dialog. */
export const ACCOUNT_EDIT_HINT = 'Right-click, long-press or press Shift+F10 to edit the account';

/**
 * Editing an account from its row (owner, 8 December 2026; no menu): a right-click anywhere on the row, a long press on it
 * (touch, 500 ms, still, one finger) or the Menu key or Shift+F10 on its link opens the account dialog at once, and so does
 * the pencil that stands in the dot's place while the row is pointed at (a real button, out of the tab order: the keys
 * above are the keyboard's way). A plain click or tap still opens the register. The focus is on the link when the dialog is
 * asked for, so the dialog gives it back there. After a long press the finger's lift is stopped (`touchend` is prevented),
 * so the tap that would follow opens nothing, and the browser's own contextmenu that follows is ignored (or, if it comes
 * first, is the long press). The row's text is not selected nor the browser's callout shown on a touch screen (CSS).
 * Someone who may not change the budget (`mayEdit` false, SPEC 4.39) gets none of it: the browser's own menu and keys are left alone.
 */
function useAccountEdit(onEdit: (id: string) => void, mayEdit: boolean) {
  const press = useRef<{ x: number; y: number; timer: number; fired: boolean } | null>(null);
  const firedAt = useRef(0);
  /**
   * The Menu key (or Shift+F10) is down, or came up a moment ago: the browser raises its own contextmenu with the key (on key down
   * or just after key up, by system), over whatever has the focus by then (the dialog's Name box). It is kept away for as long as the key
   * is held and for `KEY_UP_GRACE_MS` after, never longer, so a later real right-click is untouched.
   */
  const menuKey = useRef<{ held: Set<string>; upAt: number }>({ held: new Set(), upAt: 0 });
  const linkOf = (row: HTMLElement) => row.querySelector<HTMLElement>('a');
  const cancelPress = () => { if (press.current) window.clearTimeout(press.current.timer); press.current = null; };
  useEffect(() => cancelPress, []);
  useEffect(() => {
    const swallow = (e: Event) => { const k = menuKey.current; if (k.held.size > 0 || Date.now() - k.upAt < KEY_UP_GRACE_MS) e.preventDefault(); };
    // The held keys are tracked by `code` (a platform may report another `key` on the way up). A key up that is a tracked key leaves the
    // others; one that is not (reported under a code nothing tracked) is taken to be the release, so nothing can stay swallowed.
    const up = (e: globalThis.KeyboardEvent) => {
      const k = menuKey.current;
      if (k.held.size === 0) return;
      if (!k.held.delete(e.code || e.key)) k.held.clear();
      if (k.held.size === 0) k.upAt = Date.now();
    };
    // The window loses the focus with the key down: its key up will not come, so nothing stays swallowed.
    const lost = () => { menuKey.current.held.clear(); };
    document.addEventListener('contextmenu', swallow, true);
    document.addEventListener('keyup', up, true);
    window.addEventListener('blur', lost);
    return () => { document.removeEventListener('contextmenu', swallow, true); document.removeEventListener('keyup', up, true); window.removeEventListener('blur', lost); };
  }, []);
  const edit = (id: string, row: HTMLElement | null) => {
    linkOf(row ?? document.body)?.focus();   // the dialog hands the focus back here when it closes
    onEdit(id);
  };
  const fire = (id: string, row: HTMLElement) => {
    if (press.current) { window.clearTimeout(press.current.timer); press.current.fired = true; }
    firedAt.current = Date.now();
    edit(id, row);
  };

  /** The pointer and touch handlers, on the whole row (the balance too). */
  const rowProps = (a: Account) => (!mayEdit ? {} : {
    onContextMenu: (e: MouseEvent<HTMLElement>) => {
      e.preventDefault();
      const row = e.currentTarget;
      // Touch: the browser's own contextmenu is the long press if it comes first, and is ignored if it comes after.
      if (press.current) { if (!press.current.fired) fire(a.id, row); return; }
      if (Date.now() - firedAt.current < CONTEXT_AFTER_PRESS_MS) return;
      edit(a.id, row);
    },
    onTouchStart: (e: TouchEvent<HTMLElement>) => {
      cancelPress();
      if (e.touches.length !== 1) return;
      const t = e.touches[0], row = e.currentTarget;
      if (!t) return;
      const state = { x: t.clientX, y: t.clientY, fired: false, timer: 0 };
      state.timer = window.setTimeout(() => fire(a.id, row), LONG_PRESS_MS);
      press.current = state;
    },
    onTouchMove: (e: TouchEvent<HTMLElement>) => {
      const p = press.current, t = e.touches[0];
      if (e.touches.length > 1) { cancelPress(); return; }
      if (p && !p.fired && t && Math.hypot(t.clientX - p.x, t.clientY - p.y) > MOVED_PX) cancelPress();
    },
    onTouchEnd: (e: TouchEvent<HTMLElement>) => {
      const fired = press.current?.fired;
      cancelPress();
      if (fired) e.preventDefault();   // no click, no mouse events after a long press: nothing opens twice
    },
    onTouchCancel: cancelPress,
  });

  /** The link's: the keys, no dragging, and the dialog announced. */
  const linkProps = (a: Account) => (!mayEdit ? { draggable: false } : {
    draggable: false,
    'aria-haspopup': 'dialog' as const,
    onKeyDown: (e: KeyboardEvent<HTMLElement>) => {
      if (e.key === 'ContextMenu' || (e.key === 'F10' && e.shiftKey && !e.ctrlKey && !e.metaKey && !e.altKey)) {
        e.preventDefault();
        menuKey.current.held.add(e.code || e.key);
        if (e.repeat) return;
        onEdit(a.id);
      }
    },
  });

  return { rowProps, linkProps, edit };
}

/**
 * Where a problem or an idea is reported (SPEC 4.16): the project's page that offers its two forms, which fill in the version
 * from the address. The version is all it says: nothing about the person, the budget or the page.
 */
const reportUrl = (version: string) => `https://github.com/pitslug/Dosh/issues/new/choose?version=${encodeURIComponent(version)}`;

/**
 * The accounts side panel. `top` sits above the accounts: the budget menu, where the panel is beside the page. All accounts
 * (owner, 2 December 2026) is the first row under the heading, above the groups, with no figure; `allActive` while it is
 * open. It carries no dot (owner, 4 December 2026): each account that waits has its own. For someone who may not change the
 * budget the teal dot, a job to do, is left out with every control that edits; a stopped feed's red one stays (SPEC 4.39).
 */
export function AccountsPanel({ activeId, allActive = false, top, onAdd, onEdit }: {
  activeId: string | undefined; allActive?: boolean; top?: ReactNode; onAdd: (() => void) | null; onEdit: (id: string) => void;
}) {
  const budgetId = useBudgetId();
  const { data: accounts } = useAccounts(budgetId);
  const { data: running } = useVersion();
  const { data: config } = useAuthConfig();
  const [open, setOpen] = useState<Record<PanelGroup, boolean>>({ cash: true, credit: true, loan: true, tracking: true, closed: false });
  const uid = useId();
  const mayEdit = useMayEdit();
  const menu = useAccountEdit(onEdit, mayEdit);
  const hintId = `${uid}-menu`;

  return (
    <div className={mayEdit ? 'acct-list' : 'acct-list viewing'}>
      {mayEdit && <Described id={hintId} text={ACCOUNT_EDIT_HINT} />}
      {top}
      <div className="acct-scroll">
      <h2>{L.accounts}</h2>
      <div className={'acct all' + (allActive ? ' on' : '')}>
        <Link to={allAccountsPath(budgetId)} aria-current={allActive ? 'page' : undefined}>
          <span className="nm">{L.allAccounts}</span>
        </Link>
      </div>
      {groupAccounts(accounts ?? []).map(({ group, accounts: list, totalCents }) => {
        const groupWaits = mayEdit && !open[group] && list.some((a) => a.attentionCount > 0);
        const groupStops = !open[group] && list.some((a) => a.bankFeedStopped);
        const groupNote = `${uid}-g-${group}`;
        const groupFeedNote = `${uid}-gf-${group}`;
        return (
          <div key={group}>
            <button type="button" className="grp" aria-expanded={open[group]} aria-describedby={ids([groupStops && groupFeedNote, groupWaits && groupNote])}
              onClick={() => setOpen({ ...open, [group]: !open[group] })}>
              <span>
                {open[group] ? '▾' : '▸'} {ACCOUNT_GROUP_LABEL[group]}
                {(groupWaits || groupStops) && <AttentionDot label={dotTitle([groupStops && GROUP_FEED_TEXT, groupWaits && GROUP_ATTENTION_TEXT])} stop={groupStops} />}
              </span>
              {group !== 'closed' && <b className={neg(totalCents)}>{formatMoney(totalCents)}</b>}
            </button>
            {groupWaits && <Described id={groupNote} text={GROUP_ATTENTION_TEXT} />}
            {groupStops && <Described id={groupFeedNote} text={GROUP_FEED_TEXT} />}
            {open[group] && list.map((a) => {
              const note = `${uid}-a-${a.id}`;
              const feedNote = `${uid}-af-${a.id}`;
              const waits = mayEdit && a.attentionCount > 0;
              const stops = a.bankFeedStopped;
              // The dot's words: its tooltip, and the pencil's while the pencil stands in its place.
              const dotWords = waits || stops ? dotTitle([stops && stoppedText(a), waits && attentionText(a.attentionCount)]) : undefined;
              return (
                <div key={a.id} className={'acct' + (a.id === activeId ? ' on' : '')} {...menu.rowProps(a)}>
                  <Link to={accountPath(a.budgetId, a.id)} aria-current={a.id === activeId ? 'page' : undefined} aria-describedby={ids([stops && feedNote, waits && note, mayEdit && hintId])}
                    {...menu.linkProps(a)}>
                    {(waits || stops) && <AttentionDot label={dotWords ?? ''} stop={stops} />}
                    <span className="nm">{a.name}</span>
                  </Link>
                  {stops && <Described id={feedNote} text={stoppedText(a)} />}
                  {waits && <Described id={note} text={attentionText(a.attentionCount)} />}
                  {mayEdit && <button type="button" className="pen" tabIndex={-1} aria-label={`Edit ${a.name}`} title={dotWords} onClick={(e) => menu.edit(a.id, e.currentTarget.parentElement)}><PencilIcon /></button>}
                  <b className={neg(a.balanceCents)}>{formatMoney(a.balanceCents)}</b>
                </div>
              );
            })}
          </div>
        );
      })}
      {mayEdit && <button type="button" className="btn ghost addacct" disabled={!onAdd} onClick={() => onAdd?.()}>+ Add account</button>}
      </div>
      <div className="acct-foot">
        {running && <UpdateBox view={running} appName={config?.appName} />}
        {running && <p className="version">{L.version(running.version)}{running.canCheck && <VersionCheck />}</p>}
        {running && <p className="version"><a href={reportUrl(running.version)} target="_blank" rel="noreferrer">{L.report}</a></p>}
      </div>
    </div>
  );
}

/**
 * The update box above the version, pinned at the panel's foot (docs/SPEC.md 4.36, owner 18 December 2026): while the read
 * names a newer version, "New version available: X", What's new (its release page, in a new tab, when the read gives one),
 * and Install only when the server says this person may install now (`canInstall`: the Windows app, an update ready, an
 * administrator). No instructions, and no button on a server. Install asks the server once (a press while it is on its way does
 * nothing) and opens the installing screen; a refusal says the server's words. When the last install came back on the old
 * version the box says "X did not install" in amber, with Try again. Once the read has answered after a load, an install the
 * page before the reload asked for is settled: "{app} is now X" when it is running, otherwise did not install.
 */
function UpdateBox({ view, appName }: { view: VersionView; appName: string | undefined }) {
  const { installing, failed } = useUpdateInstall();
  const toast = useToast();
  const [sending, setSending] = useState(false);
  const sendingRef = useRef(false);
  const tryAgain = useRef<HTMLButtonElement>(null);
  const boxRef = useRef<HTMLDivElement>(null);
  // The installing screen held the focus; when it closes on did not install, the focus goes to Try again (or the box).
  const wasInstalling = useRef(installing !== null);
  useEffect(() => {
    const was = wasInstalling.current;
    wasInstalling.current = installing !== null;
    if (was && installing === null && failed !== null) (tryAgain.current ?? boxRef.current)?.focus();
  }, [installing, failed]);

  useEffect(() => {
    if (!appName) return;
    const settled = settleAfterLoad(view.version);
    if (settled !== null && typeof settled === 'object') toast(L.nowVersion(appName, settled.updated));
  }, [appName, view.version, toast]);

  // Every fact the screen judges on comes from Install's answer: `from`, the server's own version, and `version`, the
  // tray's; never the cached read's `version` or `latest`.
  const install = () => {
    if (sendingRef.current) return;
    sendingRef.current = true;
    setSending(true);
    api.installUpdate().then(
      (answer) => { startInstalling(answer.from, answer.version); },
      (e: unknown) => { toast(errorText(e)); },
    ).finally(() => { sendingRef.current = false; setSending(false); });
  };
  const button = (label: string, ref?: Ref<HTMLButtonElement>) => (
    <div className="ub-acts">
      <button type="button" className="btn" ref={ref} aria-disabled={sending || undefined} onClick={install}>{label}</button>
    </div>
  );

  const screen = installing !== null && appName ? <InstallingScreen from={installing.from} target={installing.to} appName={appName} /> : null;
  // Amber only while Try again can act: once the read offers no Install, the plain box (or nothing) instead.
  if (failed !== null && view.canInstall) {
    return (
      <>
        <div className="update-box warn" role="status">
          <p className="ub-head">{L.didNotInstall(failed)}</p>
          {button(L.tryAgain, tryAgain)}
        </div>
        {screen}
      </>
    );
  }
  if (view.latest === null) return screen;
  return (
    <>
      <div className="update-box" role="status" tabIndex={-1} ref={boxRef}>
        <p className="ub-head">{L.newVersion}<b>{view.latest}</b></p>
        {view.releaseUrl !== null && <p><a href={view.releaseUrl} target="_blank" rel="noreferrer">{L.whatsNew}</a></p>}
        {view.installKind === 'windows' && view.canInstall && button(L.install)}
      </div>
      {screen}
    </>
  );
}
