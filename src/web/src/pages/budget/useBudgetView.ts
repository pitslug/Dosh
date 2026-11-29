import { useEffect, useState } from 'react';
import type { Mode, Scale } from '../../api/types';

/** Budget layouts. List is built; Runway and Board join here in a later package (brief 9.2). */
export const LAYOUTS = [['list', 'List']] as const;
export type LayoutId = (typeof LAYOUTS)[number][0];

export interface BudgetView { scale: Scale; mode: Mode; layout: LayoutId }

const KEY = 'budget-view';
const SCALES: readonly Scale[] = ['week', 'fortnight', 'month', 'year'];

function load(): BudgetView {
  const fallback: BudgetView = { scale: 'month', mode: 'now', layout: 'list' };
  try {
    const v = JSON.parse(localStorage.getItem(KEY) ?? '{}') as Partial<BudgetView>;
    return {
      scale: v.scale && SCALES.includes(v.scale) ? v.scale : fallback.scale,
      mode: v.mode === 'plan' ? 'plan' : 'now',
      layout: LAYOUTS.some(([id]) => id === v.layout) ? (v.layout as LayoutId) : fallback.layout,
    };
  } catch {
    return fallback;
  }
}

/** Scale, mode and layout, remembered in this browser. */
export function useBudgetView(): [BudgetView, (patch: Partial<BudgetView>) => void] {
  const [view, setView] = useState<BudgetView>(load);
  useEffect(() => {
    try { localStorage.setItem(KEY, JSON.stringify(view)); } catch { /* private mode */ }
  }, [view]);
  return [view, (patch) => setView((v) => ({ ...v, ...patch }))];
}
