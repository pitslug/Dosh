import type { RefObject } from 'react';
import type { Account } from '../../api/types';
import { ACCOUNT_KIND_TEXT, COMING_LATER, L } from '../../labels';
import { formatMoney } from '../../money';
import { parseIso, shortDate, toIso } from '../../dates';
import { today } from '../../clock';
import { AddIcon, FilterIcon, ImportIcon } from '../../ui/icons';
import { UndoButtons } from '../../ui/UndoButtons';
import type { UndoControls } from '../../shell/useUndoControls';
import { FilterPanel } from './FilterPanel';
import { isFiltered, viewLabel, type RegisterView } from './useRegisterView';

function lastReconciledText(at: string | null): string {
  if (!at) return 'Not reconciled yet';
  // A timestamp, often in UTC: the local calendar day is the one to show.
  const parsed = new Date(at);
  const day = Number.isNaN(parsed.getTime()) ? at.slice(0, 10) : toIso(parsed);
  return `Last reconciled ${day === toIso(today()) ? 'today' : shortDate(parseIso(day))}`;
}

/** The account page header in the approved arrangement (brief 5.2). */
export function AccountHeader({ account, view, onView, query, onQuery, searchRef, onAdd, onReconcile, filterOpen, setFilterOpen, undo, columnsChanged, onResetColumns }: {
  account: Account; view: RegisterView; onView: (patch: Partial<RegisterView>) => void;
  query: string; onQuery: (q: string) => void; searchRef: RefObject<HTMLInputElement>;
  onAdd: () => void; onReconcile: () => void; filterOpen: boolean; setFilterOpen: (open: boolean) => void;
  /** Undo and Redo, beside Add transaction (SPEC 4.14). */
  undo: UndoControls;
  /** Whether any register column has a width the person set, and setting them all back. */
  columnsChanged: boolean; onResetColumns: () => void;
}) {
  const cleared = account.clearedBalanceCents, balance = account.balanceCents;
  return (
    <header className="acct-head">
      <div className="titlerow">
        <div><h1>{account.name}</h1><small>{ACCOUNT_KIND_TEXT[account.group]}. {lastReconciledText(account.lastReconciledAt)}</small></div>
        <button type="button" className="btn blue" onClick={onReconcile}>{L.reconcile}</button>
      </div>
      <div className="sum" role="group" aria-label="Cleared plus not cleared equals balance">
        <div className="fact"><span>{L.cleared}</span><b>{formatMoney(cleared)}</b></div><i aria-hidden="true">+</i>
        <div className="fact"><span>{L.notCleared}</span><b>{formatMoney(balance - cleared)}</b></div><i aria-hidden="true">=</i>
        <div className="fact"><span>{L.balance}</span><b>{formatMoney(balance)}</b></div>
      </div>
      <div className="toolrow">
        <button type="button" className="btn ic" onClick={onAdd}><AddIcon />Add transaction</button>
        <UndoButtons controls={undo} />
        <span className="right">
          <input ref={searchRef} type="search" placeholder="Search payee or category" value={query} aria-label="Search"
            onChange={(e) => onQuery(e.target.value)} />
          <span className="anchor">
            <button type="button" className="btn ghost ic" aria-expanded={filterOpen} aria-haspopup="dialog" title={viewLabel(view)}
              onClick={() => setFilterOpen(!filterOpen)}>
              <FilterIcon />Filter{isFiltered(view) && <em className="dot" aria-label="filter is on" />}
            </button>
            {filterOpen && <FilterPanel view={view} onChange={onView} onClose={() => setFilterOpen(false)} columnsChanged={columnsChanged} onResetColumns={onResetColumns} />}
          </span>
          <button type="button" className="btn ghost ic" disabled title={`Import a bank file. ${COMING_LATER}`}><ImportIcon />Import</button>
        </span>
      </div>
    </header>
  );
}
