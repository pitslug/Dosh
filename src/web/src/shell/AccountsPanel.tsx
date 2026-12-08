import { useEffect, useId, useRef, useState, type MouseEvent, type KeyboardEvent, type ReactNode, type TouchEvent } from 'react';
import { Link } from 'react-router-dom';
import { ACCOUNT_GROUP_LABEL, attentionText, GROUP_ATTENTION_TEXT, L } from '../labels';
import { formatMoney } from '../money';
import { useAccounts, useVersion } from '../queries';
import { accountPath, allAccountsPath } from '../budgets/paths';
import { useBudgetId } from '../budgets/scope';
import { ContextMenu, type MenuEntry } from '../ui/ContextMenu';
import { groupAccounts, type PanelGroup } from './accountGroups';
import { FEED_STOPPED_MEMBER_TEXT, FEED_STOPPED_TEXT, GROUP_FEED_TEXT } from '../bankFeed/logic';
import type { Account } from '../api/types';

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

/** How long a touch must stay still on an account before its menu opens. */
export const LONG_PRESS_MS = 500;
const MOVED_PX = 10;
/** The browser's own contextmenu follows a long press within this long; it must not move or reopen the menu. */
const CONTEXT_AFTER_PRESS_MS = 1000;
/** Read, hidden, as part of every account link's description: how to reach the menu. */
export const ACCOUNT_MENU_HINT = 'Right-click, long-press or press Shift+F10 for Edit account';
interface OpenMenu { id: string; x: number; y: number; back: HTMLElement }

/**
 * The account menu (owner, 8 December 2026; replaces the edit pencil): a right-click anywhere on an account's row, a long
 * press on it (touch, 500 ms, still, one finger) or the Menu key or Shift+F10 on its link opens a menu with one item,
 * "Edit account...", which opens the account dialog (the focus first goes back to the link, so closing the dialog returns
 * there). A plain click or tap still opens the register. After a long press the finger's lift is stopped (`touchend` is
 * prevented), so the tap that would follow opens nothing, and the browser's own contextmenu that follows is ignored (or,
 * if it comes first, is the long press). The row's text is not selected nor the browser's callout shown on a touch screen
 * (CSS).
 */
function useAccountMenu(accounts: Account[], onEdit: (id: string) => void) {
  const [open, setOpen] = useState<OpenMenu | null>(null);
  const press = useRef<{ x: number; y: number; timer: number; fired: boolean } | null>(null);
  const firedAt = useRef(0);
  const linkOf = (row: HTMLElement) => row.querySelector<HTMLElement>('a') ?? row;
  const show = (id: string, back: HTMLElement, x: number, y: number) => setOpen({ id, x, y, back });
  const cancelPress = () => { if (press.current) window.clearTimeout(press.current.timer); press.current = null; };
  useEffect(() => cancelPress, []);
  /** A long press: the menu just below the row, once. */
  const fire = (id: string, row: HTMLElement, x: number) => {
    if (press.current) { window.clearTimeout(press.current.timer); press.current.fired = true; }
    firedAt.current = Date.now();
    show(id, linkOf(row), x, row.getBoundingClientRect().bottom);
  };
  const close = (refocus: boolean) => { const back = open?.back; setOpen(null); if (refocus && back?.isConnected) back.focus(); };
  const shown = open && accounts.find((a) => a.id === open.id);
  const items: MenuEntry<'edit'>[] = [{ go: 'edit', label: 'Edit account\u2026', key: 'E', off: '' }];

  /** The pointer and touch handlers, on the whole row (the balance too). */
  const rowProps = (a: Account) => ({
    onContextMenu: (e: MouseEvent<HTMLElement>) => {
      e.preventDefault();
      const row = e.currentTarget;
      // Touch: the browser's own contextmenu is the long press if it comes first, and is ignored if it comes after.
      if (press.current) { if (!press.current.fired) fire(a.id, row, press.current.x); return; }
      if (Date.now() - firedAt.current < CONTEXT_AFTER_PRESS_MS) return;
      show(a.id, linkOf(row), e.clientX, e.clientY);
    },
    onTouchStart: (e: TouchEvent<HTMLElement>) => {
      cancelPress();
      if (e.touches.length !== 1) return;
      const t = e.touches[0], row = e.currentTarget;
      if (!t) return;
      const state = { x: t.clientX, y: t.clientY, fired: false, timer: 0 };
      state.timer = window.setTimeout(() => fire(a.id, row, state.x), LONG_PRESS_MS);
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

  /** The link's: the keys, no dragging, and the menu announced. */
  const linkProps = (a: Account) => ({
    draggable: false,
    'aria-haspopup': 'menu' as const,
    onKeyDown: (e: KeyboardEvent<HTMLElement>) => {
      if (e.key === 'ContextMenu' || (e.key === 'F10' && e.shiftKey && !e.ctrlKey && !e.metaKey && !e.altKey)) {
        e.preventDefault();
        if (e.repeat) return;
        const r = e.currentTarget.getBoundingClientRect();
        show(a.id, e.currentTarget, r.left + 8, r.bottom);
      }
    },
  });

  const element = shown && open ? (
    <ContextMenu items={items} label={`Actions for ${shown.name}`} x={open.x} y={open.y}
      onAction={() => {
        const id = shown.id, back = open.back;
        setOpen(null);
        if (back.isConnected) back.focus();   // the dialog hands the focus back here when it closes
        onEdit(id);
      }} onRefused={() => undefined} onClose={close} />
  ) : null;
  return { rowProps, linkProps, element };
}

/**
 * The accounts side panel. `top` sits above the accounts: the budget menu, where the panel is beside the page. All accounts
 * (owner, 2 December 2026) is the first row under the heading, above the groups, with no figure; `allActive` while it is
 * open. It carries no dot (owner, 4 December 2026): each account that waits has its own.
 */
export function AccountsPanel({ activeId, allActive = false, top, onAdd, onEdit }: {
  activeId: string | undefined; allActive?: boolean; top?: ReactNode; onAdd: (() => void) | null; onEdit: (id: string) => void;
}) {
  const budgetId = useBudgetId();
  const { data: accounts } = useAccounts(budgetId);
  const { data: running } = useVersion();
  const [open, setOpen] = useState<Record<PanelGroup, boolean>>({ cash: true, credit: true, loan: true, tracking: true, closed: false });
  const uid = useId();
  const menu = useAccountMenu(accounts ?? [], onEdit);
  const hintId = `${uid}-menu`;

  return (
    <div className="acct-list">
      {menu.element}
      <Described id={hintId} text={ACCOUNT_MENU_HINT} />
      {top}
      <div className="acct-scroll">
      <h2>{L.accounts}</h2>
      <div className={'acct all' + (allActive ? ' on' : '')}>
        <Link to={allAccountsPath(budgetId)} aria-current={allActive ? 'page' : undefined}>
          <span className="nm">{L.allAccounts}</span>
        </Link>
      </div>
      {groupAccounts(accounts ?? []).map(({ group, accounts: list, totalCents }) => {
        const groupWaits = !open[group] && list.some((a) => a.attentionCount > 0);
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
              const waits = a.attentionCount > 0;
              const stops = a.bankFeedStopped;
              return (
                <div key={a.id} className={'acct' + (a.id === activeId ? ' on' : '')} {...menu.rowProps(a)}>
                  <Link to={accountPath(a.budgetId, a.id)} aria-current={a.id === activeId ? 'page' : undefined} aria-describedby={ids([stops && feedNote, waits && note, hintId])}
                    {...menu.linkProps(a)}>
                    {(waits || stops) && <AttentionDot label={dotTitle([stops && stoppedText(a), waits && attentionText(a.attentionCount)])} stop={stops} />}
                    <span className="nm">{a.name}</span>
                  </Link>
                  {stops && <Described id={feedNote} text={stoppedText(a)} />}
                  {waits && <Described id={note} text={attentionText(a.attentionCount)} />}
                  <b className={neg(a.balanceCents)}>{formatMoney(a.balanceCents)}</b>
                </div>
              );
            })}
          </div>
        );
      })}
      <button type="button" className="btn ghost addacct" disabled={!onAdd} onClick={() => onAdd?.()}>+ Add account</button>
      {running && <p className="version">{L.version(running.version)}</p>}
      </div>
    </div>
  );
}
