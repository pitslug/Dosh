import { useEffect, useState } from 'react';
import { Outlet, useMatch, useParams } from 'react-router-dom';
import { ALL_ACCOUNTS_SEGMENT, dropUnscopedViewKeys, rememberBudget } from '../budgets/paths';
import { BudgetScope } from '../budgets/scope';
import { useBudgets } from '../queries';
import { NARROW_QUERY, PHONE_QUERY, useMediaQuery } from '../ui/useMediaQuery';
import { AccountDialog, type DialogTarget } from './AccountDialog';
import { AccountsPanel } from './AccountsPanel';
import { BudgetMenu } from './BudgetMenu';
import { BudgetWindows } from '../windows/BudgetWindows';

/**
 * The pages of one budget, `/b/{budgetId}/...` (SPEC 4.10): the accounts side panel from the top with the page
 * beside it (brief 9, "side panel from the top"), and the budget menu at the top of the panel. The budget's
 * Categories, Income and Payees windows open over whichever of its pages is open. The budget in the
 * address is what the pages read; it is remembered as the last-opened budget. Keyed by budget, so nothing on screen
 * (a dialog, a selection, a typed figure) survives a switch to another budget.
 */
export function BudgetFrame() {
  const { budgetId = '' } = useParams();
  return <OneBudget key={budgetId} budgetId={budgetId} />;
}

function OneBudget({ budgetId }: { budgetId: string }) {
  const onBudget = useMatch('/b/:budgetId/budget') !== null;
  const accountMatch = useMatch('/b/:budgetId/accounts/:accountId');
  const onAll = useMatch(`/b/:budgetId/accounts/${ALL_ACCOUNTS_SEGMENT}`) !== null;
  const { data: budgets } = useBudgets();
  // The budget named in the budget menu: a new account goes to it.
  const shown = budgets?.find((b) => b.id === budgetId);
  const [dialog, setDialog] = useState<DialogTarget | null>(null);
  // Where the side panel is not beside the page, the budget menu moves to the top of the page: the stylesheet hides
  // the panel on the budget page at 1100 px and below, and puts it under the page on a phone.
  const menuInPage = useMediaQuery(onBudget ? NARROW_QUERY : PHONE_QUERY);

  useEffect(() => { rememberBudget(budgetId); dropUnscopedViewKeys(); }, [budgetId]);

  return (
    <BudgetScope.Provider value={budgetId}>
      {/* The Categories, Income and Payees windows open over any page of the budget (owner, 2 December 2026). */}
      <BudgetWindows budget={shown}>
      <main className={'shell side top' + (onBudget ? ' budget' : '')}>
        <aside className="pane accounts" aria-label="Accounts">
          <AccountsPanel activeId={onAll ? undefined : accountMatch?.params.accountId} allActive={onAll} top={menuInPage ? null : <BudgetMenu />}
            onAdd={shown ? () => setDialog({ mode: 'add', budgetId: shown.id }) : null} onEdit={(id) => setDialog({ mode: 'edit', id })} />
        </aside>
        {/* Exactly one budget menu on every page of the budget, whatever state the page is in. */}
        {menuInPage && <div className="budgetbar"><BudgetMenu /></div>}
        <Outlet />
      </main>
      {dialog && <AccountDialog target={dialog} onClose={() => setDialog(null)} />}
      </BudgetWindows>
    </BudgetScope.Provider>
  );
}
