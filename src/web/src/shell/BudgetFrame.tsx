import { useEffect, useState } from 'react';
import { Outlet, useMatch, useParams } from 'react-router-dom';
import { dropUnscopedViewKeys, rememberBudget } from '../budgets/paths';
import { BudgetScope } from '../budgets/scope';
import { useBudgets } from '../queries';
import { AccountDialog, type DialogTarget } from './AccountDialog';
import { AccountsPanel } from './AccountsPanel';

/**
 * The pages of one budget, `/b/{budgetId}/...` (SPEC 4.10): the accounts side panel from the top with the page
 * beside it (brief 9, "side panel from the top"). The budget in the address is what the pages read; it is remembered
 * as the last-opened budget. Keyed by budget, so nothing on screen (a dialog, a selection, a typed figure) survives
 * a switch to another budget.
 */
export function BudgetFrame() {
  const { budgetId = '' } = useParams();
  return <OneBudget key={budgetId} budgetId={budgetId} />;
}

function OneBudget({ budgetId }: { budgetId: string }) {
  const onBudget = useMatch('/b/:budgetId/budget') !== null;
  const accountMatch = useMatch('/b/:budgetId/accounts/:accountId');
  const { data: budgets } = useBudgets();
  // The budget named in the navigation bar: a new account goes to it.
  const shown = budgets?.find((b) => b.id === budgetId);
  const [dialog, setDialog] = useState<DialogTarget | null>(null);

  useEffect(() => { rememberBudget(budgetId); dropUnscopedViewKeys(); }, [budgetId]);

  return (
    <BudgetScope.Provider value={budgetId}>
      <main className={'shell side top' + (onBudget ? ' budget' : '')}>
        <aside className="pane accounts" aria-label="Accounts">
          <AccountsPanel activeId={accountMatch?.params.accountId}
            onAdd={shown ? () => setDialog({ mode: 'add', budgetId: shown.id }) : null} onEdit={(id) => setDialog({ mode: 'edit', id })} />
        </aside>
        <Outlet />
      </main>
      {dialog && <AccountDialog target={dialog} onClose={() => setDialog(null)} />}
    </BudgetScope.Provider>
  );
}
