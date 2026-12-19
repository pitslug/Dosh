/**
 * A budget-data request answered 403 `budget_view_only` (SPEC 4.39): the person may see the budget but not change it, which a
 * page only finds out this way when their access was reduced while it was open. The API client reports it here, previews included,
 * with the server's words; the app (`useBudgetViewOnly`) says them once and turns the page view only.
 */
type Listener = (budgetId: string, words: string) => void;

const listeners = new Set<Listener>();

export function onBudgetViewOnly(listener: Listener): () => void {
  listeners.add(listener);
  return () => { listeners.delete(listener); };
}

export function reportBudgetViewOnly(budgetId: string, words: string): void {
  for (const l of [...listeners]) l(budgetId, words);
}
