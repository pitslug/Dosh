import { useEffect, useMemo, useRef, useState, type CSSProperties, type MouseEvent as ReactMouseEvent, type ReactNode } from 'react';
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
import { isTodo, matchesSearch, payeeText, rangeBetween, type EntryFocus } from '../../register/logic';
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
import { RowMenu, type MenuAction } from './RowMenu';
import { DeleteBar, SelectionBar } from './SelectionBar';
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
  // The box the edit row opens with ready to type in: the clicked cell's (a split's line's included), or Payee (null) from
  // the keyboard or the Edit control.
  const [editField, setEditField] = useState<EntryFocus | null>(null);
  // The edit row opens already turned into a split (the row menu's Split).
  const [editSplit, setEditSplit] = useState(false);
  const [unlocking, setUnlocking] = useState<string | null>(null);
  const [filterOpen, setFilterOpen] = useState(false);
  const [rec, setRec] = useState<ReconcileStep | null>(null);
  const [cur, setCur] = useState<string | null>(null);
  const [picked, setPicked] = useState<Set<string>>(new Set());
  const [lastPick, setLastPick] = useState<string | null>(null);
  // The row menu (owner, 1 December 2026): the rows it acts on, where it opened, and where the focus was.
  const [menu, setMenu] = useState<{ list: Transaction[]; x: number; y: number; back: HTMLElement | null } | null>(null);
  // Delete's one question, in the bar above the list: the rows to delete and how many reconciled ones were left alone.
  const [deleting, setDeleting] = useState<{ list: Transaction[]; skipped: number } | null>(null);
  // The row Duplicate copies into the add row, while it is open.
  const [template, setTemplate] = useState<Transaction | null>(null);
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

  /**
   * Editing a reconciled row asks first; anything else opens straight away, with `field`'s box (or Payee) ready to type in.
   * `split`: it opens already a split (the row menu's Split, which a reconciled row does not offer).
   */
  function edit(t: Transaction, field: EntryFocus | null = null, split = false) {
    setAdding(false);
    setEditField(field);
    setEditSplit(split);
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
  function rowClick(t: Transaction, field: EntryFocus | null) {
    if (clickedCur.current === t.id) edit(t, field);
    else select(t.id);
  }
  /**
   * The one rule for what the row menu and the A, C and Delete keys act on (owner review, 2 December 2026): the ticked rows
   * when the row is one of them, otherwise that row alone. A tick elsewhere never pulls in a row that is not ticked, and a
   * current row that is not ticked never reaches the ticked ones.
   */
  const targetsFor = (t: Transaction): Transaction[] => (picked.has(t.id) ? pickedRows : [t]);
  /** Delete asks first, in the bar above the list; reconciled rows are left alone. */
  function askDelete(list: Transaction[]) {
    const open = list.filter((t) => t.state !== 'reconciled');
    if (!open.length) return actions.toast('Reconciled. Unlock it first to delete it.');
    setDeleting({ list: open, skipped: list.length - open.length });
  }
  // When the Delete bar closes, the focus goes back to the current row (its Edit control), where the register's keys act.
  const [backToRow, setBackToRow] = useState(0);
  useEffect(() => {
    if (backToRow) scrollRef.current?.querySelector<HTMLElement>('tr.cur .rowedit')?.focus();
  }, [backToRow]);
  function keepDelete() {
    setDeleting(null);
    setBackToRow((n) => n + 1);
  }
  async function confirmDelete() {
    if (!deleting) return;
    const { list } = deleting;
    setDeleting(null);
    setBackToRow((n) => n + 1);
    // The current row moves to the next row still listed.
    const gone = new Set(list.map((t) => t.id));
    const at = cur ? order.indexOf(cur) : -1;
    const next = order.slice(Math.max(0, at)).find((id) => !gone.has(id)) ?? order.slice(0, Math.max(0, at)).reverse().find((id) => !gone.has(id)) ?? null;
    const one = list.length === 1 ? list[0] : undefined;
    const done = one
      ? await actions.run(() => actions.api.deleteTransaction(one.id), () => 'Deleted', undefined, actions.stepNamed(() => UNDO_TEXT.deleted(actions.about(one))))
      : await actions.bulk(list.map((t) => t.id), 'delete');
    if (!done) return;
    setPicked((prev) => new Set([...prev].filter((id) => !gone.has(id))));
    if (cur && gone.has(cur)) setCur(next);
    setBackToRow((n) => n + 1);
  }
  /** C on the rows `targetsFor` gives: one row's tick, or several marked cleared (not cleared when none is left to clear). */
  function toggleRows(list: Transaction[]) {
    const one = list.length === 1 ? list[0] : undefined;
    if (one) return actions.toggle(one);
    if (!list.length) return;
    const toClear = list.some((t) => t.state === 'uncleared');
    void actions.bulk(list.map((t) => t.id), toClear ? 'clear' : 'unclear');
  }
  /** Duplicate opens an unsaved copy of the row in the add row, on its Date with the calendar open. */
  function duplicate(t: Transaction) {
    if (adding || editing) return;
    setUnlocking(null);
    setTemplate(t);
    setAdding(true);
  }
  /** Opens the row menu for a row at a point; a row that is not one of several ticked becomes the current row. */
  function openMenu(t: Transaction, x: number, y: number) {
    const list = targetsFor(t);
    if (list.length === 1) select(t.id);
    setMenu({ list, x, y, back: document.activeElement instanceof HTMLElement ? document.activeElement : null });
  }
  function rowMenu(t: Transaction, e: ReactMouseEvent) {
    // No menu while a row is being edited or Delete is asking: the browser's own menu.
    if (adding || editing || deleting) return;
    e.preventDefault();
    openMenu(t, e.clientX, e.clientY);
  }
  function menuAction(go: MenuAction) {
    const list = menu?.list ?? [];
    setMenu(null);
    const one = list[0];
    if (!one) return;
    if (go === 'edit') edit(one);
    else if (go === 'split') edit(one, null, true);
    else if (go === 'approve') actions.approve(list);
    else if (go === 'clear' || go === 'unclear') {
      if (list.length === 1) actions.toggle(one);
      else void actions.bulk(list.map((t) => t.id), go);
    } else if (go === 'duplicate') duplicate(one);
    else askDelete(list);
  }
  function closeMenu(refocus: boolean) {
    const back = menu?.back;
    setMenu(null);
    if (refocus && back?.isConnected) back.focus();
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
  const latest = useRef({ order, cur, picked, pickedRows, byId, pick, rec, edit, targetsFor, askDelete, keepDelete, confirmDelete, toggleRows, duplicate, openMenu, menu, deleting, adding, editing });
  latest.current = { order, cur, picked, pickedRows, byId, pick, rec, edit, targetsFor, askDelete, keepDelete, confirmDelete, toggleRows, duplicate, openMenu, menu, deleting, adding, editing };
  useEffect(() => {
    function onKey(e: KeyboardEvent) {
      const s = latest.current;
      // The row menu has its own keys.
      if (s.menu) return;
      // While Delete asks, only Enter (yes), Escape (keep) and Tab act; Enter or Space on one of its buttons presses it.
      if (s.deleting) {
        // A key still held from whatever opened the question must not answer it: a repeating Enter or Space does nothing.
        if (e.repeat && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); return; }
        if (e.key === 'Escape') { e.preventDefault(); s.keepDelete(); }
        else if (e.key === 'Enter' && !(e.target instanceof HTMLButtonElement) && !e.ctrlKey && !e.metaKey && !e.altKey && !e.shiftKey) { e.preventDefault(); void s.confirmDelete(); }
        return;
      }
      if (e.key === 'Escape') {
        if (isTyping(e.target) && e.target !== searchRef.current) return;
        setAdding(false); setEditing(null); setUnlocking(null); setSearch(''); setPicked(new Set());
        return;
      }
      if (isTyping(e.target) || document.querySelector('.veil')) return;
      if (e.target instanceof HTMLButtonElement && (e.key === 'Enter' || e.key === ' ')) return;
      // The Menu key or Shift+F10 opens the row menu on the current row, under its date.
      if ((e.key === 'ContextMenu' || (e.key === 'F10' && e.shiftKey && !e.ctrlKey && !e.metaKey && !e.altKey)) && !s.adding && !s.editing && !s.deleting) {
        const t = s.byId(s.cur);
        const row = t ? scrollRef.current?.querySelector('tr.cur') : null;
        if (!t || !row) return;
        e.preventDefault();
        const r = row.getBoundingClientRect();
        s.openMenu(t, r.left + 48, r.bottom);
        return;
      }
      // Ctrl+Z and Ctrl+Y belong to useUndoControls, which has its own rule for where focus may be.
      if (e.ctrlKey || e.metaKey || e.altKey) return;
      const at = s.cur ? s.order.indexOf(s.cur) : -1;
      const k = e.key.toLowerCase();
      // A, C, D and Delete act on rows: never with Shift, and never while a row is open. A, C and Delete act on what
      // `targetsFor` gives for the current row.
      const rowKey = !e.shiftKey && !s.adding && !s.editing;
      const targets = () => { const t = s.byId(s.cur); return t ? s.targetsFor(t) : []; };
      if (e.key === 'ArrowDown') setCur(s.order[Math.min(s.order.length - 1, at + 1)] ?? null);
      else if (e.key === 'ArrowUp') setCur(s.order[Math.max(0, at - 1)] ?? null);
      else if (e.key === ' ') { const t = s.byId(s.cur); if (t) s.pick(t.id, e.shiftKey); }
      else if (k === 'a' && rowKey) actions.approve(targets());
      else if (k === 'c' && rowKey) s.toggleRows(targets());
      else if (k === 'd' && rowKey) { const t = s.byId(s.cur); if (t) s.duplicate(t); else return; }
      else if (e.key === 'Delete' && rowKey) { const list = targets(); if (list.length) s.askDelete(list); else return; }
      else if (k === 'e' || e.key === 'Enter') { const t = s.byId(s.cur); if (t) s.edit(t); else return; }
      else if (k === 'n') { setEditing(null); setTemplate(null); setAdding(true); }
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
        onAdd={() => { setEditing(null); setTemplate(null); setAdding(true); }} onReconcile={() => setRec('ask')} filterOpen={filterOpen} setFilterOpen={setFilterOpen} undo={undo}
        columnsChanged={columns.changed} onResetColumns={() => columns.reset()} />
      <ReconcilePanel account={account} step={rec} setStep={setRec} unclearedCount={all.filter((t) => t.state === 'uncleared').length} />
      <section className="pane reg" aria-label="Transactions">
        <TodoBanner toApprove={toApprove} toCategorise={toCategorise} onlyTodo={onlyTodo} onToggle={() => setOnlyTodo(!onlyTodo)} />
        {deleting
          ? <DeleteBar list={deleting.list} skipped={deleting.skipped} payeeOf={(t) => payeeText(t, accountName, accountGroup)}
            onYes={() => void confirmDelete()} onKeep={keepDelete} />
          : <SelectionBar picked={pickedRows} onClear={() => setPicked(new Set())} onDelete={askDelete} actions={actions} categories={categories} />}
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
                  template={template ?? undefined} focusField={template ? 'date' : null}
                  onDone={(created) => { setAdding(false); setTemplate(null); if (created) setCur(created.id); }} />
              )}
              {rows.map((t) => editing === t.id ? (
                <EntryRow key={t.id} accountId={account.id} accountGroup={account.group} accounts={accounts} groups={categoryGroups} options={options} actions={actions} transaction={t} showNote={view.showNote}
                  focusField={editField} startSplit={editSplit} onDone={() => { setEditing(null); setCur(t.id); }} />
              ) : (
                <RowWithUnlock key={t.id} unlocking={unlocking === t.id} onUnlock={() => void unlockAndEdit(t)} onKeep={() => setUnlocking(null)} showNote={view.showNote}>
                  <TransactionRow t={t} current={cur === t.id} picked={picked.has(t.id)} accountName={accountName} accountGroup={accountGroup} categories={categories} nameOf={nameOf}
                    onRow={() => select(t.id)} onRowClick={(field) => rowClick(t, field)} onPick={(shift) => pick(t.id, shift)} onTick={() => actions.toggle(t)}
                    onCategory={(value, label) => actions.setCategory(t, value, label)} onEdit={() => edit(t)} onMenu={(e) => rowMenu(t, e)} />
                </RowWithUnlock>
              ))}
            </tbody>
          </table>
          {register.isPending && <p className="pane pad" aria-busy="true">Loading transactions</p>}
          {register.error && <p className="pane pad" role="alert">{register.error.message}</p>}
        </div>
        <KeysLegend editing={adding || editing !== null} />
      </section>
      {menu && (
        <RowMenu list={menu.list} label={menu.list[0] ? actions.about(menu.list[0]) : ''} x={menu.x} y={menu.y}
          onAction={menuAction} onRefused={(why) => actions.toast(why)} onClose={closeMenu} />
      )}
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
