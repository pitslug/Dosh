import { useEffect } from 'react';
import { useQuery, useQueryClient, type Query, type QueryClient, type QueryKey } from '@tanstack/react-query';
import { api } from './api';
import { useUndoHistory } from './shell/UndoProvider';
import type { AllAccountsQuery, BudgetMonth, IsoMonth, Mode, RegisterQuery, ReportFilters, ReportTab, Scale } from './api/types';

/**
 * Query keys. Instance data has short keys; every key of one budget's data starts `['b', budgetId, ...]` (SPEC 4.10),
 * so a whole budget can be refreshed or dropped at once and two budgets never share a cache entry.
 */
export const keys = {
  authConfig: ['auth-config'] as const,
  version: ['version'] as const,
  me: ['me'] as const,
  users: ['users'] as const,
  invites: ['invites'] as const,
  signInSettings: ['sign-in-settings'] as const,
  /** The admin bank feed read (docs/SPEC.md 4.17). */
  bankFeed: ['bank-feed'] as const,
  budgets: ['budgets'] as const,

  /** Everything cached for one budget. */
  b: (budgetId: string) => ['b', budgetId] as const,
  accounts: (budgetId: string) => ['b', budgetId, 'accounts'] as const,
  categories: (budgetId: string) => ['b', budgetId, 'categories'] as const,
  scheduled: (budgetId: string) => ['b', budgetId, 'scheduled-items'] as const,
  settings: (budgetId: string) => ['b', budgetId, 'settings'] as const,
  budget: (budgetId: string, month: IsoMonth, scale: Scale, mode: Mode) => ['b', budgetId, 'budget', month, scale, mode] as const,
  budgetAll: (budgetId: string) => ['b', budgetId, 'budget'] as const,
  /** Under the budget key, so anything that refreshes the budget refreshes the runway too. */
  runway: (budgetId: string, month: IsoMonth, scale: Scale) => ['b', budgetId, 'budget', 'runway', month, scale] as const,
  /** A category's moves list in a month. Under the budget key, so every allocation write's refresh reaches it. */
  moves: (budgetId: string, month: IsoMonth, categoryId: string) => ['b', budgetId, 'budget', 'moves', month, categoryId] as const,
  movesAll: (budgetId: string) => ['b', budgetId, 'budget', 'moves'] as const,
  register: (budgetId: string, accountId: string, q: RegisterQuery) => ['b', budgetId, 'register', accountId, q] as const,
  registerAll: (budgetId: string) => ['b', budgetId, 'register'] as const,
  /** All accounts' one read, for its filters and row count. Under 'register', so every register refresh reaches it. */
  allTransactions: (budgetId: string, q: AllAccountsQuery) => ['b', budgetId, 'register', 'all', q] as const,
  categoryTransactions: (budgetId: string, id: string) => ['b', budgetId, 'category-transactions', id] as const,
  categoryTransactionsAll: (budgetId: string) => ['b', budgetId, 'category-transactions'] as const,
  /** A loan's rates (SPEC 4.25). */
  loanRates: (budgetId: string, accountId: string) => ['b', budgetId, 'loan-rates', accountId] as const,
  valuations: (budgetId: string, accountId: string) => ['b', budgetId, 'valuations', accountId] as const,
  payees: (budgetId: string, query: string) => ['b', budgetId, 'payees', query] as const,
  /** Every payee suggestion lookup of one budget (the register's), whatever its query. */
  payeesAll: (budgetId: string) => ['b', budgetId, 'payees'] as const,
  /** Budget settings' payee table (GET /payees/all). Not under 'payees', where a lookup for "all" would share its key. */
  payeeList: (budgetId: string) => ['b', budgetId, 'payee-list'] as const,
  /** Bank feed connections (docs/SPEC.md 4.18, admin). */
  bankConnections: (budgetId: string) => ['b', budgetId, 'bank-feed', 'connections'] as const,
  /** The unlinked bank accounts of working connections, read live (admin). */
  bankAccounts: (budgetId: string) => ['b', budgetId, 'bank-feed', 'bank-accounts'] as const,
  /** The AI assistant's key as the settings page shows it (SPEC 4.40, admin); never the key itself. */
  assistant: (budgetId: string) => ['b', budgetId, 'assistant'] as const,
  /** The loan simulator's saved scenarios (SPEC 4.27). */
  loanScenarios: (budgetId: string) => ['b', budgetId, 'loan-scenarios'] as const,
  /** A report read (SPEC 4.28), by tab and the filters sent. */
  report: (budgetId: string, tab: ReportTab, filters: ReportFilters) => ['b', budgetId, 'reports', tab, filters] as const,
  /**
   * Every report read of one budget, whatever its tab and filters: in the stale list of every write that can change a report's
   * figures or names (money, categories, payees, accounts, valuations).
   */
  reportsAll: (budgetId: string) => ['b', budgetId, 'reports'] as const,
  /** Everything bank feed of one budget. */
  bankFeedAll: (budgetId: string) => ['b', budgetId, 'bank-feed'] as const,
};

/**
 * Keeps the previous query's data on screen while the next loads, but only when that query was for the same budget:
 * after switching budgets the page shows its loading state, never the other budget's figures.
 */
export function sameBudgetPlaceholder<T>(budgetId: string) {
  return (previous: T | undefined, previousQuery: Query<T, Error, T, QueryKey> | undefined): T | undefined =>
    previousQuery?.queryKey[0] === 'b' && previousQuery.queryKey[1] === budgetId ? previous : undefined;
}

export const useAuthConfig = () => useQuery({ queryKey: keys.authConfig, queryFn: () => api.getAuthConfig(), staleTime: Infinity });
/**
 * The running version (SPEC 4.16): read once and kept for the life of the page, never refreshed or dropped. A new image
 * shows after a reload.
 */
export const useVersion = () => useQuery({ queryKey: keys.version, queryFn: () => api.getVersion(), staleTime: Infinity, gcTime: Infinity });
export const useMe = () => useQuery({ queryKey: keys.me, queryFn: () => api.getMe(), retry: false });
/** The budgets the signed-in person may see, by name. */
export const budgetsQuery = { queryKey: keys.budgets, queryFn: () => api.listBudgets() };
export const useBudgets = () => useQuery(budgetsQuery);

export const useAccounts = (b: string) => useQuery({ queryKey: keys.accounts(b), queryFn: () => api.forBudget(b).listAccounts() });
export const useAssistant = (b: string) => useQuery({ queryKey: keys.assistant(b), queryFn: () => api.forBudget(b).getAssistant() });
export const useBankConnections = (b: string, enabled = true) =>
  useQuery({ queryKey: keys.bankConnections(b), queryFn: () => api.forBudget(b).listBankConnections(), enabled });
/**
 * The bank accounts, read live from openfeed. `waitForAccounts`: just back from a connect, openfeed may not list the new
 * grant's accounts yet (docs/SPEC.md 4.18 "Web client"), so while the list answers empty it is read again every 3 seconds;
 * a refused read stops that. The caller bounds how long it waits by switching this off.
 */
export const BANK_ACCOUNTS_REREAD_MS = 3000;
export const useBankAccounts = (b: string, enabled = true, waitForAccounts = false) =>
  useQuery({
    queryKey: keys.bankAccounts(b), queryFn: () => api.forBudget(b).listBankAccounts(), enabled,
    refetchInterval: (q) => (waitForAccounts && q.state.data?.length === 0 && q.state.status !== 'error' ? BANK_ACCOUNTS_REREAD_MS : false),
  });
export const useLoanRates = (b: string, accountId: string) =>
  useQuery({ queryKey: keys.loanRates(b, accountId), queryFn: () => api.forBudget(b).listLoanRates(accountId) });
export const useCategories = (b: string) => useQuery({ queryKey: keys.categories(b), queryFn: () => api.forBudget(b).listCategories() });
export const useScheduledItems = (b: string) => useQuery({ queryKey: keys.scheduled(b), queryFn: () => api.forBudget(b).listScheduledItems() });
export const useSettings = (b: string) => useQuery({ queryKey: keys.settings(b), queryFn: () => api.forBudget(b).getSettings() });
export const useBudget = (b: string, month: IsoMonth, scale: Scale, mode: Mode) =>
  useQuery({ queryKey: keys.budget(b, month, scale, mode), queryFn: () => api.forBudget(b).getBudget(month, scale, mode), placeholderData: sameBudgetPlaceholder(b) });
export const useRunway = (b: string, month: IsoMonth, scale: Scale) =>
  useQuery({ queryKey: keys.runway(b, month, scale), queryFn: () => api.forBudget(b).getRunway(month, scale), placeholderData: sameBudgetPlaceholder(b) });
/** How long an account's rows, as its stored filter reads them, stay in memory once no page shows them (SPEC 4.26). */
export const REGISTER_KEPT_MS = 30 * 60_000;
/** One account's register read: its page's, and the quiet one made before its page opens (`useReadAhead`). A cancelled one stops downloading. */
export const registerQuery = (b: string, accountId: string, q: RegisterQuery) =>
  ({ queryKey: keys.register(b, accountId, q), queryFn: ({ signal }: { signal: AbortSignal }) => api.forBudget(b).getRegister(accountId, q, signal) });
/** `kept`: the filter is the account's stored one, so its rows stay in memory (`REGISTER_KEPT_MS`). */
export const useRegister = (b: string, accountId: string, q: RegisterQuery, kept = false) =>
  useQuery({ ...registerQuery(b, accountId, q), ...(kept && { gcTime: REGISTER_KEPT_MS }), placeholderData: sameBudgetPlaceholder(b) });
/**
 * All accounts' one read (SPEC 4.4): the first `limit` rows for its filters. A bigger count, or other filters, is another
 * key; the rows on screen stay as placeholder data only until its read lands.
 */
export const allTransactionsQuery = (b: string, q: AllAccountsQuery) =>
  ({ queryKey: keys.allTransactions(b, q), queryFn: () => api.forBudget(b).listAllTransactions(q) });
export const useAllTransactions = (b: string, q: AllAccountsQuery) =>
  useQuery({ ...allTransactionsQuery(b, q), placeholderData: sameBudgetPlaceholder(b) });
export const useCategoryTransactions = (b: string, id: string) =>
  useQuery({ queryKey: keys.categoryTransactions(b, id), queryFn: () => api.forBudget(b).categoryTransactions(id, 5) });
/**
 * A category's moves list (SPEC 4.6, "Changes this month"). No placeholder data: another category's or month's lines are
 * never shown under this one's heading while it loads.
 */
export const useCategoryMoves = (b: string, month: IsoMonth, categoryId: string) =>
  useQuery({ queryKey: keys.moves(b, month, categoryId), queryFn: () => api.forBudget(b).categoryMoves(month, categoryId) });
/** A tracking account's history (SPEC 4.29): the one read of it, for its page and for the simulator's property. */
export const valuationsQuery = (b: string, accountId: string) =>
  ({ queryKey: keys.valuations(b, accountId), queryFn: () => api.forBudget(b).getValuations(accountId) });
export const useValuations = (b: string, accountId: string | null) =>
  useQuery({ ...valuationsQuery(b, accountId ?? ''), enabled: accountId !== null && accountId !== '' });

/** Each budget's latest refresh after a write, by query client: its number and the promise that ends when it lands. */
const refreshes = new WeakMap<QueryClient, Map<string, { generation: number; done: Promise<unknown> }>>();

/**
 * The one way data is refreshed after a write (owner, 3 December 2026), for the registers, the moves list and the budget
 * page alike. First every read still running under a key in `stale` is cancelled, so a read begun before the write can
 * neither be joined by the refresh nor land afterwards as if current: a cancelled read goes back to its state before it
 * began (`revert`: its data, or none, never an error), and the invalidation that follows reads an active key again from
 * the start. (TanStack joins, never restarts, a read in flight that has no data yet, such as a month never shown before.)
 * Then `answer` runs, if given: a write that answers with what now stands (the budget page's month, `useAllocate`,
 * `useMove`, `useFundPeriod`) puts it into the cache there, after the cancel, so no revert can put back figures from
 * before the write. Then `stale` is invalidated and its active reads awaited; the answer stays on screen meanwhile.
 *
 * The wait ends only when the LATEST refresh for the budget has landed: a later write's refresh cancels this one's reads
 * part way, so this one then waits for that one (a per-budget refresh generation), and a row never opens on rows from
 * before a write.
 */
export async function refreshAfterWrite(qc: QueryClient, budgetId: string, stale: readonly QueryKey[], answer?: () => void): Promise<void> {
  const byBudget = refreshes.get(qc) ?? new Map<string, { generation: number; done: Promise<unknown> }>();
  refreshes.set(qc, byBudget);
  const generation = (byBudget.get(budgetId)?.generation ?? 0) + 1;
  const done = (async () => {
    await Promise.all(stale.map((queryKey) => qc.cancelQueries({ queryKey })));
    answer?.();
    await Promise.all(stale.map((queryKey) => qc.invalidateQueries({ queryKey })));
  })();
  byBudget.set(budgetId, { generation, done });
  await done;
  for (let seen = generation; ;) {
    const latest = byBudget.get(budgetId);
    if (!latest || latest.generation === seen) return;
    seen = latest.generation;
    await latest.done;
  }
}

/**
 * After a change to money in a budget: balances, the register, the budget and category spending may all move. A write
 * that answers with the month as it now stands passes `month`: it goes into the cache after the cancel and before the
 * refresh (`refreshAfterWrite`), with its undo step id kept out, as a GET's would be (undo history lives only in
 * UndoProvider).
 */
export function useInvalidateMoney() {
  const qc = useQueryClient();
  return (budgetId: string, month?: BudgetMonth) => refreshAfterWrite(qc, budgetId, [
    keys.accounts(budgetId), keys.registerAll(budgetId), keys.budgetAll(budgetId), keys.categoryTransactionsAll(budgetId),
    // A transaction may have used, made or stopped using a payee: its count and suggestion change.
    keys.payeeList(budgetId), keys.payeesAll(budgetId),
    // Income, spending and balances in the reports.
    keys.reportsAll(budgetId),
  ], month && (() => qc.setQueryData(keys.budget(month.budgetId, month.month, month.scale, month.mode), { ...month, undoStepId: null })));
}

/**
 * After a hide (SPEC 4.6, "Hide"): every money figure, as after an allocation, and the categories, whose hidden flag
 * changed. Not the reports: a hide writes only allocations and the hidden flag, and the reports read neither (hidden
 * categories count like any other, SPEC 4.28). The hide's answer (`month`) goes in after the reads still running are
 * cancelled, so a read begun before the hide never lands as current.
 */
export function useInvalidateHidden() {
  const qc = useQueryClient();
  return (budgetId: string, month?: BudgetMonth) => refreshAfterWrite(qc, budgetId, [
    keys.accounts(budgetId), keys.registerAll(budgetId), keys.budgetAll(budgetId), keys.categoryTransactionsAll(budgetId), keys.categories(budgetId),
  ], month && (() => qc.setQueryData(keys.budget(month.budgetId, month.month, month.scale, month.mode), { ...month, undoStepId: null })));
}

/**
 * After a category merge (SPEC 4.9, "Merging a category"): the tree and needs, every budget figure, every row that names a
 * category, and the payees whose remembered category moved.
 */
export function useInvalidateMerge() {
  const qc = useQueryClient();
  return (budgetId: string) => refreshAfterWrite(qc, budgetId, [
    keys.categories(budgetId), keys.scheduled(budgetId), keys.budgetAll(budgetId), keys.registerAll(budgetId), keys.categoryTransactionsAll(budgetId),
    keys.payeeList(budgetId), keys.payeesAll(budgetId), keys.reportsAll(budgetId),
  ]);
}
/**
 * After a change to categories, needs, bills or pay in a budget: the tree, the items and every budget figure, and the
 * reports, which show categories by name under their group and parent.
 */
export function useInvalidatePlan() {
  const qc = useQueryClient();
  return (budgetId: string) => refreshAfterWrite(qc, budgetId, [keys.categories(budgetId), keys.scheduled(budgetId), keys.budgetAll(budgetId), keys.registerAll(budgetId),
    keys.reportsAll(budgetId)]);
}

/**
 * After a payee is renamed, merged, deleted, loses a name or changes its suggestion (SPEC 4.12): the payee table, the
 * register's suggestions, and every row that shows a payee's name, in that budget only.
 */
export function useInvalidatePayees() {
  const qc = useQueryClient();
  return (budgetId: string) => refreshAfterWrite(qc, budgetId, [
    keys.payeeList(budgetId), keys.payeesAll(budgetId), keys.registerAll(budgetId), keys.categoryTransactionsAll(budgetId), keys.budgetAll(budgetId),
    keys.reportsAll(budgetId),
  ]);
}

/**
 * Whether a register's rows are inert (owner, 3 December 2026): only while they are borrowed from another read as this
 * one loads (placeholder data). A key's own rows, cached or being read again, stay live: an open row diffs against the
 * row it opened from, so rows from a cache can show old figures for a moment but never revert a change.
 */
export const rowsInert = (r: { isPlaceholderData: boolean }): boolean => r.isPlaceholderData;

/**
 * After the signed-in person's own rights or own budgets change: the budget list is read again and every budget's cached
 * data is dropped, so nothing they may no longer see stays on screen or in the menu (SPEC 4.10).
 */
export function useOwnBudgetsChanged() {
  const qc = useQueryClient();
  const undo = useUndoHistory();
  return () => {
    // Undo history too: a step on a budget they can no longer see must not stay on a button.
    undo.clear();
    qc.removeQueries({ queryKey: ['b'] });
    return qc.invalidateQueries({ queryKey: keys.budgets });
  };
}

/** The browser tab shows the configured app name. */
export function useDocumentTitle() {
  const { data } = useAuthConfig();
  useEffect(() => {
    if (data?.appName) document.title = data.appName;
  }, [data?.appName]);
}
