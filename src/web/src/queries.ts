import { useEffect } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from './api';
import type { IsoMonth, Mode, RegisterQuery, Scale } from './api/types';

export const keys = {
  authConfig: ['auth-config'] as const,
  me: ['me'] as const,
  accounts: ['accounts'] as const,
  categories: ['categories'] as const,
  scheduled: ['scheduled-items'] as const,
  settings: ['settings'] as const,
  users: ['users'] as const,
  invites: ['invites'] as const,
  signInSettings: ['sign-in-settings'] as const,
  budget: (month: IsoMonth, scale: Scale, mode: Mode) => ['budget', month, scale, mode] as const,
  budgetAll: ['budget'] as const,
  /** Under the budget key, so anything that refreshes the budget refreshes the runway too. */
  runway: (month: IsoMonth, scale: Scale) => ['budget', 'runway', month, scale] as const,
  register: (accountId: string, q: RegisterQuery) => ['register', accountId, q] as const,
  registerAll: ['register'] as const,
  categoryTransactions: (id: string) => ['category-transactions', id] as const,
  categoryTransactionsAll: ['category-transactions'] as const,
  valuations: (accountId: string) => ['valuations', accountId] as const,
};

export const useAuthConfig = () => useQuery({ queryKey: keys.authConfig, queryFn: () => api.getAuthConfig(), staleTime: Infinity });
export const useMe = () => useQuery({ queryKey: keys.me, queryFn: () => api.getMe(), retry: false });
export const useAccounts = () => useQuery({ queryKey: keys.accounts, queryFn: () => api.listAccounts() });
export const useCategories = () => useQuery({ queryKey: keys.categories, queryFn: () => api.listCategories() });
export const useScheduledItems = () => useQuery({ queryKey: keys.scheduled, queryFn: () => api.listScheduledItems() });
export const useSettings = () => useQuery({ queryKey: keys.settings, queryFn: () => api.getSettings() });
export const useBudget = (month: IsoMonth, scale: Scale, mode: Mode) =>
  useQuery({ queryKey: keys.budget(month, scale, mode), queryFn: () => api.getBudget(month, scale, mode), placeholderData: (prev) => prev });
export const useRunway = (month: IsoMonth, scale: Scale) =>
  useQuery({ queryKey: keys.runway(month, scale), queryFn: () => api.getRunway(month, scale), placeholderData: (prev) => prev });
export const useRegister = (accountId: string, q: RegisterQuery) =>
  useQuery({ queryKey: keys.register(accountId, q), queryFn: () => api.getRegister(accountId, q), placeholderData: (prev) => prev });
export const useCategoryTransactions = (id: string) =>
  useQuery({ queryKey: keys.categoryTransactions(id), queryFn: () => api.categoryTransactions(id, 5) });
export const useValuations = (accountId: string) =>
  useQuery({ queryKey: keys.valuations(accountId), queryFn: () => api.listValuations(accountId) });

/** After a change to money: balances, the register, the budget and category spending may all move. */
export function useInvalidateMoney() {
  const qc = useQueryClient();
  return () => Promise.all([
    qc.invalidateQueries({ queryKey: keys.accounts }),
    qc.invalidateQueries({ queryKey: keys.registerAll }),
    qc.invalidateQueries({ queryKey: keys.budgetAll }),
    qc.invalidateQueries({ queryKey: keys.categoryTransactionsAll }),
  ]);
}

/** After a change to categories, needs, bills or pay: the tree, the items and every budget figure. */
export function useInvalidatePlan() {
  const qc = useQueryClient();
  return () => Promise.all([
    qc.invalidateQueries({ queryKey: keys.categories }),
    qc.invalidateQueries({ queryKey: keys.scheduled }),
    qc.invalidateQueries({ queryKey: keys.budgetAll }),
    qc.invalidateQueries({ queryKey: keys.registerAll }),
  ]);
}

/** The browser tab shows the configured app name. */
export function useDocumentTitle() {
  const { data } = useAuthConfig();
  useEffect(() => {
    if (data?.appName) document.title = data.appName;
  }, [data?.appName]);
}
