import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { focusHome } from './focusHome';
import { Outlet, useLocation, useMatch, useNavigate, useParams } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { ALL_ACCOUNTS_SEGMENT, dropUnscopedViewKeys, rememberBudget } from '../budgets/paths';
import { BudgetScope } from '../budgets/scope';
import { canEditIn, CanEditScope, useCanEdit } from '../budgets/access';
import { budgetsQuery, keys, refreshAfterWrite, useAccounts, useBudgets, useMe } from '../queries';
import { dropKeptForms, keptForm } from '../bankFeed/keptForm';
import { errorWords, readFeedReturn, takesBankFeed, withoutFeedReturn } from '../bankFeed/logic';
import { useToast } from '../ui/Toast';
import type { FeedReturn } from './BankFeedBox';
import { PHONE_QUERY, useMediaQuery } from '../ui/useMediaQuery';
import { AccountDialog, type DialogTarget } from './AccountDialog';
import { AddAccount, EditAccount } from './editAccount';
import { AccountsPanel } from './AccountsPanel';
import { PanelGrip } from './PanelGrip';
import { accountsCapBudget, accountsCapPlain, panelStyle } from './panelWidth';
import { usePanelWidth } from './usePanelWidth';
import { useReadAhead } from './useReadAhead';
import { BudgetMenu } from './BudgetMenu';
import { BudgetWindows } from '../windows/BudgetWindows';

/**
 * The pages of one budget, `/b/{budgetId}/...` (SPEC 4.10): the accounts side panel from the top with the page
 * beside it (brief 9, "side panel from the top"), and the budget menu at the top of the panel. The budget's
 * Accounts, Categories, Income and Payees windows open over whichever of its pages is open. The budget in the
 * address is what the pages read; it is remembered as the last-opened budget. Keyed by budget, so nothing on screen
 * (a dialog, a selection, a typed figure) survives a switch to another budget.
 */
export function BudgetFrame() {
  const { budgetId = '' } = useParams();
  return <BudgetScope.Provider key={budgetId} value={budgetId}><Access budgetId={budgetId}><OneBudget budgetId={budgetId} /></Access></BudgetScope.Provider>;
}

/**
 * The one place a budget's pages learn whether the person may change it (SPEC 4.39), from one watch of the budget list, so a page
 * of many rows adds none. The list is read again on a change of page once it is stale, so access raised or reduced meanwhile is
 * noticed there, and nothing smaller reads it.
 */
function Access({ budgetId, children }: { budgetId: string; children: ReactNode }) {
  const qc = useQueryClient();
  const { data: budgets } = useBudgets();
  const { pathname } = useLocation();
  useEffect(() => { void qc.prefetchQuery(budgetsQuery); }, [qc, pathname]);
  return <CanEditScope.Provider value={canEditIn(budgets, budgetId)}>{children}</CanEditScope.Provider>;
}

/**
 * Counts the times the person's access to this budget was reduced to view only while its pages were open (SPEC 4.39). The page is
 * keyed by it, so whatever was open on it to change the budget (an edit row, a box, a question, a dialog) goes at once, whichever
 * page it is and whatever a page adds later.
 */
function useReductions(): number {
  const canEdit = useCanEdit();
  const [state, setState] = useState({ could: canEdit === 'yes', times: 0 });
  if (canEdit === 'yes' && !state.could) setState({ ...state, could: true });
  if (canEdit === 'no' && state.could) setState({ could: false, times: state.times + 1 });
  return state.times;
}

function OneBudget({ budgetId }: { budgetId: string }) {
  const onBudget = useMatch('/b/:budgetId/budget') !== null;
  const accountMatch = useMatch('/b/:budgetId/accounts/:accountId');
  // The simulator's figures are the person's to try, saved or not, and it closes its own questions; the reports change nothing.
  const keepsPage = /^\/b\/[^/]+\/(loan-simulator|reports)/.test(useLocation().pathname);
  const mayEdit = useCanEdit() === 'yes';
  const reductions = useReductions();
  const onAll = useMatch(`/b/:budgetId/accounts/${ALL_ACCOUNTS_SEGMENT}`) !== null;
  const { data: budgets } = useBudgets();
  // The budget named in the budget menu: a new account goes to it.
  const shown = budgets?.find((b) => b.id === budgetId);
  const [dialog, setDialog] = useState<DialogTarget | null>(null);
  const [feedReturn, setFeedReturn] = useState<FeedReturn | undefined>(undefined);
  useFeedReturn(budgetId, (target, said) => { setFeedReturn(said); setDialog(target); });
  // The side panel is always beside the page above phone width (owner, 8 December 2026), its width the person's (`--panel-w`);
  // only on a phone the stylesheet puts it under the page and the budget menu moves to the top of the page.
  const menuInPage = useMediaQuery(PHONE_QUERY);
  // The accounts panel's cap: on the budget page the table and the category panel keep their room; elsewhere a plain content minimum.
  const panel = usePanelWidth(undefined, onBudget ? accountsCapBudget : accountsCapPlain);

  useReadAhead(budgetId);
  useEffect(() => { rememberBudget(budgetId); dropUnscopedViewKeys(); }, [budgetId]);

  // What the opener asked to run once the dialog has closed (`EditAccount`'s `closed`).
  const afterDialog = useRef<(() => void) | null>(null);
  const editAccount = useCallback((id: string, closed?: () => void) => {
    if (!mayEdit) return;
    afterDialog.current = closed ?? null;
    setFeedReturn(undefined);
    setDialog({ mode: 'edit', id });
  }, [mayEdit]);
  // The side panel's add control and the Accounts window's Add account open the same dialog.
  const addAccount = useMemo(() => (shown && mayEdit ? () => { afterDialog.current = null; setFeedReturn(undefined); setDialog({ mode: 'add', budgetId: shown.id }); } : null), [shown, mayEdit]);
  // The dialog gives the focus back to what opened it, unless that has gone meanwhile (an account page's feed strip, once
  // the feed works again, or a Getting started step once done): then the page's own place to return to (`focusHome`).
  const wasOpen = useRef(false);
  useEffect(() => {
    // Never while a window is open: the page's heading is behind it, and the window puts the focus back itself.
    if (wasOpen.current && !dialog && document.activeElement === document.body && !document.querySelector('.win')) {
      focusHome();
    }
    if (wasOpen.current && !dialog) { const closed = afterDialog.current; afterDialog.current = null; closed?.(); }
    wasOpen.current = !!dialog;
  }, [dialog]);
  // Access reduced: what was open has gone, the dialog here included, and the focus with it, so it goes to the page's own place.
  useEffect(() => {
    if (!reductions) return;
    setDialog(null);
    if (document.activeElement === document.body) focusHome();
  }, [reductions]);

  return (
    <>
      {/* The Accounts, Categories, Income and Payees windows open over any page of the budget (owner, 2 December 2026; Accounts
          17 December 2026). The Accounts window opens the account dialog, so both openers reach the windows too. */}
      <EditAccount.Provider value={editAccount}>
      <AddAccount.Provider value={addAccount}>
      <BudgetWindows budget={shown}>
      <main className={'shell side top' + (onBudget ? ' budget' : '')} style={panelStyle(panel.width)}>
        <aside className="pane accounts" id="accounts-panel" aria-label="Accounts">
          <AccountsPanel activeId={onAll ? undefined : accountMatch?.params.accountId} allActive={onAll} top={menuInPage ? null : <BudgetMenu />}
            onAdd={addAccount}
            onEdit={editAccount} />
          <PanelGrip panel={panel} controls="accounts-panel" />
        </aside>
        {/* Exactly one budget menu on every page of the budget, whatever state the page is in. */}
        {menuInPage && <div className="budgetbar"><BudgetMenu /></div>}
        <Outlet key={keepsPage ? 'kept' : reductions} />
      </main>
      </BudgetWindows>
      </AddAccount.Provider>
      </EditAccount.Provider>
      {/* After the windows, so a dialog opened from the Accounts window draws over it. */}
      {dialog && mayEdit && <AccountDialog key={JSON.stringify(dialog)} target={dialog} feedReturn={feedReturn}
        onClose={() => { setDialog(null); setFeedReturn(undefined); }} />}
    </>
  );
}

/**
 * The return from openfeed (docs/SPEC.md 4.18, "Callback"): the address Connect gave as `returnTo`, with which account dialog
 * to reopen and `?bankFeed=connected` or `?bankFeedError=<code>`. Read once, when the budget's pages first draw (the
 * browser has just come back, so this is a fresh page): the parameters leave the address, the accounts and connections
 * are read again through the shared refresh, and the dialog reopens with what was said once the account is on screen. A
 * code with no dialog to reopen (the callback could not read its state) is said as a toast; an unknown code says nothing.
 *
 * What was typed in that dialog before leaving comes back with it (`bankFeed/keptForm.ts`). The kept copy is dropped as a
 * budget's pages first draw, whatever the address says, so it is used at most once and never after coming back another way.
 */
function useFeedReturn(budgetId: string, reopen: (target: DialogTarget, said: FeedReturn) => void) {
  const location = useLocation();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const toast = useToast();
  const [said] = useState(() => readFeedReturn(location.search));
  const [kept] = useState(() => (said ? keptForm(budgetId, said.target) : null));
  const [done, setDone] = useState(false);
  const { data: accounts } = useAccounts(budgetId);
  const { data: me, isError: noMe } = useMe();

  useEffect(() => {
    dropKeptForms();
    // The Back button may show this page again as the browser kept it, dialog and all, with nothing drawn afresh.
    const shown = (e: PageTransitionEvent) => { if (e.persisted) dropKeptForms(); };
    window.addEventListener('pageshow', shown);
    return () => window.removeEventListener('pageshow', shown);
  }, []);

  useEffect(() => {
    if (!said) return;
    navigate({ pathname: location.pathname, search: withoutFeedReturn(location.search), hash: location.hash }, { replace: true });
    void refreshAfterWrite(qc, budgetId, [keys.accounts(budgetId), keys.bankFeedAll(budgetId)]);
    // Only on the first draw: the address is read once.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  useEffect(() => {
    if (!said || done) return;
    const t = said.target;
    const told = { connected: said.connected, error: said.error, kept };
    // Only a dialog that draws the Bank feed box (an admin's, on an open account that takes a feed) can say what came back;
    // otherwise the words are said as a toast rather than lost.
    if (t && !me && !noMe) return;
    const admin = me?.isAdmin ?? false;
    if (t?.mode === 'edit') {
      // Reopened once the account is on screen, so the dialog starts from it; an account that is not there gets the words alone.
      if (!accounts) return;
      const a = accounts.find((x) => x.id === t.id);
      if (a && admin && !a.isClosed && takesBankFeed(a.group)) { setDone(true); reopen({ mode: 'edit', id: t.id }, told); return; }
    } else if (t?.mode === 'add' && admin) {
      setDone(true);
      reopen({ mode: 'add', budgetId, kind: t.kind }, told);
      return;
    }
    setDone(true);
    const words = errorWords(said.error);
    if (words) toast(words);
  }, [said, kept, done, accounts, me, noMe, budgetId, reopen, toast]);
}
