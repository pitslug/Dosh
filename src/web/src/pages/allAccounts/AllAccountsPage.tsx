import { useEffect, useMemo, useRef, useState, type CSSProperties } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../../api';
import type { Account, AllAccountsList, AllAccountsRow } from '../../api/types';
import { L } from '../../labels';
import { formatMoney } from '../../money';
import { bulkFilter, filterParams, grownCount, listQuery, MAX_ROWS, readFilters, ROWS_STEP, type AllAccountsFilters } from '../../register/allAccounts';
import { columnStyle } from '../../register/columns';
import { entryOptions } from '../../register/entry';
import { categoryNames } from '../../register/lists';
import { payeeText, takesCategory } from '../../register/logic';
import { allAccountsUndoPage } from '../../register/undo';
import { keys, refreshAfterWrite, rowsInert, useAccounts, useAllTransactions, useCategories } from '../../queries';
import { useBudgetId } from '../../budgets/scope';
import { focusHome } from '../../shell/focusHome';
import { AddIcon } from '../../ui/icons';
import { UndoButtons } from '../../ui/UndoButtons';
import { categoryOptions, pickOptions } from '../account/categoryOptions';
import { ColumnGrip } from '../account/ColumnGrip';
import { EntryRow } from '../account/EntryRow';
import { KeysLegend, TransactionRow } from '../account/RegisterRows';
import { RowMenu } from '../account/RowMenu';
import { ChangeMatchingBar, DeleteBar, HELD_MANY, ManySelectionBar, MoveAllocationsBar, UnlockBar } from '../account/SelectionBar';
import { useColumnWidths } from '../account/useColumnWidths';
import { matchingBody, UNALLOCATED_OPTION, useRegisterActions } from '../account/useRegisterActions';
import { KEPT, useRegisterList } from '../account/useRegisterList';
import { FilterBar } from './FilterBar';

/** How long the search waits after the last key before it asks the server, which reads the whole budget each time. */
export const SEARCH_PAUSE_MS = 300;
/** Beside Save while the rows are kept from the last read beside its error: the save waits for the list. */
export const WAITING_NOTE = 'Waiting for the list. Try again above.';

/**
 * All accounts (owner, 2 December 2026; mockups/all-accounts.html; SPEC 4.4): one register of every open account's rows,
 * newest first, with filters kept in the address, the server's count and totals, one read that grows as the list nears its end,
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

  // The search as typed, sent once typing pauses. The box follows the address only when the address changed from
  // elsewhere (Clear filters, Back): the echo of its own write, which arrives after the person may have typed on, never
  // overwrites what was typed since.
  const [searchText, setSearchText] = useState(filters.search);
  const lastSent = useRef(filters.search);
  const sentSearch = filters.search;
  useEffect(() => {
    if (sentSearch === lastSent.current) return;
    lastSent.current = sentSearch;
    setSearchText(sentSearch);
  }, [sentSearch]);
  useEffect(() => {
    if (searchText === lastSent.current) return undefined;
    const t = setTimeout(() => {
      lastSent.current = searchText;
      setParams(filterParams({ ...latestFilters.current, search: searchText }), { replace: true });
    }, SEARCH_PAUSE_MS);
    return () => clearTimeout(t);
  }, [searchText, setParams]);

  // One read of the first `count` rows (owner, 2 December 2026): it grows by 100 as the list nears its end, to at most
  // 5,000, and starts again at 100 with other filters. A write refreshes this one read, as on the account register.
  const qc = useQueryClient();
  const filterKey = JSON.stringify(listQuery(filters, 0));
  const [grown, setGrown] = useState({ filterKey, count: ROWS_STEP });
  const count = grown.filterKey === filterKey ? grown.count : ROWS_STEP;
  const query = useMemo(() => listQuery(filters, count), [filterKey, count]); // eslint-disable-line react-hooks/exhaustive-deps
  const list = useAllTransactions(budgetId, query);
  const latestQuery = useRef(query);
  latestQuery.current = query;
  // The last read that landed for these filters. A bigger read that fails has no rows of its own: the rows already on
  // screen stay (and an edit row open on one of them with them) while the page says why and offers Try again.
  const lastGood = useRef<{ filterKey: string; data: NonNullable<typeof list.data> } | null>(null);
  if (list.data && !list.isPlaceholderData) lastGood.current = { filterKey, data: list.data };
  // Rows from the last read are shown only beside the error that says the new one failed, and stay inert: they are not
  // this read's rows, and may be from before a write.
  const fallback = !list.data && list.isError && lastGood.current?.filterKey === filterKey;
  const head = list.data ?? (fallback ? lastGood.current?.data : undefined);
  const rows = useMemo(() => head?.transactions ?? [], [head]);
  const more = !!head && head.nextOffset !== null;
  const capped = count >= MAX_ROWS;
  // Rows borrowed from another read while this one loads (placeholder data) cannot be acted on until the real rows land.
  const inert = rowsInert(list) || fallback;

  const categoryList = useCategories(budgetId);
  const categoryGroups = useMemo(() => categoryList.data ?? [], [categoryList.data]);
  const { data: payees = [], isSuccess: payeesLoaded } = useQuery({ queryKey: keys.payeeList(budgetId), queryFn: () => api.forBudget(budgetId).listAllPayees() });
  const columns = useColumnWidths(budgetId, 'all');
  const layoutKey = JSON.stringify(columns.widths);
  const grip = (id: Parameters<typeof columns.set>[0]) => <ColumnGrip id={id} columns={columns} layoutKey={layoutKey} />;
  const accountName = (id: string) => accounts.find((a) => a.id === id)?.name;
  const accountGroup = (id: string) => accounts.find((a) => a.id === id)?.group;
  // Writes and their undo history go to the budget of the data on screen (the accounts' `budgetId`, from the server),
  // never the address: reads use the address (SPEC 4.10).
  const writeBudget = accounts[0]?.budgetId ?? budgetId;
  const undoPage = allAccountsUndoPage(writeBudget);
  // Every write waits for its refresh, which first cancels any register read begun before it (`useInvalidateMoney`).
  const actions = useRegisterActions(writeBudget, undoPage, accountName, accountGroup);
  const categories = useMemo(() => categoryOptions(categoryGroups), [categoryGroups]);
  const options = useMemo(() => entryOptions(categories), [categories]);
  const pickable = useMemo(() => pickOptions(options), [options]);
  const names = useMemo(() => categoryNames(categoryGroups), [categoryGroups]);
  const nameOf = (id: string) => names.get(id);

  const searchRef = useRef<HTMLInputElement>(null);
  const scrollRef = useRef<HTMLDivElement>(null);
  const bulkRef = useRef<HTMLInputElement>(null);

  /**
   * G, or Change category, on the rows `targetsFor` gives (the ticked rows when the row is one of them, otherwise that row
   * alone): several go to the selection bar's Category box; one opens on its Category.
   */
  function changeCategory(targets: AllAccountsRow[]) {
    if (targets.length > 1) { bulkRef.current?.focus(); return; }
    const t = targets[0];
    if (!t) return;
    if (!takesCategory(t)) { actions.toast(t.splits.length ? 'Already split. Edit it to change its lines.' : 'This row takes no category.'); return; }
    reg.edit(t, 'category');
  }
  // Everything matching the filters selected (owner, 3 December 2026; SPEC 4.4): the read it was chosen on (its filters, the
  // server's count and fingerprint, and how many rows were loaded). Only Change category acts on it, after asking once
  // (`confirming`).
  const [everything, setEverything] = useState<{ filterKey: string; total: number; fingerprint: string; loaded: number } | null>(null);
  const [confirming, setConfirming] = useState<{ categoryId: string; label: string; count: number } | null>(null);
  const changeMatchingRef = useRef<() => Promise<void>>(async () => {});
  const reg = useRegisterList({
    rows, inert, actions, undoPage, scrollRef, searchRef, heldMany: everything ? HELD_MANY : null,
    asking: confirming ? { onYes: () => void changeMatchingRef.current(), onKeep: () => setConfirming(null) } : null,
    pageKey: (e, _t, targets, rowKey) => { if (e.key.toLowerCase() !== 'g' || !rowKey || e.repeat) return false; changeCategory(targets()); return true; },
    onEscape: () => setSearchText(''),
  });
  const { mayEdit, adding, editing, cur, picked, menu, deleting, template } = reg;

  // A new filter starts a new selection, at the top of the list.
  const clearPicks = reg.clearPicks;
  const dropQuestions = reg.dropQuestions;
  useEffect(() => {
    clearPicks();
    // No question in the bar above the list outlives the filters it was asked under.
    dropQuestions();
    if (scrollRef.current) scrollRef.current.scrollTop = 0;
  }, [filterKey]); // eslint-disable-line react-hooks/exhaustive-deps

  // More rows as the list nears its end (a scroll), or while the rows do not fill it (only where there is layout). Only
  // after a read that succeeded and is on screen (not placeholder rows while a bigger read runs), so a failed read is
  // never asked again by itself and one growth is asked for at a time. Whenever growing becomes possible again (a read
  // lands, an error clears) the position is judged again, so a list already at its end goes on growing.
  const canGrow = more && !capped && list.isSuccess && !list.isPlaceholderData;
  const grow = () => { if (canGrow) setGrown({ filterKey, count: grownCount(count) }); };
  const nearEnd = () => {
    const el = scrollRef.current;
    return !!el && el.scrollHeight > 0 && el.scrollTop + el.clientHeight > el.scrollHeight - 200;
  };
  const onScroll = () => { if (nearEnd()) grow(); };
  const growRef = useRef(grow);
  growRef.current = grow;
  const nearEndRef = useRef(nearEnd);
  nearEndRef.current = nearEnd;
  useEffect(() => { if (canGrow && nearEndRef.current()) growRef.current(); }, [rows.length, canGrow]);

  const total = head?.totalCount ?? 0;
  const fingerprint = head?.fingerprint ?? '';
  const allPicked = reg.allPicked;
  // Another filter or search, borrowed rows while a read loads, or more rows loaded: no selection at all. The server's count
  // or fingerprint changing (a refresh after a refusal, or a row that left while another joined) or a row unticked: back to
  // the ticked rows, which may be offered all again.
  useEffect(() => {
    if (!everything) return;
    if (everything.filterKey !== filterKey || inert || rows.length !== everything.loaded) { setEverything(null); setConfirming(null); clearPicks(); }
    else if (total !== everything.total || fingerprint !== everything.fingerprint || !allPicked) { setEverything(null); setConfirming(null); }
  }, [everything, filterKey, inert, rows.length, total, fingerprint, allPicked]); // eslint-disable-line react-hooks/exhaustive-deps
  const sending = useRef(false);
  async function changeMatching() {
    const c = confirming;
    if (!c || !everything || inert || sending.current) return;
    setConfirming(null);
    // Only for the read on screen: the filters, the server's count and fingerprint and the rows loaded it was chosen on, every
    // row still ticked. Anything else asks again rather than send (the effect above also drops it, a render later).
    if (everything.filterKey !== filterKey || everything.total !== total || everything.fingerprint !== fingerprint || c.count !== total
      || everything.loaded !== rows.length || !allPicked) {
      setEverything(null);
      return;
    }
    sending.current = true;
    try {
      // The filters of the read on screen, and the count and fingerprint it showed: the server refuses if either no longer holds.
      // Then, when the change reaches past months, the allocations question, from the server's preview of the same body.
      const filter = bulkFilter(query), shown = { count: c.count, fingerprint: everything.fingerprint };
      const done = await reg.askMoves(rows.map((t) => t.id), () => actions.api.previewBulkMoves(matchingBody(filter, shown, c.categoryId)),
        (move) => actions.bulkMatching(filter, shown, c.categoryId, move), () => void actions.refresh());
      if (done && done !== KEPT) { setEverything(null); clearPicks(); }
    } finally {
      sending.current = false;
    }
  }
  changeMatchingRef.current = changeMatching;
  const matching = {
    total, offer: allPicked && total > rows.length && !inert, on: !!everything && allPicked,
    onSelectAll: () => { if (!inert) setEverything({ filterKey, total, fingerprint, loaded: rows.length }); },
    onLoadedOnly: () => { setEverything(null); setConfirming(null); },
    onChooseMatching: (categoryId: string, label: string) => {
      if (everything) setConfirming({ categoryId, label, count: everything.total });
    },
  };
  const openAccount = accounts.find((a) => a.id === filters.accountId && !a.isClosed)?.id ?? '';

  // Checked (SPEC 4.42): takes the AI assistant's marks off the ticked rows. No undo step; the registers and the payees'
  // suggestions (which leave out a category it gave until it is checked) are read again. Once none is left, the filter goes.
  const checking = useRef(false);
  async function checked(list: AllAccountsRow[]) {
    const markIds = list.flatMap((t) => (t.assistantMark ? [t.assistantMark.id] : []));
    if (!markIds.length) { actions.toast('Nothing to check'); return; }
    if (checking.current) { actions.toast('Still checking the last ones'); return; }
    checking.current = true;
    try {
      const r = await actions.api.assistantChecked({ markIds });
      await refreshAfterWrite(qc, writeBudget, [keys.registerAll(writeBudget), keys.payeesAll(writeBudget), keys.payeeList(writeBudget)]);
      // The selection bar, and Checked in it, go with the selection: the focus moves to the page's heading first.
      if (document.activeElement?.closest('.selbar')) focusHome();
      clearPicks();
      actions.toast(`${r.checked} checked`);
      // The refreshed read, from the cache: the page may not have drawn it yet.
      const now = qc.getQueryData<AllAccountsList>(keys.allTransactions(budgetId, latestQuery.current));
      if (latestFilters.current.category === 'assistant' && now?.assistantCount === 0) setFilters({ category: '' });
    } catch (e) {
      actions.toast(errorText(e));
      // Lost or refused, it may have landed: what shows is read again.
      void refreshAfterWrite(qc, writeBudget, [keys.registerAll(writeBudget)]);
    } finally {
      checking.current = false;
    }
  }

  return (
    <div className="col">
      <header className="acct-head">
        <div className="titlerow"><div><h1 tabIndex={-1}>{L.allAccounts}</h1><small>Open accounts, newest first.</small></div></div>
        <FilterBar filters={filters} onChange={(patch) => { if ('search' in patch) setSearchText(patch.search ?? ''); setFilters(patch); }}
          groups={categoryGroups} payees={payees} accounts={accounts} onRefused={actions.toast} loaded={{ categories: categoryList.isSuccess, payees: payeesLoaded }}
          assistantAny={!!head?.assistantCount} />
        {head && mayEdit && <TodoBanner toApprove={head.toApproveCount} toCategorise={head.toCategoriseCount} onlyTodo={filters.attention}
          onToggle={() => setFilters(filters.attention ? { attention: false } : { attention: true, category: '', hideTransfers: false })} />}
        {head && mayEdit && head.assistantCount > 0 && (
          <div className="todo" role="status">
            <span><b>{head.assistantCount}</b> changed by the AI assistant.</span>
            <button type="button" className="btn ghost" onClick={() => setFilters(filters.category === 'assistant' ? { category: '' } : { category: 'assistant', attention: false, hideTransfers: false })}>
              {filters.category === 'assistant' ? 'Show all transactions' : 'Show only these'}
            </button>
          </div>
        )}
        <div className="toolrow">
          {mayEdit && <button type="button" className="btn ic" onClick={reg.startAdding}><AddIcon />Add transaction</button>}
          <UndoButtons controls={reg.undo} />
          <span className="right">
            {head && (
              <span className="countline" role="status">
                <b>{total.toLocaleString('en-AU')}</b> transaction{total === 1 ? '' : 's'} · <b>{formatMoney(head.outCents)}</b> out · <b>{formatMoney(head.inCents)}</b> in
              </span>
            )}
            <input ref={searchRef} type="search" placeholder="Search" value={searchText} aria-label="Search"
              onChange={(e) => setSearchText(e.target.value)} />
            {/* The account register offers this in its Filter window; All accounts has none, so it sits here while a width differs. */}
            {columns.changed && <button type="button" className="btn ghost" onClick={() => columns.reset()}>Reset columns</button>}
          </span>
        </div>
      </header>
      <section className="pane reg" aria-label="Transactions">
        {/* A refusal (a filter it cannot read or does not know) or a read that failed (a bigger one, or the refresh after a
            write), in the server's words, above the list where it is seen; Try again asks for the same read again. */}
        {list.error && (
          <p className="pane pad"><span role="alert">{list.error.message}</span>{' '}
            <button type="button" className="btn ghost" onClick={() => void list.refetch()}>Try again</button></p>
        )}
        {deleting
          ? <DeleteBar list={deleting.list} skipped={deleting.skipped} payeeOf={(t) => payeeText(t, accountName, accountGroup)}
            onYes={() => void reg.confirmDelete()} onKeep={reg.keepDelete} />
          : confirming
            ? <ChangeMatchingBar count={confirming.count} label={confirming.label} income={confirming.categoryId === UNALLOCATED_OPTION} onYes={() => void changeMatching()} onKeep={() => setConfirming(null)} />
            : <>
              {reg.unlockAsk && <UnlockBar title={reg.unlockAsk.title} yes={reg.unlockAsk.yes} words={reg.unlockAsk.words} onYes={reg.confirmUnlock} onKeep={reg.keepUnlock} />}
              {reg.moveAsk && <MoveAllocationsBar moves={reg.moveAsk.moves} onYes={() => reg.answerMoves(true)} onNo={() => reg.answerMoves(false)} onCancel={reg.cancelMoves} />}
              {/* Kept, out of sight, while a question about its change of category asks, so its chosen category survives Keep. */}
              {mayEdit && <ManySelectionBar ref={bulkRef} picked={reg.pickedRows} onClear={() => reg.setPicked(new Set())} onDelete={reg.askDelete} onSetCategory={reg.setCategoryOf}
                onChecked={filters.category === 'assistant' ? (list) => void checked(list) : undefined}
                actions={actions} groups={categoryGroups} options={pickable} inert={inert} matching={matching} hidden={!!reg.unlockAsk || !!reg.moveAsk} />}
            </>}
        <div className="scroll" ref={scrollRef} onScroll={onScroll} aria-busy={list.isFetching || undefined}>
          <table className={['allacc', !mayEdit && 'viewing', inert && 'inert'].filter(Boolean).join(' ')} style={columnStyle(columns.widths, false, 'all') as CSSProperties}>
            <thead>
              <tr>
                <th>{mayEdit && <input type="checkbox" checked={reg.allPicked} aria-label={reg.allPicked ? 'Clear the selection' : `Select all ${rows.length} shown`} onChange={reg.pickAll} />}</th><th className="mk"></th>
                <th>Date{grip('date')}</th><th>Account{grip('account')}</th><th>Payee{grip('payee')}</th><th>{L.category}{grip('category')}</th><th className="hide-s">Note</th>
                <th className="num">Out{grip('out')}</th><th className="num">In{grip('in')}</th>
                <th><span className="sr-only">State</span></th>
              </tr>
            </thead>
            <tbody>
              {adding && mayEdit && (
                <EntryRow layout="all" inert={inert} inertNote={fallback ? WAITING_NOTE : undefined} accountId={template?.accountId ?? openAccount} accounts={accounts} groups={categoryGroups} options={options} actions={actions}
                  template={template ?? undefined} focusField={template ? 'date' : null}
                  onDone={(created) => { reg.setAdding(false); reg.setTemplate(null); if (created) reg.setCur(created.id); }} />
              )}
              {rows.map((t) => editing === t.id && mayEdit ? (
                <EntryRow key={t.id} layout="all" inert={inert} inertNote={fallback ? WAITING_NOTE : undefined} accountId={t.accountId} accounts={accounts} groups={categoryGroups} options={options} actions={actions} transaction={t}
                  focusField={reg.editField} startSplit={reg.editSplit} onDone={() => { reg.setEditing(null); reg.setCur(t.id); }}
                  onLocked={(words, send, onKeep) => reg.askUnlockSave(t.id, words, send, onKeep)} onLockedGone={() => reg.dropUnlockSave(t.id)} />
              ) : (
                  <TransactionRow key={t.id} mayEdit={mayEdit} layout="all" inert={inert} t={reg.shown(t)} current={cur === t.id} picked={picked.has(t.id)} accountName={accountName} accountGroup={accountGroup} groups={categoryGroups} pickable={pickable} nameOf={nameOf}
                    onRow={() => reg.select(t.id)} onRowClick={(field) => reg.rowClick(t, field)} onPick={(shift) => reg.pick(t.id, shift)} onTick={() => reg.tick(t)}
                    onCategory={(value, label) => reg.pickCategory(t, value, label)} onEdit={() => reg.edit(t)} onMenu={(e) => reg.rowMenu(t, e)} onMatch={(e) => reg.matchMenu(t, e)} />
              ))}
              {more && (
                <tr className="more"><td colSpan={2}></td><td colSpan={8}><small>{capped
                  ? `Showing the first ${MAX_ROWS.toLocaleString('en-AU')}. Filter to see older ones.` : ''}</small></td></tr>
              )}
              {head && !rows.length && <tr className="more"><td colSpan={2}></td><td colSpan={8}><small>Nothing matches these filters.</small></td></tr>}
            </tbody>
          </table>
          {list.isPending && <p className="pane pad" aria-busy="true">Loading transactions</p>}
        </div>
        <KeysLegend mayEdit={mayEdit} editing={adding || editing !== null} layout="all" />
      </section>
      {menu && mayEdit && (
        <RowMenu list={menu.list} label={menu.list[0] ? actions.about(menu.list[0]) : ''} x={menu.x} y={menu.y} only={menu.only} changeCategory
          onAction={(go) => reg.menuAction(go, changeCategory)} onRefused={(why) => actions.toast(why)} onClose={reg.closeMenu} />
      )}
    </div>
  );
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
        .
      </span>
      <button type="button" className="btn ghost" onClick={onToggle}>{onlyTodo ? 'Show all transactions' : 'Show only these'}</button>
    </div>
  );
}
