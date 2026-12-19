// Several budgets in one instance (SPEC 4.10): where each budget's pages live, which budget `/` opens, and the
// browser storage keys that belong to one budget.
import type { Budget, ReportTab } from '../api/types';

/**
 * The pages of one budget: `/b/{id}/budget`, `/b/{id}/accounts`, `/b/{id}/accounts/{accountId}` and the budget's own
 * settings, `/b/{id}/settings`.
 */
export type BudgetPage = 'budget' | 'accounts' | 'settings' | 'loan-simulator' | 'reports';

export const budgetPath = (budgetId: string, page: BudgetPage = 'budget'): string => `/b/${encodeURIComponent(budgetId)}/${page}`;
export const accountPath = (budgetId: string, accountId: string): string =>
  `${budgetPath(budgetId, 'accounts')}/${encodeURIComponent(accountId)}`;
/** All accounts (owner, 2 December 2026): one register across every open account. Account ids are never `all`. */
export const ALL_ACCOUNTS_SEGMENT = 'all';
export const allAccountsPath = (budgetId: string): string => `${budgetPath(budgetId, 'accounts')}/${ALL_ACCOUNTS_SEGMENT}`;
/**
 * A budget's own settings page. Its categories, income and payees are windows over any page (owner, 2 December 2026),
 * opened in place, with no address of their own.
 */
export const budgetSettingsPath = (budgetId: string): string => budgetPath(budgetId, 'settings');

/**
 * The loan simulator (SPEC 4.27). With `fromLoanId` (Simulate on a loan's page) it starts from that loan as an unsaved
 * scenario; the page then takes the id out of the address, so a reload starts from the picker.
 */
export const loanSimulatorPath = (budgetId: string, fromLoanId?: string): string =>
  budgetPath(budgetId, 'loan-simulator') + (fromLoanId ? `?loan=${encodeURIComponent(fromLoanId)}` : '');

/** The reports' tabs (SPEC 4.28), in the page's order; the first, Net worth, is the default (owner, 14 December 2026). */
export const REPORT_TABS = ['net-worth', 'profit-loss', 'spending', 'balances'] as const satisfies readonly ReportTab[];
/** What `/reports`, the top bar link and a budget switch open: always the first tab, never named apart from the list. */
export const DEFAULT_REPORT_TAB: ReportTab = REPORT_TABS[0];
export const isReportTab = (s: string | undefined): s is ReportTab => REPORT_TABS.includes(s as ReportTab);
/** The reports (SPEC 4.28): one tab, with its filters in `search` (`?range=...`, the API's own names) when given. */
export const reportsPath = (budgetId: string, tab: ReportTab, search = ''): string => `${budgetPath(budgetId, 'reports')}/${tab}${search}`;

/** Where the last-opened budget's id is kept in this browser. */
export const LAST_BUDGET_KEY = 'last-budget';

function storage(): Storage | null {
  try { return window.localStorage; } catch { return null; }
}

export function lastBudget(): string | null {
  try { return storage()?.getItem(LAST_BUDGET_KEY) ?? null; } catch { return null; }
}

export function rememberBudget(budgetId: string): void {
  try { storage()?.setItem(LAST_BUDGET_KEY, budgetId); } catch { /* private mode */ }
}

/** Forgets `budgetId` as the last-opened budget, leaving any other remembered budget alone. */
export function forgetBudget(budgetId: string): void {
  try { if (storage()?.getItem(LAST_BUDGET_KEY) === budgetId) storage()?.removeItem(LAST_BUDGET_KEY); } catch { /* private mode */ }
}

/** The budget `/`, `/budget` and `/accounts` open: the last-opened one if the list still has it, otherwise the first by name. */
export function budgetToOpen(visible: readonly Budget[], last: string | null): Budget | null {
  return visible.find((b) => b.id === last) ?? visible[0] ?? null;
}

/**
 * Switching budgets goes to the same page of the other budget: its Budget page from the Budget page (keeping the
 * month and any other query), its first account from the accounts list, its All accounts from All accounts, its Budget settings from Budget settings, and
 * its Budget page from an account (the account belongs to the old budget) or from anywhere else.
 */
export function switchPath(pathname: string, search: string, toBudgetId: string): string {
  const m = /^\/b\/[^/]+\/(budget|accounts|settings|loan-simulator|reports)(\/[^/]+)?\/?$/.exec(pathname);
  if (m?.[1] === 'budget') return budgetPath(toBudgetId) + search;
  if (m?.[1] === 'accounts' && !m[2]) return budgetPath(toBudgetId, 'accounts');
  // All accounts of the other budget, without the filters: their ids belong to the old budget.
  if (m?.[1] === 'accounts' && m[2] === `/${ALL_ACCOUNTS_SEGMENT}`) return allAccountsPath(toBudgetId);
  if (m?.[1] === 'settings' && !m[2]) return budgetSettingsPath(toBudgetId);
  // The other budget's simulator, from its picker: a loan in the address belongs to the old budget.
  if (m?.[1] === 'loan-simulator' && !m[2]) return loanSimulatorPath(toBudgetId);
  // The other budget's same report, without the filters: account ids and a focus belong to the old budget.
  if (m?.[1] === 'reports') { const t = m[2]?.slice(1); return reportsPath(toBudgetId, isReportTab(t) ? t : DEFAULT_REPORT_TAB); }
  return budgetPath(toBudgetId);
}

/** The budget page a path belongs to, if any. */
export function budgetIdOf(pathname: string): string | null {
  const m = /^\/b\/([^/]+)(\/|$)/.exec(pathname);
  if (!m?.[1]) return null;
  try { return decodeURIComponent(m[1]); } catch { return null; }
}

/**
 * Before several budgets, the views were kept under `budget-view` and `register-view:{accountId}`. Those keys belong
 * to no budget: they are removed, not carried over.
 */
export function dropUnscopedViewKeys(): void {
  try {
    const s = storage();
    if (!s) return;
    const old: string[] = [];
    for (let i = 0; i < s.length; i++) {
      const k = s.key(i);
      if (k === 'budget-view' || (k?.startsWith('register-view:') && k.split(':').length === 2)) old.push(k);
    }
    for (const k of old) s.removeItem(k);
  } catch { /* private mode */ }
}

/** Browser storage keys that hold one budget's view carry its id, so two budgets never share a view. */
export const budgetViewKey = (budgetId: string): string => `budget-view:${budgetId}`;
export const registerViewKey = (budgetId: string, accountId: string): string => `register-view:${budgetId}:${accountId}`;
/** Which category groups are collapsed on the budget page, in every layout. */
export const budgetGroupsKey = (budgetId: string): string => `budget-groups:${budgetId}`;
/** Whether a budget's Getting started card has gone (SPEC 4.38): `done` or `hidden`. Read and written only through `pages/budget/useGettingStarted.ts`. */
export const gettingStartedKey = (budgetId: string): string => `getting-started:${budgetId}`;
/** What the budget menu's Getting started link carries to the budget page, in the history entry, never in the address (SPEC 4.38). */
export const REOPEN_GETTING_STARTED = { gettingStarted: true } as const;
export const reopensGettingStarted = (state: unknown): boolean =>
  typeof state === 'object' && state !== null && (state as { gettingStarted?: unknown }).gettingStarted === true;
/** The register's column widths the person set, one set for all of a budget's registers. Read and written only through `register/columns.ts`. */
export const registerColumnsKey = (budgetId: string): string => `register-columns:${budgetId}`;
