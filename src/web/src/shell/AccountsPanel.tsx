import { useId, useRef, useState, type MouseEvent, type KeyboardEvent, type ReactNode, type TouchEvent } from 'react';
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
interface OpenMenu { id: string; x: number; y: number; back: HTMLElement }

/**
 * The account menu (owner, 8 December 2026; replaces the edit pencil): a right-click, a long press (touch, 500 ms, still)
 * or the Menu key or Shift+F10 on an account's link opens a menu with one item, "Edit account...", which opens the account
 * dialog. A plain click or tap still opens the register. After a long press the finger's lift is stopped (`touchend`
 * is prevented), so the tap that would follow opens nothing, and the row's text is not selected nor the browser's own callout
 * shown (CSS).
 */
function useAccountMenu(accounts: Account[], onEdit: (id: string) => void) {
  const [open, setOpen] = useState<OpenMenu | null>(null);
  const press = useRef<{ x: number; y: number; timer: number; fired: boolean } | null>(null);
  const show = (id: string, back: HTMLElement, x: number, y: number) => setOpen({ id, x, y, back });
  const cancelPress = () => { if (press.current) window.clearTimeout(press.current.timer); press.current = null; };
  const close = (refocus: boolean) => { const back = open?.back; setOpen(null); if (refocus && back?.isConnected) back.focus(); };
  const shown = open && accounts.find((a) => a.id === open.id);
  const items: MenuEntry<'edit'>[] = [{ go: 'edit', label: 'Edit account…', key: 'E', off: '' }];

  const linkProps = (a: Account) => ({
    onContextMenu: (e: MouseEvent<HTMLElement>) => {
      e.preventDefault();
      show(a.id, e.currentTarget, e.clientX, e.clientY);
    },
    onKeyDown: (e: KeyboardEvent<HTMLElement>) => {
      if (e.key === 'ContextMenu' || (e.key === 'F10' && e.shiftKey && !e.ctrlKey && !e.metaKey && !e.altKey)) {
        e.preventDefault();
        if (e.repeat) return;
        const r = e.currentTarget.getBoundingClientRect();
        show(a.id, e.currentTarget, r.left + 8, r.bottom);
      }
    },
    onTouchStart: (e: TouchEvent<HTMLElement>) => {
      cancelPress();
      if (e.touches.length !== 1) return;
      const t = e.touches[0], el = e.currentTarget;
      if (!t) return;
      const state = { x: t.clientX, y: t.clientY, fired: false, timer: 0 };
      state.timer = window.setTimeout(() => { state.fired = true; show(a.id, el, state.x, el.getBoundingClientRect().bottom); }, LONG_PRESS_MS);   // just below the row, so the finger and the menu leave it showing
      press.current = state;
    },
    onTouchMove: (e: TouchEvent<HTMLElement>) => {
      const p = press.current, t = e.touches[0];
      if (p && !p.fired && t && Math.hypot(t.clientX - p.x, t.clientY - p.y) > MOVED_PX) cancelPress();
    },
    onTouchEnd: (e: TouchEvent<HTMLElement>) => {
      const fired = press.current?.fired;
      cancelPress();
      if (fired) e.preventDefault();   // no click, no mouse events after a long press: nothing opens twice
    },
    onTouchCancel: cancelPress,
  });

  const element = shown && open ? (
    <ContextMenu items={items} label={`Actions for ${shown.name}`} x={open.x} y={open.y}
      onAction={() => { const id = shown.id; setOpen(null); onEdit(id); }} onRefused={() => undefined} onClose={close} />
  ) : null;
  return { linkProps, element };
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

  return (
    <div className="acct-list">
      {menu.element}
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
                <div key={a.id} className={'acct' + (a.id === activeId ? ' on' : '')}>
                  <Link to={accountPath(a.budgetId, a.id)} aria-current={a.id === activeId ? 'page' : undefined} aria-describedby={ids([stops && feedNote, waits && note])}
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
