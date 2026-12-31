import { useEffect, useMemo, useRef, useState, type CSSProperties } from 'react';
import { Navigate, useParams, useSearchParams } from 'react-router-dom';
import { useQueries } from '@tanstack/react-query';
import { api } from '../../api';
import type { Account } from '../../api/types';
import { L } from '../../labels';
import { registerUndoPage } from '../../register/undo';
import { entryOptions } from '../../register/entry';
import { columnStyle } from '../../register/columns';
import { categoryNames } from '../../register/lists';
import { isTodo, matchesSearch, payeeText } from '../../register/logic';
import { keys, rowsInert, useAccounts, useBudgets, useCategories, useRegister } from '../../queries';
import { accountPath } from '../../budgets/paths';
import { useBudgetId } from '../../budgets/scope';
import { useCanEdit, useMayEdit } from '../../budgets/access';
import { AccountHeader } from './AccountHeader';
import { ColumnGrip } from './ColumnGrip';
import { useColumnWidths } from './useColumnWidths';
import { EntryRow } from './EntryRow';
import { categoryOptions, pickOptions } from './categoryOptions';
import { ReconcilePanel, type ReconcileStep } from './ReconcilePanel';
import { KeysLegend, TransactionRow } from './RegisterRows';
import { RowMenu } from './RowMenu';
import { DeleteBar, MoveAllocationsBar, SelectionBar, UnlockBar } from './SelectionBar';
import { TrackingAccount } from './TrackingAccount';
import { useRegisterActions } from './useRegisterActions';
import { useDrawnRows } from './useDrawnRows';
import { registerQueryOf, useRegisterView } from './useRegisterView';
import { useRegisterList } from './useRegisterList';

const inBudget = (a: Account) => !a.isClosed && (a.group === 'cash' || a.group === 'credit');

/**
 * /accounts goes to the first open account in the budget. With ?todo=1 (the
 * budget's Uncategorised link) it goes to the first account holding a
 * transaction that needs a category, showing only those. The API has no
 * cross-account query for that, so each budget account's register is read. Someone who may only view the budget has no such
 * job: theirs goes to the first account (SPEC 4.39), and until it is known who is asking it waits.
 */
export function FirstAccountRedirect() {
  const budgetId = useBudgetId();
  const { data: accounts } = useAccounts(budgetId);
  const [params] = useSearchParams();
  const canEdit = useCanEdit();
  const unread = useBudgets().isError;
  const asksTodo = params.get('todo') === '1';
  const todo = asksTodo && canEdit === 'yes';
  const candidates = todo ? (accounts ?? []).filter(inBudget) : [];
  const registers = useQueries({
    queries: candidates.map((a) => ({ queryKey: keys.register(budgetId, a.id, { includeReconciled: false }), queryFn: () => api.forBudget(budgetId).getRegister(a.id, { includeReconciled: false }) })),
  });
  if (!accounts || (asksTodo && canEdit === 'unknown' && !unread)) return <div className="col" aria-busy="true" />;
  const first = accounts.find((a) => !a.isClosed && a.group !== 'tracking') ?? accounts[0];
  if (!first) return <div className="col"><p className="pane pad">No accounts yet.{canEdit === 'yes' && ' Add one from the side panel.'}</p></div>;
  if (todo) {
    if (registers.some((r) => r.isPending)) return <div className="col" aria-busy="true" />;
    const at = registers.findIndex((r) => r.data?.transactions.some((t) => t.countsToCategorise));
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

function Register({ account, accounts }: { account: Account; accounts: Account[] }) {
  // The account's own budget (from the server's answer), for its stored view, its reads and every write from here.
  const budgetId = account.budgetId;
  const [view, setView] = useRegisterView(budgetId, account.id);
  // Column widths the person set, one set for all of the budget's registers; display only.
  const columns = useColumnWidths(budgetId);
  const layoutKey = `${JSON.stringify(columns.widths)} ${view.showNote} ${view.showRun}`;
  const grip = (id: Parameters<typeof columns.set>[0]) => <ColumnGrip id={id} columns={columns} layoutKey={layoutKey} />;
  const [params] = useSearchParams();
  const query = useMemo(() => registerQueryOf(view),
    [view.range, view.from, view.to, view.showRec]); // eslint-disable-line react-hooks/exhaustive-deps
  // The filter the account opened with is its stored one.
  const [openedWith] = useState(query);
  const register = useRegister(budgetId, account.id, query, query === openedWith);
  const { data: categoryGroups = [] } = useCategories(budgetId);
  const accountName = (id: string) => accounts.find((a) => a.id === id)?.name;
  const accountGroup = (id: string) => accounts.find((a) => a.id === id)?.group;
  const actions = useRegisterActions(budgetId, account.id, accountName, accountGroup);

  const [search, setSearch] = useState('');
  // Its off switch is the banner, which only someone who may change the budget has.
  const mayEdit = useMayEdit();
  const [asksTodo, setOnlyTodo] = useState(params.get('todo') === '1');
  const onlyTodo = asksTodo && mayEdit;
  const [filterOpen, setFilterOpen] = useState(false);
  const [rec, setRec] = useState<ReconcileStep | null>(null);
  const reconcileRef = useRef<HTMLButtonElement>(null);
  const searchRef = useRef<HTMLInputElement>(null);
  const scrollRef = useRef<HTMLDivElement>(null);

  const categories = useMemo(() => categoryOptions(categoryGroups), [categoryGroups]);
  const options = useMemo(() => entryOptions(categories), [categories]);
  const pickable = useMemo(() => pickOptions(options), [options]);
  // Every category's full name, hidden ones included: the Category column names a row's category in full.
  const names = useMemo(() => categoryNames(categoryGroups), [categoryGroups]);
  const nameOf = (id: string) => names.get(id);

  const all = register.data?.transactions ?? [];
  const rows = all.filter((t) => (!onlyTodo || isTodo(t)) && matchesSearch(t, search, accountName, accountGroup, nameOf));
  const toApprove = all.filter((t) => t.needsApproval).length;
  // Counted by the server's rule: a transfer between cash and a loan counts once, on its cash leg (owner, 3 December 2026).
  const toCategorise = all.filter((t) => t.countsToCategorise).length;

  // The rows, ticks, menu, Delete, edit and add rows, undo and keys both registers share; R opens Reconcile here.
  // Rows borrowed from the last read while a new range loads cannot be acted on until the real rows land.
  const inert = rowsInert(register);
  const drawAll = useRef(() => {});
  const list = useRegisterList({
    rows, inert, actions, undoPage: registerUndoPage(budgetId, account.id), scrollRef, searchRef,
    // End goes to the last row.
    moveKey: (e) => { if (e.key !== 'End') return false; drawAll.current(); return true; },
    // R as it always was: with Shift too, and while a row is open with the focus outside its boxes.
    pageKey: (e) => { if (e.key.toLowerCase() !== 'r') return false; setRec((r) => r ?? 'ask'); return true; },
    onEscape: () => setSearch(''), onUndone: () => setRec(null),
  });
  const { adding, editing, cur, picked, menu, deleting, template } = list;
  // Only the rows near the screen are drawn; `rows` stays whole for everything that acts on it (SPEC 4.26).
  const drawn = useDrawnRows({ ids: rows.map((t) => t.id), view: JSON.stringify([query, search, onlyTodo]), cur, placed: list.placed, editing, scrollRef, setCur: list.setCur });
  drawAll.current = drawn.drawAll;

  // A new search or filter starts a new selection.
  const clearPicks = list.clearPicks;
  useEffect(() => { clearPicks(); }, [search, onlyTodo, query]); // eslint-disable-line react-hooks/exhaustive-deps

  return (
    <div className="col">
      <AccountHeader account={account} view={view} onView={setView} query={search} onQuery={setSearch} searchRef={searchRef}
        onAdd={list.startAdding} onReconcile={() => setRec('ask')} reconcileRef={reconcileRef} filterOpen={filterOpen} setFilterOpen={setFilterOpen} undo={list.undo}
        columnsChanged={columns.changed} onResetColumns={() => columns.reset()}
        mayEdit={mayEdit} todo={mayEdit && <TodoBanner toApprove={toApprove} toCategorise={toCategorise} onlyTodo={onlyTodo} onToggle={() => setOnlyTodo(!onlyTodo)} />} />
      {mayEdit && <ReconcilePanel account={account} step={rec} setStep={setRec} reconcileButton={reconcileRef} />}
      <section className="pane reg" aria-label="Transactions">
        {/* A read that failed (the refresh after a write, or a new range) in the server's words, with Try again. */}
        {register.error && (
          <p className="pane pad"><span role="alert">{register.error.message}</span>{' '}
            <button type="button" className="btn ghost" onClick={() => void register.refetch()}>Try again</button></p>
        )}
        {deleting
          ? <DeleteBar list={deleting.list} skipped={deleting.skipped} payeeOf={(t) => payeeText(t, accountName, accountGroup)}
            onYes={() => void list.confirmDelete()} onKeep={list.keepDelete} />
          : <>
            {list.unlockAsk && <UnlockBar title={list.unlockAsk.title} yes={list.unlockAsk.yes} words={list.unlockAsk.words} onYes={list.confirmUnlock} onKeep={list.keepUnlock} />}
            {list.moveAsk && <MoveAllocationsBar moves={list.moveAsk.moves} onYes={() => list.answerMoves(true)} onNo={() => list.answerMoves(false)} onCancel={list.cancelMoves} />}
            {/* Kept, out of sight, while a question about its change of category asks, so its chosen category survives Keep. */}
            {mayEdit && <SelectionBar picked={list.pickedRows} onClear={() => list.setPicked(new Set())} onDelete={list.askDelete} onSetCategory={list.setCategoryOf}
              actions={actions} groups={categoryGroups} options={pickable} inert={inert} hidden={!!list.unlockAsk || !!list.moveAsk} />}
          </>}
        <div className="scroll" ref={scrollRef} onScroll={drawn.onScroll} aria-busy={register.isFetching || undefined}>
          <table className={[!mayEdit && 'viewing', !view.showRun && 'no-run', !view.showNote && 'no-note', inert && 'inert'].filter(Boolean).join(' ')} style={columnStyle(columns.widths, view.showRun) as CSSProperties}>
            <thead>
              <tr>
                <th>{mayEdit && <input type="checkbox" checked={list.allPicked} aria-label="Select all" onChange={list.pickAll} />}</th><th className="mk"></th>
                <th>Date{grip('date')}</th><th>Payee{grip('payee')}</th><th>{L.category}{grip('category')}</th><th className="hide-s">Note</th>
                <th className="num">Out{grip('out')}</th><th className="num">In{grip('in')}</th><th className="num hide-s">{L.runningTotal}{grip('run')}</th>
                <th><span className="sr-only">State</span></th>
              </tr>
            </thead>
            <tbody>
              {adding && mayEdit && (
                <EntryRow accountId={account.id} accounts={accounts} groups={categoryGroups} options={options} actions={actions} showNote={view.showNote} inert={inert}
                  template={template ?? undefined} focusField={template ? 'date' : null}
                  onDone={(created) => { list.setAdding(false); list.setTemplate(null); if (created) list.setCur(created.id); }} />
              )}
              {rows.slice(0, drawn.count).map((t) => editing === t.id && mayEdit ? (
                <EntryRow key={t.id} accountId={account.id} accounts={accounts} groups={categoryGroups} options={options} actions={actions} transaction={t} showNote={view.showNote} inert={inert}
                  focusField={list.editField} startSplit={list.editSplit} onDone={() => { list.setEditing(null); list.setCur(t.id); }}
                  onLocked={(words, send, onKeep) => list.askUnlockSave(t.id, words, send, onKeep)} onLockedGone={() => list.dropUnlockSave(t.id)} />
              ) : (
                  <TransactionRow key={t.id} mayEdit={mayEdit} inert={inert} t={list.shown(t)} current={cur === t.id} picked={picked.has(t.id)} accountName={accountName} accountGroup={accountGroup} groups={categoryGroups} pickable={pickable} nameOf={nameOf}
                    onRow={() => list.select(t.id)} onRowClick={(field) => list.rowClick(t, field)} onPick={(shift) => list.pick(t.id, shift)} onTick={() => list.tick(t)}
                    onCategory={(value, label) => list.pickCategory(t, value, label)} onEdit={() => list.edit(t)} onMenu={(e) => list.rowMenu(t, e)} onMatch={(e) => list.matchMenu(t, e)} />
              ))}
              {drawn.more && <tr className="more"><td colSpan={2}></td><td colSpan={8}></td></tr>}
            </tbody>
          </table>
          {register.isPending && <p className="pane pad" aria-busy="true">Loading transactions</p>}
        </div>
        <KeysLegend mayEdit={mayEdit} editing={adding || editing !== null} />
      </section>
      {menu && mayEdit && (
        <RowMenu list={menu.list} label={menu.list[0] ? actions.about(menu.list[0]) : ''} x={menu.x} y={menu.y} only={menu.only}
          onAction={(go) => list.menuAction(go)} onRefused={(why) => actions.toast(why)} onClose={list.closeMenu} />
      )}
    </div>
  );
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
        .
      </span>
      <button type="button" className="btn ghost" onClick={onToggle}>{onlyTodo ? 'Show all transactions' : 'Show only these'}</button>
    </div>
  );
}
