import { useEffect, useMemo, useRef, useState, type CSSProperties, type ReactNode } from 'react';
import { Navigate, useParams, useSearchParams } from 'react-router-dom';
import { useQueries } from '@tanstack/react-query';
import { api } from '../../api';
import type { Account, Transaction } from '../../api/types';
import { today } from '../../clock';
import { rangeDates } from '../../dates';
import { L, UNDO_TEXT } from '../../labels';
import { registerUndoPage } from '../../register/undo';
import { useUndoControls } from '../../shell/useUndoControls';
import { entryOptions } from '../../register/entry';
import { columnStyle } from '../../register/columns';
import { categoryNames } from '../../register/lists';
import { isTodo, matchesSearch, rangeBetween, type EntryField } from '../../register/logic';
import { keys, useAccounts, useCategories, useRegister } from '../../queries';
import { accountPath } from '../../budgets/paths';
import { useBudgetId } from '../../budgets/scope';
import { AccountHeader } from './AccountHeader';
import { ColumnGrip } from './ColumnGrip';
import { useColumnWidths } from './useColumnWidths';
import { EntryRow } from './EntryRow';
import { categoryOptions } from './categoryOptions';
import { ReconcilePanel, type ReconcileStep } from './ReconcilePanel';
import { KeysLegend, TransactionRow, UnlockRow } from './RegisterRows';
import { SelectionBar } from './SelectionBar';
import { TrackingAccount } from './TrackingAccount';
import { useRegisterActions } from './useRegisterActions';
import { useRegisterView } from './useRegisterView';

const inBudget = (a: Account) => !a.isClosed && (a.group === 'cash' || a.group === 'credit');

/**
 * /accounts goes to the first open account in the budget. With ?todo=1 (the
 * budget's Uncategorised link) it goes to the first account holding a
 * transaction that needs a category, showing only those. The API has no
 * cross-account query for that, so each budget account's register is read.
 */
export function FirstAccountRedirect() {
  const budgetId = useBudgetId();
  const { data: accounts } = useAccounts(budgetId);
  const [params] = useSearchParams();
  const todo = params.get('todo') === '1';
  const candidates = todo ? (accounts ?? []).filter(inBudget) : [];
  const registers = useQueries({
    queries: candidates.map((a) => ({ queryKey: keys.register(budgetId, a.id, { includeReconciled: false }), queryFn: () => api.forBudget(budgetId).getRegister(a.id, { includeReconciled: false }) })),
  });
  if (!accounts) return <div className="col" aria-busy="true" />;
  const first = accounts.find((a) => !a.isClosed && a.group !== 'tracking') ?? accounts[0];
  if (!first) return <div className="col"><p className="pane pad">No accounts yet. Add one from the side panel.</p></div>;
  if (todo) {
    if (registers.some((r) => r.isPending)) return <div className="col" aria-busy="true" />;
    const at = registers.findIndex((r) => r.data?.transactions.some((t) => t.needsCategory));
    const target = candidates[at] ?? first;
    return <Navigate to={accountPath(target.budgetId, target.id) + (at >= 0 ? '?todo=1' : '')} replace />;
  }
  return <Navigate to={accountPath(first.budgetId, first.id)} replace />;
}

export function AccountPage() {
  const { accountId = '' } = useParams();
  const { data: accounts } = useAccounts(useBudgetId());
  const account = accounts?.find((a) => a.id === accountId);
  if (!accounts) return <div className="col" aria-busy="true" />;
  if (!account) return <div className="col"><p className="pane pad" role="alert">There is no such account.</p></div>;
  if (account.group === 'tracking') return <TrackingAccount key={account.id} account={account} />;
  // Keyed by account so selection, search and reconcile start fresh on each account.
  return <Register key={account.id} account={account} accounts={accounts} />;
}

const isTyping = (el: EventTarget | null) => el instanceof HTMLElement && (el.matches('input, select, textarea') || el.isContentEditable);

function Register({ account, accounts }: { account: Account; accounts: Account[] }) {
  // The account's own budget (from the server's answer), for its stored view, its reads and every write from here.
  const budgetId = account.budgetId;
  const [view, setView] = useRegisterView(budgetId, account.id);
  // Column widths the person set, one set for all of the budget's registers; display only.
  const columns = useColumnWidths(budgetId);
  const layoutKey = `${JSON.stringify(columns.widths)} ${view.showNote} ${view.showRun}`;
  const grip = (id: Parameters<typeof columns.set>[0]) => <ColumnGrip id={id} columns={columns} layoutKey={layoutKey} />;
  const [params] = useSearchParams();
  const query = useMemo(() => ({ ...rangeDates(view.range, today(), { from: view.from, to: view.to }), includeReconciled: view.showRec }),
    [view.range, view.from, view.to, view.showRec]);
  const register = useRegister(budgetId, account.id, query);
  const { data: categoryGroups = [] } = useCategories(budgetId);
  const accountName = (id: string) => accounts.find((a) => a.id === id)?.name;
  const accountGroup = (id: string) => accounts.find((a) => a.id === id)?.group;
  const actions = useRegisterActions(budgetId, account.id, accountName);

  const [search, setSearch] = useState('');
  const [onlyTodo, setOnlyTodo] = useState(params.get('todo') === '1');
  const [adding, setAdding] = useState(false);
  const [editing, setEditing] = useState<string | null>(null);
  // The box the edit row opens with ready to type in: the clicked cell's, or Payee (null) from the keyboard or the Edit control.
  const [editField, setEditField] = useState<EntryField | null>(null);
  const [unlocking, setUnlocking] = useState<string | null>(null);
  const [filterOpen, setFilterOpen] = useState(false);
  const [rec, setRec] = useState<ReconcileStep | null>(null);
  const [cur, setCur] = useState<string | null>(null);
  const [picked, setPicked] = useState<Set<string>>(new Set());
  const [lastPick, setLastPick] = useState<string | null>(null);
  const searchRef = useRef<HTMLInputElement>(null);
  const scrollRef = useRef<HTMLDivElement>(null);

  const categories = useMemo(() => categoryOptions(categoryGroups), [categoryGroups]);
  const options = useMemo(() => entryOptions(categories), [categories]);
  // Every category's full name, hidden ones included: the Category column names a row's category in full.
  const names = useMemo(() => categoryNames(categoryGroups), [categoryGroups]);
  const nameOf = (id: string) => names.get(id);

  const all = register.data?.transactions ?? [];
  const rows = all.filter((t) => (!onlyTodo || isTodo(t)) && matchesSearch(t, search, accountName, accountGroup, nameOf));
  const order = rows.map((t) => t.id);
  // Only rows the user can see are acted on: a selection never reaches rows hidden by the search or filter.
  const pickedRows = rows.filter((t) => picked.has(t.id));
  const allPicked = rows.length > 0 && rows.every((t) => picked.has(t.id));
  const toApprove = all.filter((t) => t.needsApproval).length;
  const toCategorise = all.filter((t) => t.needsCategory).length;

  const byId = (id: string | null): Transaction | undefined => (id ? rows.find((t) => t.id === id) : undefined);

  function pick(id: string, shift: boolean) {
    setPicked((prev) => {
      const next = new Set(prev);
      if (shift && lastPick) rangeBetween(rows.map((t) => t.id), lastPick, id).forEach((x) => next.add(x));
      else if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });
    setLastPick(id);
  }

  /** Editing a reconciled row asks first; anything else opens straight away, with `field`'s box (or Payee) ready to type in. */
  function edit(t: Transaction, field: EntryField | null = null) {
    setAdding(false);
    setEditField(field);
    if (t.state === 'reconciled') { setEditing(null); setUnlocking(t.id); }
    else { setUnlocking(null); setEditing(t.id); }
  }
  // The current row as of the last click, read by the next click before React has drawn the first (a double click's
  // second click arrives before the re-render in some browsers and in tests). Kept in step with cur on every render.
  const clickedCur = useRef<string | null>(null);
  clickedCur.current = cur;
  function select(id: string) { clickedCur.current = id; setCur(id); }
  /**
   * A click on a row: the first makes it current, a click on the current row opens it, as E does, with the box under
   * the clicked cell ready to type in (owner, 1 December 2026).
   */
  function rowClick(t: Transaction, field: EntryField | null) {
    if (clickedCur.current === t.id) edit(t, field);
    else select(t.id);
  }
  async function unlockAndEdit(t: Transaction) {
    const r = await actions.run(() => actions.api.updateTransaction(t.id, { unlock: true }), () => 'Unlocked. It is cleared again.', undefined,
      actions.stepNamed(() => UNDO_TEXT.unlocked(actions.about(t))));
    setUnlocking(null);
    if (r) setEditing(t.id);
  }

  // Undo and redo (SPEC 4.14). After one, the first of its rows on screen becomes the current row once the register
  // has been read again; the selection clears and the reconcile panel closes. Focus is left where it was.
  const [currentAfterUndo, setCurrentAfterUndo] = useState<string[] | null>(null);
  const undo = useUndoControls(registerUndoPage(budgetId, account.id), adding || editing !== null ? UNDO_TEXT.rowOpen : null, (r) => {
    setPicked(new Set());
    setRec(null);
    setCurrentAfterUndo(r.transactionIds);
  });
  const rowIds = rows.map((t) => t.id).join(' ');
  useEffect(() => {
    if (!currentAfterUndo) return;
    const shown = new Set(rowIds.split(' '));
    const first = currentAfterUndo.find((id) => shown.has(id));
    if (first) setCur(first);
    setCurrentAfterUndo(null);
  }, [currentAfterUndo, rowIds]);

  // Keyboard shortcuts from the mock-up. Keys typed into a box are left alone.
  const latest = useRef({ order, cur, picked, pickedRows, byId, pick, rec, edit });
  latest.current = { order, cur, picked, pickedRows, byId, pick, rec, edit };
  useEffect(() => {
    function onKey(e: KeyboardEvent) {
      const s = latest.current;
      if (e.key === 'Escape') {
        if (isTyping(e.target) && e.target !== searchRef.current) return;
        setAdding(false); setEditing(null); setUnlocking(null); setSearch(''); setPicked(new Set());
        return;
      }
      if (isTyping(e.target) || document.querySelector('.veil')) return;
      if (e.target instanceof HTMLButtonElement && (e.key === 'Enter' || e.key === ' ')) return;
      // Ctrl+Z and Ctrl+Y belong to useUndoControls, which has its own rule for where focus may be.
      if (e.ctrlKey || e.metaKey || e.altKey) return;
      const at = s.cur ? s.order.indexOf(s.cur) : -1;
      const k = e.key.toLowerCase();
      if (e.key === 'ArrowDown') setCur(s.order[Math.min(s.order.length - 1, at + 1)] ?? null);
      else if (e.key === 'ArrowUp') setCur(s.order[Math.max(0, at - 1)] ?? null);
      else if (e.key === ' ') { const t = s.byId(s.cur); if (t) s.pick(t.id, e.shiftKey); }
      else if (k === 'a') { const list = s.pickedRows.length ? s.pickedRows : [s.byId(s.cur)].filter((t): t is Transaction => !!t); actions.approve(list); }
      else if (k === 'c') { const t = s.byId(s.cur); if (t) actions.toggle(t); }
      else if (k === 'e' || e.key === 'Enter') { const t = s.byId(s.cur); if (t) s.edit(t); else return; }
      else if (k === 'n') { setEditing(null); setAdding(true); }
      else if (k === 'r') setRec((r) => r ?? 'ask');
      else if (e.key === '/') searchRef.current?.focus();
      else return;
      e.preventDefault();
    }
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [actions]);

  // A new search or filter starts a new selection.
  useEffect(() => { setPicked(new Set()); setLastPick(null); }, [search, onlyTodo, query]);

  // Keep the current row in view as the arrows move it.
  useEffect(() => {
    scrollRef.current?.querySelector('tr.cur')?.scrollIntoView?.({ block: 'nearest' });
  }, [cur]);
  useEffect(() => { if (adding && scrollRef.current) scrollRef.current.scrollTop = 0; }, [adding]);

  return (
    <div className="col">
      <AccountHeader account={account} view={view} onView={setView} query={search} onQuery={setSearch} searchRef={searchRef}
        onAdd={() => { setEditing(null); setAdding(true); }} onReconcile={() => setRec('ask')} filterOpen={filterOpen} setFilterOpen={setFilterOpen} undo={undo}
        columnsChanged={columns.changed} onResetColumns={() => columns.reset()} />
      <ReconcilePanel account={account} step={rec} setStep={setRec} unclearedCount={all.filter((t) => t.state === 'uncleared').length} />
      <section className="pane reg" aria-label="Transactions">
        <TodoBanner toApprove={toApprove} toCategorise={toCategorise} onlyTodo={onlyTodo} onToggle={() => setOnlyTodo(!onlyTodo)} />
        <SelectionBar picked={pickedRows} onClear={() => setPicked(new Set())} actions={actions} categories={categories} />
        <div className="scroll" ref={scrollRef}>
          <table className={[!view.showRun && 'no-run', !view.showNote && 'no-note'].filter(Boolean).join(' ')} style={columnStyle(columns.widths, view.showRun) as CSSProperties}>
            <thead>
              <tr>
                <th><input type="checkbox" checked={allPicked} aria-label="Select all"
                  onChange={() => setPicked(allPicked ? new Set() : new Set(rows.map((t) => t.id)))} /></th>
                <th>Date{grip('date')}</th><th>Payee{grip('payee')}</th><th>{L.category}{grip('category')}</th><th className="hide-s">Note</th>
                <th className="num">Out{grip('out')}</th><th className="num">In{grip('in')}</th><th className="num hide-s">{L.runningTotal}{grip('run')}</th>
                <th><span className="sr-only">State</span></th>
              </tr>
            </thead>
            <tbody>
              {adding && (
                <EntryRow accountId={account.id} accountGroup={account.group} accounts={accounts} groups={categoryGroups} options={options} actions={actions} showNote={view.showNote}
                  onDone={(created) => { setAdding(false); if (created) setCur(created.id); }} />
              )}
              {rows.map((t) => editing === t.id ? (
                <EntryRow key={t.id} accountId={account.id} accountGroup={account.group} accounts={accounts} groups={categoryGroups} options={options} actions={actions} transaction={t} showNote={view.showNote}
                  focusField={editField} onDone={() => { setEditing(null); setCur(t.id); }} />
              ) : (
                <RowWithUnlock key={t.id} unlocking={unlocking === t.id} onUnlock={() => void unlockAndEdit(t)} onKeep={() => setUnlocking(null)} showNote={view.showNote}>
                  <TransactionRow t={t} current={cur === t.id} picked={picked.has(t.id)} accountName={accountName} accountGroup={accountGroup} categories={categories} nameOf={nameOf}
                    onRow={() => select(t.id)} onRowClick={(field) => rowClick(t, field)} onPick={(shift) => pick(t.id, shift)} onTick={() => actions.toggle(t)}
                    onCategory={(value, label) => actions.setCategory(t, value, label)} onEdit={() => edit(t)} />
                </RowWithUnlock>
              ))}
            </tbody>
          </table>
          {register.isPending && <p className="pane pad" aria-busy="true">Loading transactions</p>}
          {register.error && <p className="pane pad" role="alert">{register.error.message}</p>}
        </div>
        <KeysLegend />
      </section>
    </div>
  );
}

function RowWithUnlock({ unlocking, onUnlock, onKeep, showNote, children }: {
  unlocking: boolean; onUnlock: () => void; onKeep: () => void; showNote: boolean; children: ReactNode;
}) {
  return <>{children}{unlocking && <UnlockRow onUnlock={onUnlock} onKeep={onKeep} showNote={showNote} />}</>;
}

function TodoBanner({ toApprove, toCategorise, onlyTodo, onToggle }: { toApprove: number; toCategorise: number; onlyTodo: boolean; onToggle: () => void }) {
  if (!toApprove && !toCategorise) {
    return onlyTodo
      ? <div className="todo done"><b>All caught up.</b><button type="button" className="btn ghost" onClick={onToggle}>Show all transactions</button></div>
      : null;
  }
  return (
    <div className="todo" role="status">
      <span>
        {toApprove > 0 && <><b>{toApprove}</b> to approve</>}
        {toApprove > 0 && toCategorise > 0 && ' and '}
        {toCategorise > 0 && <><b>{toCategorise}</b> to categorise</>}
        .{toCategorise > 0 && ' Every transaction needs a category before it can be ticked.'}
      </span>
      <button type="button" className="btn ghost" onClick={onToggle}>{onlyTodo ? 'Show all transactions' : 'Show only these'}</button>
    </div>
  );
}
