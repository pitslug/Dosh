/**
 * A budget-data request answered 404 `budget_not_found` (SPEC 4.10): the budget was deleted or the person lost sight
 * of it. The API client reports it here; the app (useBudgetGone in App.tsx) drops the budget's cache, forgets it as the
 * last-opened budget and leaves the page.
 */
type Listener = (budgetId: string) => void;

const listeners = new Set<Listener>();

export function onBudgetGone(listener: Listener): () => void {
  listeners.add(listener);
  return () => { listeners.delete(listener); };
}

export function reportBudgetGone(budgetId: string): void {
  for (const l of [...listeners]) l(budgetId);
}
