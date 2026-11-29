import { useEffect, useMemo, useRef, useState } from 'react';
import { Navigate, useParams } from 'react-router-dom';
import type { Account, Transaction } from '../../api/types';
import { today } from '../../clock';
import { rangeDates } from '../../dates';
import { COMING_LATER, L } from '../../labels';
import { formatMoney } from '../../money';
import { expectedId, isTodo, matchesSearch, needsCategory, projectExpected, rangeBetween } from '../../register/logic';
import { useAccounts, useCategories, useRegister, useScheduledItems } from '../../queries';
import { useToast } from '../../ui/Toast';
import { AccountHeader } from './AccountHeader';
import { AddRow } from './AddRow';
import { categoryOptions } from './categoryOptions';
import { ReconcilePanel, type ReconcileStep } from './ReconcilePanel';
import { ExpectedRowView, KeysLegend, TransactionRow } from './RegisterRows';
import { SelectionBar } from './SelectionBar';
import { useRegisterActions } from './useRegisterActions';
import { useRegisterView } from './useRegisterView';

/** /accounts goes to the first open account in the budget. */
export function FirstAccountRedirect() {
  const { data: accounts } = useAccounts();
  if (!accounts) return <div className="col" aria-busy="true" />;
  const first = accounts.find((a) => !a.isClosed && a.group !== 'tracking') ?? accounts[0];
  if (!first) return <div className="col"><p className="pane pad">No accounts yet. Add one from the side panel.</p></div>;
  return <Navigate to={`/accounts/${encodeURIComponent(first.id)}`} replace />;
}

export function AccountPage() {
  const { accountId = '' } = useParams();
  const { data: accounts } = useAccounts();
  const account = accounts?.find((a) => a.id === accountId);
  if (!accounts) return <div className="col" aria-busy="true" />;
  if (!account) return <div className="col"><p className="pane pad" role="alert">There is no such account.</p></div>;
  if (account.group === 'tracking') return <TrackingAccount account={account} />;
  // Keyed by account so selection, search and reconcile start fresh on each account.
  return <Register key={account.id} account={account} accounts={accounts} />;
}

function TrackingAccount({ account }: { account: Account }) {
  return (
    <div className="col">
      <header className="acct-head">
        <div className="titlerow"><div><h1>{account.name}</h1><small>Tracking account. It is never part of the budget.</small></div></div>
        <div className="sum"><div className="fact"><span>Value</span><b>{formatMoney(account.balanceCents)}</b></div></div>
      </header>
      <section className="pane pad"><p>Valuations are kept here. Adding a new valuation is {COMING_LATER.toLowerCase()}.</p></section>
    </div>
  );
}

const isTyping = (el: EventTarget | null) => el instanceof HTMLElement && (el.matches('input, select, textarea') || el.isContentEditable);

function Register({ account, accounts }: { account: Account; accounts: Account[] }) {
  const [view, setView] = useRegisterView(account.id);
  const query = useMemo(() => ({ ...rangeDates(view.range, today(), { from: view.from, to: view.to }), includeReconciled: view.showRec }),
    [view.range, view.from, view.to, view.showRec]);
  const register = useRegister(account.id, query);
  const { data: categoryGroups = [] } = useCategories();
  const { data: scheduledItems = [] } = useScheduledItems();
  const actions = useRegisterActions();
  const toast = useToast();

  const [search, setSearch] = useState('');
  const [onlyTodo, setOnlyTodo] = useState(false);
  const [adding, setAdding] = useState(false);
  const [filterOpen, setFilterOpen] = useState(false);
  const [rec, setRec] = useState<ReconcileStep | null>(null);
  const [cur, setCur] = useState<string | null>(null);
  const [picked, setPicked] = useState<Set<string>>(new Set());
  const [lastPick, setLastPick] = useState<string | null>(null);
  const searchRef = useRef<HTMLInputElement>(null);
  const scrollRef = useRef<HTMLDivElement>(null);

  const categories = useMemo(() => categoryOptions(categoryGroups), [categoryGroups]);
  const categoryName = (id: string | null) => (id ? categories.find((c) => c.value === id)?.label ?? '' : '');
  const scheduled = useMemo(() => new Map(scheduledItems.map((s) => [s.id, s])), [scheduledItems]);
  const accountName = (id: string) => accounts.find((a) => a.id === id)?.name;

  const all = register.data?.transactions ?? [];
  const inRange = (date: string) => (!query.from || date >= query.from) && (!query.to || date <= query.to);
  const expected = onlyTodo ? [] : projectExpected(register.data?.expected ?? [], account.balanceCents)
    .filter((e) => inRange(e.date) && (!search || `${e.name} ${categoryName(e.categoryId)}`.toLowerCase().includes(search.toLowerCase())));
  const rows = all.filter((t) => (!onlyTodo || isTodo(t)) && matchesSearch(t, search, accountName));
  const order = [...expected.map(expectedId), ...rows.map((t) => t.id)];
  const pickedRows = all.filter((t) => picked.has(t.id));
  const allPicked = rows.length > 0 && rows.every((t) => picked.has(t.id));
  const toApprove = all.filter((t) => t.needsApproval).length;
  const toCategorise = all.filter(needsCategory).length;

  const byId = (id: string | null): Transaction | undefined => (id ? all.find((t) => t.id === id) : undefined);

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

  // Keyboard shortcuts from the mock-up. Keys typed into a box are left alone.
  const latest = useRef({ order, cur, picked, pickedRows, byId, pick, rec });
  latest.current = { order, cur, picked, pickedRows, byId, pick, rec };
  useEffect(() => {
    function onKey(e: KeyboardEvent) {
      const s = latest.current;
      if (e.key === 'Escape') {
        if (isTyping(e.target) && e.target !== searchRef.current) return;
        setAdding(false); setSearch(''); setPicked(new Set());
        return;
      }
      if (isTyping(e.target) || document.querySelector('.veil')) return;
      if (e.ctrlKey || e.metaKey || e.altKey) {
        const k = e.key.toLowerCase();
        if (k === 'z' || k === 'y') { e.preventDefault(); toast(`Undo and redo are ${COMING_LATER.toLowerCase()}`); }
        return;
      }
      const at = s.cur ? s.order.indexOf(s.cur) : -1;
      const k = e.key.toLowerCase();
      if (e.key === 'ArrowDown') setCur(s.order[Math.min(s.order.length - 1, at + 1)] ?? null);
      else if (e.key === 'ArrowUp') setCur(s.order[Math.max(0, at - 1)] ?? null);
      else if (e.key === ' ') { const t = s.byId(s.cur); if (t) s.pick(t.id, e.shiftKey); }
      else if (k === 'a') { const list = s.pickedRows.length ? s.pickedRows : [s.byId(s.cur)].filter((t): t is Transaction => !!t); actions.approve(list); }
      else if (k === 'c') { const t = s.byId(s.cur); if (t) actions.toggle(t); }
      else if (k === 'n') setAdding(true);
      else if (k === 'r') setRec((r) => r ?? 'ask');
      else if (e.key === '/') searchRef.current?.focus();
      else return;
      e.preventDefault();
    }
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [actions, toast]);

  // Keep the current row in view as the arrows move it.
  useEffect(() => {
    scrollRef.current?.querySelector('tr.cur')?.scrollIntoView?.({ block: 'nearest' });
  }, [cur]);
  useEffect(() => { if (adding && scrollRef.current) scrollRef.current.scrollTop = 0; }, [adding]);

  return (
    <div className="col">
      <AccountHeader account={account} view={view} onView={setView} query={search} onQuery={setSearch} searchRef={searchRef}
        onAdd={() => setAdding(true)} onReconcile={() => setRec('ask')} filterOpen={filterOpen} setFilterOpen={setFilterOpen} />
      <ReconcilePanel account={account} step={rec} setStep={setRec} unclearedCount={all.filter((t) => t.state === 'uncleared').length} />
      <section className="pane reg" aria-label="Transactions">
        <TodoBanner toApprove={toApprove} toCategorise={toCategorise} onlyTodo={onlyTodo} onToggle={() => setOnlyTodo(!onlyTodo)} />
        <SelectionBar picked={pickedRows} onClear={() => setPicked(new Set())} actions={actions} categories={categories} />
        <div className="scroll" ref={scrollRef}>
          <table className={[!view.showRun && 'no-run', !view.showNote && 'no-note'].filter(Boolean).join(' ')}>
            <thead>
              <tr>
                <th><input type="checkbox" checked={allPicked} aria-label="Select all"
                  onChange={() => setPicked(allPicked ? new Set() : new Set(rows.map((t) => t.id)))} /></th>
                <th>Date</th><th>Payee</th><th>{L.category}</th><th className="hide-s">Note</th>
                <th className="num">Out</th><th className="num">In</th><th className="num hide-s">{L.runningTotal}</th>
                <th><span className="sr-only">State</span></th>
              </tr>
            </thead>
            <tbody>
              {adding && (
                <AddRow accountId={account.id} categories={categories} actions={actions}
                  onDone={(created) => { setAdding(false); if (created) setCur(created.id); }} />
              )}
              {expected.map((e) => (
                <ExpectedRowView key={expectedId(e)} e={e} current={cur === expectedId(e)} categoryName={categoryName(e.categoryId)}
                  item={scheduled.get(e.scheduledItemId)} onFocusRow={() => setCur(expectedId(e))} />
              ))}
              {rows.map((t) => (
                <TransactionRow key={t.id} t={t} current={cur === t.id} picked={picked.has(t.id)} accountName={accountName} categories={categories}
                  onRow={() => setCur(t.id)} onPick={(shift) => pick(t.id, shift)} onTick={() => actions.toggle(t)}
                  onCategory={(value, label) => actions.setCategory(t, value, label)} />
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
        .{toCategorise > 0 && ' A transaction needs a category before it can be approved.'}
      </span>
      <button type="button" className="btn ghost" onClick={onToggle}>{onlyTodo ? 'Show all transactions' : 'Show only these'}</button>
    </div>
  );
}
