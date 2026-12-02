import { useEffect, useMemo, useRef, useState, type CSSProperties, type ReactNode } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { api } from '../../api';
import type { Account, AllAccountsRow } from '../../api/types';
import { L } from '../../labels';
import { formatMoney } from '../../money';
import { filterParams, listQuery, readFilters, type AllAccountsFilters } from '../../register/allAccounts';
import { columnStyle } from '../../register/columns';
import { entryOptions } from '../../register/entry';
import { categoryNames } from '../../register/lists';
import { payeeText } from '../../register/logic';
import { allAccountsUndoPage } from '../../register/undo';
import { keys, useAccounts, useAllTransactions, useCategories } from '../../queries';
import { useBudgetId } from '../../budgets/scope';
import { AddIcon } from '../../ui/icons';
import { UndoButtons } from '../../ui/UndoButtons';
import { categoryOptions } from '../account/categoryOptions';
import { ColumnGrip } from '../account/ColumnGrip';
import { EntryRow } from '../account/EntryRow';
import { KeysLegend, TransactionRow, UnlockRow } from '../account/RegisterRows';
import { RowMenu, takesCategory } from '../account/RowMenu';
import { DeleteBar, ManySelectionBar } from '../account/SelectionBar';
import { useColumnWidths } from '../account/useColumnWidths';
import { useRegisterActions } from '../account/useRegisterActions';
import { useRegisterList } from '../account/useRegisterList';
import { FilterBar } from './FilterBar';

/** How long the search waits after the last key before it asks the server, which reads the whole budget each time. */
export const SEARCH_PAUSE_MS = 300;

/**
 * All accounts (owner, 2 December 2026; mockups/all-accounts.html; SPEC 4.4): one register of every open account's rows,
 * newest first, with filters kept in the address, the server's count and totals, pages loaded as the list nears its end,
 * and the account register's rows, edit row, ticks, selection bar, row menu, Delete and keys (`useRegisterList`). No
 * running total and no reconcile: those belong to one account. It keeps its own undo history (`allAccountsUndoPage`).
 */
export function AllAccountsPage() {
  const budgetId = useBudgetId();
  const { data: accounts } = useAccounts(budgetId);
  if (!accounts) return <div className="col" aria-busy="true" />;
  return <AllAccounts key={budgetId} budgetId={budgetId} accounts={accounts} />;
}

function AllAccounts({ budgetId, accounts }: { budgetId: string; accounts: Account[] }) {
  const [params, setParams] = useSearchParams();
  const filters = useMemo(() => readFilters(params), [params]);
  const latestFilters = useRef(filters);
  latestFilters.current = filters;
  // The address holds the filters, replaced in place, so Back leaves the page and coming back finds them as they were.
  const setFilters = (patch: Partial<AllAccountsFilters>) => setParams(filterParams({ ...latestFilters.current, ...patch }), { replace: true });

  // The search as typed, sent once typing pauses.
  const [searchText, setSearchText] = useState(filters.search);
  const sentSearch = filters.search;
  useEffect(() => { setSearchText(sentSearch); }, [sentSearch]);
  useEffect(() => {
    if (searchText === latestFilters.current.search) return undefined;
    const t = setTimeout(() => setParams(filterParams({ ...latestFilters.current, search: searchText }), { replace: true }), SEARCH_PAUSE_MS);
    return () => clearTimeout(t);
  }, [searchText, setParams]);

  const base = useMemo(() => { const { offset: _, ...q } = listQuery(filters, 0); void _; return q; }, [filters]);
  const list = useAllTransactions(budgetId, base);
  const pages = list.data?.pages ?? [];
  const head = pages[0];
  // Pages read again after a write may overlap where rows moved: each row is shown once.
  const rows = useMemo(() => {
    const seen = new Set<string>();
    return (list.data?.pages ?? []).flatMap((p) => p.transactions).filter((t) => (seen.has(t.id) ? false : (seen.add(t.id), true)));
  }, [list.data]);

  const { data: categoryGroups = [] } = useCategories(budgetId);
  const { data: payees = [] } = useQuery({ queryKey: keys.payeeList(budgetId), queryFn: () => api.forBudget(budgetId).listAllPayees() });
  const columns = useColumnWidths(budgetId);
  const layoutKey = JSON.stringify(columns.widths);
  const grip = (id: Parameters<typeof columns.set>[0]) => <ColumnGrip id={id} columns={columns} layoutKey={layoutKey} />;
  const accountName = (id: string) => accounts.find((a) => a.id === id)?.name;
  const accountGroup = (id: string) => accounts.find((a) => a.id === id)?.group;
  const actions = useRegisterActions(budgetId, allAccountsUndoPage(budgetId), accountName);
  const categories = useMemo(() => categoryOptions(categoryGroups), [categoryGroups]);
  const options = useMemo(() => entryOptions(categories), [categories]);
  const names = useMemo(() => categoryNames(categoryGroups), [categoryGroups]);
  const nameOf = (id: string) => names.get(id);

  const searchRef = useRef<HTMLInputElement>(null);
  const scrollRef = useRef<HTMLDivElement>(null);
  const bulkRef = useRef<HTMLInputElement>(null);

  /** G, or Change category: several rows go to the selection bar's Category box; one opens on its Category. */
  function changeCategory(targets: AllAccountsRow[]) {
    if (targets.length > 1 || reg.pickedRows.length > 1) { bulkRef.current?.focus(); return; }
    const t = targets[0];
    if (!t) return;
    if (!takesCategory(t)) { actions.toast(t.splits.length ? 'Edit the split to change its lines.' : 'This row takes no category.'); return; }
    reg.edit(t, 'category');
  }
  const reg = useRegisterList({
    rows, actions, undoPage: allAccountsUndoPage(budgetId), scrollRef, searchRef,
    pageKey: (e, _t, targets) => { if (e.key.toLowerCase() !== 'g') return false; changeCategory(targets()); return true; },
    onEscape: () => setSearchText(''),
  });
  const { adding, editing, unlocking, cur, picked, menu, deleting, template } = reg;

  // A new filter starts a new selection.
  const clearPicks = reg.clearPicks;
  useEffect(() => { clearPicks(); }, [base]); // eslint-disable-line react-hooks/exhaustive-deps

  // The next page as the list nears its end; and while the rows do not yet fill the list (only where there is layout).
  const { hasNextPage, isFetchingNextPage, fetchNextPage } = list;
  const loadMore = () => {
    const el = scrollRef.current;
    if (!el || !hasNextPage || isFetchingNextPage) return;
    if (el.scrollTop + el.clientHeight > el.scrollHeight - 200) void fetchNextPage();
  };
  useEffect(() => {
    const el = scrollRef.current;
    if (el && el.scrollHeight > 0 && el.scrollHeight <= el.clientHeight + 200 && hasNextPage && !isFetchingNextPage) void fetchNextPage();
  }, [rows.length, hasNextPage, isFetchingNextPage, fetchNextPage]);

  const total = head?.totalCount ?? 0;
  const openAccount = accounts.find((a) => a.id === filters.accountId && !a.isClosed)?.id ?? '';

  return (
    <div className="col">
      <header className="acct-head">
        <div className="titlerow"><div><h1>{L.allAccounts}</h1><small>Every open account, newest first. Filter, tick, and change many at once.</small></div></div>
        <FilterBar filters={filters} onChange={(patch) => { if ('search' in patch) setSearchText(patch.search ?? ''); setFilters(patch); }}
          groups={categoryGroups} payees={payees} accounts={accounts} onRefused={actions.toast} />
        <div className="toolrow">
          <button type="button" className="btn ic" onClick={reg.startAdding}><AddIcon />Add transaction</button>
          <UndoButtons controls={reg.undo} />
          <span className="right">
            {head && (
              <span className="countline" role="status">
                <b>{total.toLocaleString('en-AU')}</b> transaction{total === 1 ? '' : 's'} · <b>{formatMoney(head.outCents)}</b> out · <b>{formatMoney(head.inCents)}</b> in
              </span>
            )}
            <input ref={searchRef} type="search" placeholder="Search payee, category, account" value={searchText} aria-label="Search"
              onChange={(e) => setSearchText(e.target.value)} />
          </span>
        </div>
      </header>
      <section className="pane reg" aria-label="Transactions">
        {head && <TodoBanner toApprove={head.toApproveCount} toCategorise={head.toCategoriseCount} onlyTodo={filters.attention}
          onToggle={() => setFilters(filters.attention ? { attention: false } : { attention: true, category: '', hideTransfers: false })} />}
        {deleting
          ? <DeleteBar list={deleting.list} skipped={deleting.skipped} payeeOf={(t) => payeeText(t, accountName, accountGroup)}
            onYes={() => void reg.confirmDelete()} onKeep={reg.keepDelete} />
          : <ManySelectionBar ref={bulkRef} picked={reg.pickedRows} onClear={() => reg.setPicked(new Set())} onDelete={reg.askDelete} actions={actions}
            groups={categoryGroups} options={options} />}
        <div className="scroll" ref={scrollRef} onScroll={loadMore} aria-busy={list.isFetching || undefined}>
          <table className="allacc" style={columnStyle(columns.widths, false, 'all') as CSSProperties}>
            <thead>
              <tr>
                <th><input type="checkbox" checked={reg.allPicked} aria-label={reg.allPicked ? 'Clear the selection' : `Select all ${rows.length} shown`} onChange={reg.pickAll} /></th>
                <th>Date{grip('date')}</th><th>Account{grip('account')}</th><th>Payee{grip('payee')}</th><th>{L.category}{grip('category')}</th><th className="hide-s">Note</th>
                <th className="num">Out{grip('out')}</th><th className="num">In{grip('in')}</th>
                <th><span className="sr-only">State</span></th>
              </tr>
            </thead>
            <tbody>
              {adding && (
                <EntryRow layout="all" accountId={template?.accountId ?? openAccount} accounts={accounts} groups={categoryGroups} options={options} actions={actions}
                  template={template ?? undefined} focusField={template ? 'date' : null}
                  onDone={(created) => { reg.setAdding(false); reg.setTemplate(null); if (created) reg.setCur(created.id); }} />
              )}
              {rows.map((t) => editing === t.id ? (
                <EntryRow key={t.id} layout="all" accountId={t.accountId} accounts={accounts} groups={categoryGroups} options={options} actions={actions} transaction={t}
                  focusField={reg.editField} startSplit={reg.editSplit} onDone={() => { reg.setEditing(null); reg.setCur(t.id); }} onUnlock={() => reg.askUnlock(t)} />
              ) : (
                <RowWithUnlock key={t.id} unlocking={unlocking === t.id} onUnlock={() => void reg.unlockAndEdit(t)} onKeep={() => reg.setUnlocking(null)}>
                  <TransactionRow layout="all" t={t} current={cur === t.id} picked={picked.has(t.id)} accountName={accountName} accountGroup={accountGroup} categories={categories} nameOf={nameOf}
                    onRow={() => reg.select(t.id)} onRowClick={(field) => reg.rowClick(t, field)} onPick={(shift) => reg.pick(t.id, shift)} onTick={() => actions.toggle(t)}
                    onCategory={(value, label) => actions.setCategory(t, value, label)} onEdit={() => reg.edit(t)} onMenu={(e) => reg.rowMenu(t, e)} />
                </RowWithUnlock>
              ))}
              {head && list.hasNextPage && (
                <tr className="more"><td></td><td colSpan={8}><small>Showing {rows.length.toLocaleString('en-AU')} of {total.toLocaleString('en-AU')}. More appear as you scroll.</small></td></tr>
              )}
              {head && !rows.length && <tr className="more"><td></td><td colSpan={8}><small>Nothing matches these filters.</small></td></tr>}
            </tbody>
          </table>
          {list.isPending && <p className="pane pad" aria-busy="true">Loading transactions</p>}
          {list.error && <p className="pane pad" role="alert">{list.error.message}</p>}
        </div>
        <KeysLegend editing={adding || editing !== null} layout="all" />
      </section>
      {menu && (
        <RowMenu list={menu.list} label={menu.list[0] ? actions.about(menu.list[0]) : ''} x={menu.x} y={menu.y} changeCategory
          onAction={(go) => reg.menuAction(go, changeCategory)} onRefused={(why) => actions.toast(why)} onClose={reg.closeMenu} />
      )}
    </div>
  );
}

function RowWithUnlock({ unlocking, onUnlock, onKeep, children }: { unlocking: boolean; onUnlock: () => void; onKeep: () => void; children: ReactNode }) {
  return <>{children}{unlocking && <UnlockRow onUnlock={onUnlock} onKeep={onKeep} showNote />}</>;
}

/** What waits across every open account, whatever the filters (the server's counts). Show only these is `attention=true`. */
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
        {' '}across your accounts.{toCategorise > 0 && ' A transaction needs a category before it can be approved.'}
      </span>
      <button type="button" className="btn ghost" onClick={onToggle}>{onlyTodo ? 'Show all transactions' : 'Show only these'}</button>
    </div>
  );
}
