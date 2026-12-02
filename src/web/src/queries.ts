import { useEffect } from 'react';
import { useInfiniteQuery, useQuery, useQueryClient, type InfiniteData, type Query, type QueryKey } from '@tanstack/react-query';
import { api } from './api';
import { useUndoHistory } from './shell/UndoProvider';
import type { AllAccountsList, AllAccountsQuery, IsoMonth, Mode, RegisterQuery, Scale } from './api/types';

/**
 * Query keys. Instance data has short keys; every key of one budget's data starts `['b', budgetId, ...]` (SPEC 4.10),
 * so a whole budget can be refreshed or dropped at once and two budgets never share a cache entry.
 */
export const keys = {
  authConfig: ['auth-config'] as const,
  me: ['me'] as const,
  users: ['users'] as const,
  invites: ['invites'] as const,
  signInSettings: ['sign-in-settings'] as const,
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
  register: (budgetId: string, accountId: string, q: RegisterQuery) => ['b', budgetId, 'register', accountId, q] as const,
  registerAll: (budgetId: string) => ['b', budgetId, 'register'] as const,
  /** All accounts' list for its filters (no offset: the pages are one entry). Under 'register', so every register refresh reaches it. */
  allTransactions: (budgetId: string, q: Omit<AllAccountsQuery, 'offset'>) => ['b', budgetId, 'register', 'all', q] as const,
  categoryTransactions: (budgetId: string, id: string) => ['b', budgetId, 'category-transactions', id] as const,
  categoryTransactionsAll: (budgetId: string) => ['b', budgetId, 'category-transactions'] as const,
  valuations: (budgetId: string, accountId: string) => ['b', budgetId, 'valuations', accountId] as const,
  payees: (budgetId: string, query: string) => ['b', budgetId, 'payees', query] as const,
  /** Every payee suggestion lookup of one budget (the register's), whatever its query. */
  payeesAll: (budgetId: string) => ['b', budgetId, 'payees'] as const,
  /** Budget settings' payee table (GET /payees/all). Not under 'payees', where a lookup for "all" would share its key. */
  payeeList: (budgetId: string) => ['b', budgetId, 'payee-list'] as const,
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
export const useMe = () => useQuery({ queryKey: keys.me, queryFn: () => api.getMe(), retry: false });
/** The budgets the signed-in person may see, by name. */
export const useBudgets = () => useQuery({ queryKey: keys.budgets, queryFn: () => api.listBudgets() });

export const useAccounts = (b: string) => useQuery({ queryKey: keys.accounts(b), queryFn: () => api.forBudget(b).listAccounts() });
export const useCategories = (b: string) => useQuery({ queryKey: keys.categories(b), queryFn: () => api.forBudget(b).listCategories() });
export const useScheduledItems = (b: string) => useQuery({ queryKey: keys.scheduled(b), queryFn: () => api.forBudget(b).listScheduledItems() });
export const useSettings = (b: string) => useQuery({ queryKey: keys.settings(b), queryFn: () => api.forBudget(b).getSettings() });
export const useBudget = (b: string, month: IsoMonth, scale: Scale, mode: Mode) =>
  useQuery({ queryKey: keys.budget(b, month, scale, mode), queryFn: () => api.forBudget(b).getBudget(month, scale, mode), placeholderData: sameBudgetPlaceholder(b) });
export const useRunway = (b: string, month: IsoMonth, scale: Scale) =>
  useQuery({ queryKey: keys.runway(b, month, scale), queryFn: () => api.forBudget(b).getRunway(month, scale), placeholderData: sameBudgetPlaceholder(b) });
export const useRegister = (b: string, accountId: string, q: RegisterQuery) =>
  useQuery({ queryKey: keys.register(b, accountId, q), queryFn: () => api.forBudget(b).getRegister(accountId, q), placeholderData: sameBudgetPlaceholder(b) });
/**
 * All accounts' pages (SPEC 4.4), loaded one after another from `nextOffset`. A refresh reads every loaded page again, so
 * the rows on screen stay while it does; a change of filters keeps the previous list on screen while the new one loads.
 */
export const useAllTransactions = (b: string, q: Omit<AllAccountsQuery, 'offset'>) =>
  useInfiniteQuery({
    queryKey: keys.allTransactions(b, q),
    queryFn: ({ pageParam }) => api.forBudget(b).listAllTransactions({ ...q, offset: pageParam }),
    initialPageParam: 0,
    getNextPageParam: (last: AllAccountsList) => last.nextOffset ?? undefined,
    placeholderData: (previous: InfiniteData<AllAccountsList, number> | undefined, previousQuery) =>
      previousQuery?.queryKey[0] === 'b' && previousQuery.queryKey[1] === b ? previous : undefined,
  });
export const useCategoryTransactions = (b: string, id: string) =>
  useQuery({ queryKey: keys.categoryTransactions(b, id), queryFn: () => api.forBudget(b).categoryTransactions(id, 5) });
export const useValuations = (b: string, accountId: string) =>
  useQuery({ queryKey: keys.valuations(b, accountId), queryFn: () => api.forBudget(b).listValuations(accountId) });

/** After a change to money in a budget: balances, the register, the budget and category spending may all move. */
export function useInvalidateMoney() {
  const qc = useQueryClient();
  return (budgetId: string) => Promise.all([
    qc.invalidateQueries({ queryKey: keys.accounts(budgetId) }),
    qc.invalidateQueries({ queryKey: keys.registerAll(budgetId) }),
    qc.invalidateQueries({ queryKey: keys.budgetAll(budgetId) }),
    qc.invalidateQueries({ queryKey: keys.categoryTransactionsAll(budgetId) }),
    // A transaction may have used, made or stopped using a payee: its count and suggestion change.
    qc.invalidateQueries({ queryKey: keys.payeeList(budgetId) }),
    qc.invalidateQueries({ queryKey: keys.payeesAll(budgetId) }),
  ]);
}

/** After a change to categories, needs, bills or pay in a budget: the tree, the items and every budget figure. */
export function useInvalidatePlan() {
  const qc = useQueryClient();
  return (budgetId: string) => Promise.all([
    qc.invalidateQueries({ queryKey: keys.categories(budgetId) }),
    qc.invalidateQueries({ queryKey: keys.scheduled(budgetId) }),
    qc.invalidateQueries({ queryKey: keys.budgetAll(budgetId) }),
    qc.invalidateQueries({ queryKey: keys.registerAll(budgetId) }),
  ]);
}

/**
 * After a payee is renamed, merged, deleted, loses a name or changes its suggestion (SPEC 4.12): the payee table, the
 * register's suggestions, and every row that shows a payee's name, in that budget only.
 */
export function useInvalidatePayees() {
  const qc = useQueryClient();
  return (budgetId: string) => Promise.all([
    qc.invalidateQueries({ queryKey: keys.payeeList(budgetId) }),
    qc.invalidateQueries({ queryKey: keys.payeesAll(budgetId) }),
    qc.invalidateQueries({ queryKey: keys.registerAll(budgetId) }),
    qc.invalidateQueries({ queryKey: keys.categoryTransactionsAll(budgetId) }),
    qc.invalidateQueries({ queryKey: keys.budgetAll(budgetId) }),
  ]);
}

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
