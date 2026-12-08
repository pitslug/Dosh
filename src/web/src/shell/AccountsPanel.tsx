import { useId, useState, type ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { ACCOUNT_GROUP_LABEL, attentionText, GROUP_ATTENTION_TEXT, L } from '../labels';
import { formatMoney } from '../money';
import { useAccounts, useVersion } from '../queries';
import { accountPath, allAccountsPath } from '../budgets/paths';
import { useBudgetId } from '../budgets/scope';
import { PencilIcon } from '../ui/icons';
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

  return (
    <div className="acct-list">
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
                  <Link to={accountPath(a.budgetId, a.id)} aria-current={a.id === activeId ? 'page' : undefined} aria-describedby={ids([stops && feedNote, waits && note])}>
                    {(waits || stops) && <AttentionDot label={dotTitle([stops && stoppedText(a), waits && attentionText(a.attentionCount)])} stop={stops} />}
                    <span className="nm">{a.name}</span>
                  </Link>
                  {stops && <Described id={feedNote} text={stoppedText(a)} />}
                  {waits && <Described id={note} text={attentionText(a.attentionCount)} />}
                  <button type="button" className="pen" aria-label={`Edit ${a.name}`} onClick={() => onEdit(a.id)}><PencilIcon /></button>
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
