import { useId, useState, type ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { ACCOUNT_GROUP_LABEL, attentionText, GROUP_ATTENTION_TEXT, L } from '../labels';
import { formatMoney } from '../money';
import { useAccounts } from '../queries';
import { accountPath, allAccountsPath } from '../budgets/paths';
import { useBudgetId } from '../budgets/scope';
import { PencilIcon } from '../ui/icons';
import { groupAccounts, type PanelGroup } from './accountGroups';

const neg = (c: number) => (c < 0 ? 'neg' : undefined);

/**
 * A small dot saying something here waits for the person. It shows its words as a tooltip and is not read itself: the
 * same words reach screen readers as the description of the link or heading it sits in (`Described`), so that
 * control's name stays just the account's or group's name.
 */
const AttentionDot = ({ label }: { label: string }) => <span className="att" aria-hidden="true" title={label} />;
/** The words a dot stands for, read as a description through `aria-describedby`, outside the control's name. */
const Described = ({ id, text }: { id: string; text: string }) => <span id={id} className="sr-only">{text}</span>;

/**
 * The accounts side panel. `top` sits above the accounts: the budget menu, where the panel is beside the page. All accounts
 * (owner, 2 December 2026) is the first row under the heading, above the groups, with no figure; `allActive` while it is
 * open. Its dot says something waits in an open account, with no number: the client adds up no counts.
 */
export function AccountsPanel({ activeId, allActive = false, top, onAdd, onEdit }: {
  activeId: string | undefined; allActive?: boolean; top?: ReactNode; onAdd: (() => void) | null; onEdit: (id: string) => void;
}) {
  const budgetId = useBudgetId();
  const { data: accounts } = useAccounts(budgetId);
  const [open, setOpen] = useState<Record<PanelGroup, boolean>>({ cash: true, credit: true, loan: true, tracking: true, closed: false });
  const uid = useId();

  return (
    <div className="acct-list">
      {top}
      <h2>{L.accounts}</h2>
      {(() => {
        const waits = (accounts ?? []).some((a) => !a.isClosed && a.attentionCount > 0);
        const note = `${uid}-a-all`;
        return (
          <div className={'acct all' + (allActive ? ' on' : '')}>
            <Link to={allAccountsPath(budgetId)} aria-current={allActive ? 'page' : undefined} aria-describedby={waits ? note : undefined}>
              {waits && <AttentionDot label={GROUP_ATTENTION_TEXT} />}
              <span className="nm">{L.allAccounts}</span>
            </Link>
            {waits && <Described id={note} text={GROUP_ATTENTION_TEXT} />}
          </div>
        );
      })()}
      {groupAccounts(accounts ?? []).map(({ group, accounts: list, totalCents }) => {
        const groupWaits = !open[group] && list.some((a) => a.attentionCount > 0);
        const groupNote = `${uid}-g-${group}`;
        return (
          <div key={group}>
            <button type="button" className="grp" aria-expanded={open[group]} aria-describedby={groupWaits ? groupNote : undefined}
              onClick={() => setOpen({ ...open, [group]: !open[group] })}>
              <span>
                {open[group] ? '▾' : '▸'} {ACCOUNT_GROUP_LABEL[group]}
                {groupWaits && <AttentionDot label={GROUP_ATTENTION_TEXT} />}
              </span>
              {group !== 'closed' && <b className={neg(totalCents)}>{formatMoney(totalCents)}</b>}
            </button>
            {groupWaits && <Described id={groupNote} text={GROUP_ATTENTION_TEXT} />}
            {open[group] && list.map((a) => {
              const note = `${uid}-a-${a.id}`;
              const waits = a.attentionCount > 0;
              return (
                <div key={a.id} className={'acct' + (a.id === activeId ? ' on' : '')}>
                  <Link to={accountPath(a.budgetId, a.id)} aria-current={a.id === activeId ? 'page' : undefined} aria-describedby={waits ? note : undefined}>
                    {waits && <AttentionDot label={attentionText(a.attentionCount)} />}
                    <span className="nm">{a.name}</span>
                  </Link>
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
    </div>
  );
}
