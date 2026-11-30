import { useState, type ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { ACCOUNT_GROUP_LABEL, attentionText, GROUP_ATTENTION_TEXT, L } from '../labels';
import { formatMoney } from '../money';
import { useAccounts } from '../queries';
import { accountPath } from '../budgets/paths';
import { useBudgetId } from '../budgets/scope';
import { PencilIcon } from '../ui/icons';
import { groupAccounts, type PanelGroup } from './accountGroups';

const neg = (c: number) => (c < 0 ? 'neg' : undefined);

/** A small dot saying something here waits for the person; its words reach screen readers and show as a tooltip. */
const AttentionDot = ({ label }: { label: string }) => <span className="att" role="img" aria-label={label} title={label} />;

/** The accounts side panel. `top` sits above the accounts: the budget menu, where the panel is beside the page. */
export function AccountsPanel({ activeId, top, onAdd, onEdit }: {
  activeId: string | undefined; top?: ReactNode; onAdd: (() => void) | null; onEdit: (id: string) => void;
}) {
  const { data: accounts } = useAccounts(useBudgetId());
  const [open, setOpen] = useState<Record<PanelGroup, boolean>>({ cash: true, credit: true, loan: true, tracking: true, closed: false });

  return (
    <div className="acct-list">
      {top}
      <h2>{L.accounts}</h2>
      {groupAccounts(accounts ?? []).map(({ group, accounts: list, totalCents }) => (
        <div key={group}>
          <button type="button" className="grp" aria-expanded={open[group]} onClick={() => setOpen({ ...open, [group]: !open[group] })}>
            <span>
              {open[group] ? '▾' : '▸'} {ACCOUNT_GROUP_LABEL[group]}
              {!open[group] && list.some((a) => a.attentionCount > 0) && <AttentionDot label={GROUP_ATTENTION_TEXT} />}
            </span>
            {group !== 'closed' && <b className={neg(totalCents)}>{formatMoney(totalCents)}</b>}
          </button>
          {open[group] && list.map((a) => (
            <div key={a.id} className={'acct' + (a.id === activeId ? ' on' : '')}>
              <Link to={accountPath(a.budgetId, a.id)} aria-current={a.id === activeId ? 'page' : undefined}>
                <span className="nm">{a.name}</span>
                {a.attentionCount > 0 && <AttentionDot label={attentionText(a.attentionCount)} />}
              </Link>
              <button type="button" className="pen" aria-label={`Edit ${a.name}`} onClick={() => onEdit(a.id)}><PencilIcon /></button>
              <b className={neg(a.balanceCents)}>{formatMoney(a.balanceCents)}</b>
            </div>
          ))}
        </div>
      ))}
      <button type="button" className="btn ghost addacct" disabled={!onAdd} onClick={() => onAdd?.()}>+ Add account</button>
    </div>
  );
}
