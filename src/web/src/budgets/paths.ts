// Several budgets in one instance (SPEC 4.10): where each budget's pages live, which budget `/` opens, and the
// browser storage keys that belong to one budget.
import type { Budget } from '../api/types';

/**
 * The pages of one budget: `/b/{id}/budget`, `/b/{id}/accounts`, `/b/{id}/accounts/{accountId}` and the budget's own
 * settings, `/b/{id}/settings`.
 */
export type BudgetPage = 'budget' | 'accounts' | 'settings';

export const budgetPath = (budgetId: string, page: BudgetPage = 'budget'): string => `/b/${encodeURIComponent(budgetId)}/${page}`;
export const accountPath = (budgetId: string, accountId: string): string =>
  `${budgetPath(budgetId, 'accounts')}/${encodeURIComponent(accountId)}`;
/** The id of the Pay section on a budget's settings page, headed Income. */
export const PAY_SECTION_ID = 'pay';
/** The id of the Categories section on a budget's settings page. */
export const CATEGORIES_SECTION_ID = 'categories';
/** The id of the Payees section on a budget's settings page. */
export const PAYEES_SECTION_ID = 'payees';
/** A section of a budget's settings page that a link can go straight to. */
export type BudgetSettingsSection = typeof PAY_SECTION_ID | typeof CATEGORIES_SECTION_ID | typeof PAYEES_SECTION_ID;
/** A budget's own settings page; a section, `'pay'`, `'categories'` or `'payees'`, goes straight to it. */
export const budgetSettingsPath = (budgetId: string, section?: BudgetSettingsSection): string =>
  budgetPath(budgetId, 'settings') + (section ? `#${section}` : '');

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
 * month and any other query), its first account from the accounts list, its Budget settings from Budget settings, and
 * its Budget page from an account (the account belongs to the old budget) or from anywhere else.
 */
export function switchPath(pathname: string, search: string, toBudgetId: string): string {
  const m = /^\/b\/[^/]+\/(budget|accounts|settings)(\/[^/]+)?\/?$/.exec(pathname);
  if (m?.[1] === 'budget') return budgetPath(toBudgetId) + search;
  if (m?.[1] === 'accounts' && !m[2]) return budgetPath(toBudgetId, 'accounts');
  if (m?.[1] === 'settings' && !m[2]) return budgetSettingsPath(toBudgetId);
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
/** The register's column widths the person set, one set for all of a budget's registers. Read and written only through `register/columns.ts`. */
export const registerColumnsKey = (budgetId: string): string => `register-columns:${budgetId}`;
