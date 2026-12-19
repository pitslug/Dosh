import { useState, type ReactNode, type RefObject } from 'react';
import { Link } from 'react-router-dom';
import type { Account } from '../../api/types';
import { ACCOUNT_KIND_TEXT, L } from '../../labels';
import { formatMoney } from '../../money';
import { today } from '../../clock';
import { AddIcon, FilterIcon, ImportIcon } from '../../ui/icons';
import { LoanDetails } from '../../loan/LoanDetails';
import { loanSimulatorPath } from '../../budgets/paths';
import { UndoButtons } from '../../ui/UndoButtons';
import type { UndoControls } from '../../shell/useUndoControls';
import { takesBankFeed } from '../../bankFeed/logic';
import { FeedBanner } from './FeedBanner';
import { FileImportDialog } from './FileImportDialog';
import { FILE_IMPORT_TEXT } from './fileImport';
import { FilterPanel } from './FilterPanel';
import { lastReconciledText } from './lastReconciled';
import { isFiltered, viewLabel, type RegisterView } from './useRegisterView';

/** The account page header in the approved arrangement (brief 5.2). */
export function AccountHeader({ account, view, onView, query, onQuery, searchRef, onAdd, onReconcile, reconcileRef, filterOpen, setFilterOpen, undo, columnsChanged, onResetColumns, todo, mayEdit }: {
  account: Account; view: RegisterView; onView: (patch: Partial<RegisterView>) => void;
  query: string; onQuery: (q: string) => void; searchRef: RefObject<HTMLInputElement>;
  onAdd: () => void; onReconcile: () => void; filterOpen: boolean;
  /** The Reconcile button, where the focus goes when a reconcile succeeds and its panel closes. */
  reconcileRef: RefObject<HTMLButtonElement>;
  setFilterOpen: (open: boolean) => void;
  /** Undo and Redo, beside Add transaction (SPEC 4.14). */
  undo: UndoControls;
  /** Whether any register column has a width the person set, and setting them all back. */
  columnsChanged: boolean; onResetColumns: () => void;
  /** The to-do banner, right above the toolbar (owner, 11 December 2026). */
  todo: ReactNode;
  /** False for someone who may not change the budget (SPEC 4.39): no Reconcile, Add transaction or Import. */
  mayEdit: boolean;
}) {
  const { clearedBalanceCents: cleared, toApproveCents: toApprove, notClearedCents: notCleared, balanceCents: balance } = account;
  const [loanOpen, setLoanOpen] = useState(false);
  const [importOpen, setImportOpen] = useState(false);
  // SPEC 4.31: a file goes into an open account of a kind that takes a bank feed.
  const takesFile = mayEdit && takesBankFeed(account.group) && !account.isClosed;
  const reconcile = mayEdit && <button type="button" className="btn blue" ref={reconcileRef} onClick={onReconcile}>{L.reconcile}</button>;
  return (
    <>
    <header className="acct-head">
      <div className="titlerow">
        {/* Focusable by the app, not by Tab: where the focus goes when the control that held it goes away (`FeedBanner`). */}
        <div><h1 tabIndex={-1}>{account.name}</h1><small>{ACCOUNT_KIND_TEXT[account.group]}. {lastReconciledText(account.lastReconciledAt, today())}</small></div>
        {account.group === 'loan'
          ? <div className="acts"><button type="button" className="btn ghost" onClick={() => setLoanOpen(true)}>Loan details</button>
            {/* SPEC 4.27: the simulator started from this loan, as an unsaved scenario named after it. */}
            <Link className="btn ghost" to={loanSimulatorPath(account.budgetId, account.id)}>Simulate</Link>{reconcile}</div>
          : reconcile}
      </div>
      <div className="sum" role="group" aria-label={`Cleared${toApprove ? ' plus to approve' : ''} plus not cleared equals balance`}>
        <div className="fact"><span>{L.cleared}</span><b>{formatMoney(cleared)}</b></div><i aria-hidden="true">+</i>
        {/* Left out while nothing waits (SPEC 4.20). */}
        {toApprove !== 0 && <><div className="fact"><span>{L.toApprove}</span><b>{formatMoney(toApprove)}</b></div><i aria-hidden="true">+</i></>}
        <div className="fact"><span>{L.notCleared}</span><b>{formatMoney(notCleared)}</b></div><i aria-hidden="true">=</i>
        <div className="fact"><span>{L.balance}</span><b>{formatMoney(balance)}</b></div>
      </div>
      <FeedBanner account={account} />
      {todo}
      <div className="toolrow">
        {mayEdit && <button type="button" className="btn ic" onClick={onAdd}><AddIcon />Add transaction</button>}
        <UndoButtons controls={undo} />
        <span className="right">
          <input ref={searchRef} type="search" placeholder="Search" value={query} aria-label="Search"
            onChange={(e) => onQuery(e.target.value)} />
          <span className="anchor">
            <button type="button" className="btn ghost ic" aria-expanded={filterOpen} aria-haspopup="dialog" title={viewLabel(view)}
              onClick={() => setFilterOpen(!filterOpen)}>
              <FilterIcon />Filter{isFiltered(view) && <em className="dot" aria-label="filter is on" />}
            </button>
            {filterOpen && <FilterPanel view={view} onChange={onView} onClose={() => setFilterOpen(false)} columnsChanged={columnsChanged} onResetColumns={onResetColumns} />}
          </span>
          {takesFile && <button type="button" className="btn ghost ic" aria-haspopup="dialog" title={FILE_IMPORT_TEXT.buttonTitle}
            onClick={(e) => { e.currentTarget.focus(); setImportOpen(true); }}><ImportIcon />{FILE_IMPORT_TEXT.button}</button>}
        </span>
      </div>
    </header>
    {loanOpen && <LoanDetails account={account} onClose={() => setLoanOpen(false)} />}
    {importOpen && takesFile && <FileImportDialog key={account.id} account={account} onClose={() => setImportOpen(false)} />}
    </>
  );
}
