import { useEffect, useState } from 'react';
import type { RegisterQuery } from '../../api/types';
import type { DateRange } from '../../dates';
import { rangeDates, toIsoMonth } from '../../dates';
import { today } from '../../clock';
import { registerViewKey } from '../../budgets/paths';

export interface RegisterView {
  range: DateRange;
  from: string;
  to: string;
  showRec: boolean;
  showRun: boolean;
  showNote: boolean;
}

export const RANGES: readonly (readonly [DateRange, string])[] = [
  ['month', 'This month'], ['lastmonth', 'Last month'], ['3months', 'Last 3 months'], ['year', 'This year'], ['lastyear', 'Last year'], ['all', 'All'],
];

function defaults(): RegisterView {
  const now = today();
  const prev = new Date(now.getFullYear(), now.getMonth() - 1, 1);
  return { range: 'all', from: toIsoMonth(prev), to: toIsoMonth(now), showRec: true, showRun: true, showNote: true };
}

function load(key: string): RegisterView {
  try {
    return { ...defaults(), ...(JSON.parse(localStorage.getItem(key) ?? '{}') as Partial<RegisterView>) };
  } catch {
    return defaults();
  }
}

/** What an account's page asks the server for, with the filter given (its stored one unless it is on screen). */
export const registerQueryOf = (v: RegisterView): RegisterQuery =>
  ({ ...rangeDates(v.range, today(), { from: v.from, to: v.to }), includeReconciled: v.showRec });
export const storedRegisterQuery = (budgetId: string, accountId: string): RegisterQuery => registerQueryOf(load(registerViewKey(budgetId, accountId)));

/** The register filter, remembered per account of each budget (brief 5.2, SPEC 4.10). */
export function useRegisterView(budgetId: string, accountId: string): [RegisterView, (patch: Partial<RegisterView>) => void] {
  const key = registerViewKey(budgetId, accountId);
  const [state, setState] = useState(() => ({ key, view: load(key) }));
  // Switching account loads that account's filter.
  const current = state.key === key ? state.view : load(key);
  if (state.key !== key) setState({ key, view: current });
  useEffect(() => {
    try { localStorage.setItem(state.key, JSON.stringify(state.view)); } catch { /* private mode */ }
  }, [state]);
  return [current, (patch) => setState((s) => ({ ...s, view: { ...s.view, ...patch } }))];
}

/** Whether anything differs from showing everything. */
export const isFiltered = (v: RegisterView): boolean => v.range !== 'all' || !v.showRec || !v.showRun || !v.showNote;

export function viewLabel(v: RegisterView): string {
  // The button's title names the whole range ("All dates"), though its button in the panel says All.
  const name = v.range === 'custom' ? 'Custom dates' : v.range === 'all' ? 'All dates' : RANGES.find((r) => r[0] === v.range)?.[1] ?? '';
  return name + (v.showRec ? '' : ', reconciled hidden');
}
