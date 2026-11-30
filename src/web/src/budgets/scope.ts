import { createContext, useContext } from 'react';

/**
 * The budget the page reads (SPEC 4.10): the one in the address, `/b/{budgetId}/...`. Only reads use it. A write
 * takes its budget from the data it acts on (`budgetId` in the response on screen), never from here.
 */
export const BudgetScope = createContext<string | null>(null);

/** The budget the page is reading. Only for components inside a budget's pages. */
export function useBudgetId(): string {
  const id = useContext(BudgetScope);
  if (id === null) throw new Error('useBudgetId is used outside a budget page');
  return id;
}

/** The budget the page is reading, or null outside a budget's pages (Settings, for example). */
export function useMaybeBudgetId(): string | null {
  return useContext(BudgetScope);
}
