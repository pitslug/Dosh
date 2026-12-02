import { useEffect, useState } from 'react';
import type { Mode } from '../../api/types';
import type { LayoutId } from '../../budget/layouts';
import { LAYOUT_LABEL } from '../../labels';
import { budgetViewKey } from '../../budgets/paths';

/** The budget layouts, switchable views over the same month (brief 9.2). */
export const LAYOUTS = (Object.keys(LAYOUT_LABEL) as LayoutId[]).map((id) => [id, LAYOUT_LABEL[id]] as const);
export type { LayoutId };

/** The budget table is the month only (owner, 3 December 2026): the view has no scale, and a stored one is ignored. */
export interface BudgetView { mode: Mode; layout: LayoutId }

function load(key: string): BudgetView {
  const fallback: BudgetView = { mode: 'now', layout: 'list' };
  try {
    const v = JSON.parse(localStorage.getItem(key) ?? '{}') as Partial<BudgetView>;
    return {
      mode: v.mode === 'plan' ? 'plan' : 'now',
      layout: LAYOUTS.some(([id]) => id === v.layout) ? (v.layout as LayoutId) : fallback.layout,
    };
  } catch {
    return fallback;
  }
}

/** Mode and layout, remembered in this browser for each budget (SPEC 4.10). */
export function useBudgetView(budgetId: string): [BudgetView, (patch: Partial<BudgetView>) => void] {
  const key = budgetViewKey(budgetId);
  const [state, setState] = useState(() => ({ key, view: load(key) }));
  // Another budget has its own view.
  const view = state.key === key ? state.view : load(key);
  if (state.key !== key) setState({ key, view });
  useEffect(() => {
    try { localStorage.setItem(state.key, JSON.stringify(state.view)); } catch { /* private mode */ }
  }, [state]);
  return [view, (patch) => setState((s) => ({ ...s, view: { ...s.view, ...patch } }))];
}
