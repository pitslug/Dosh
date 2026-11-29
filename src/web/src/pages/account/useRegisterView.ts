import { useEffect, useState } from 'react';
import type { DateRange } from '../../dates';
import { toIsoMonth } from '../../dates';
import { today } from '../../clock';

export interface RegisterView {
  range: DateRange;
  from: string;
  to: string;
  showRec: boolean;
  showRun: boolean;
  showNote: boolean;
}

export const RANGES: readonly (readonly [DateRange, string])[] = [
  ['month', 'This month'], ['lastmonth', 'Last month'], ['3months', 'Last 3 months'], ['year', 'This year'], ['lastyear', 'Last year'], ['all', 'All dates'],
];

function defaults(): RegisterView {
  const now = today();
  const prev = new Date(now.getFullYear(), now.getMonth() - 1, 1);
  return { range: 'all', from: toIsoMonth(prev), to: toIsoMonth(now), showRec: true, showRun: true, showNote: true };
}

const key = (accountId: string) => `register-view:${accountId}`;

function load(accountId: string): RegisterView {
  try {
    return { ...defaults(), ...(JSON.parse(localStorage.getItem(key(accountId)) ?? '{}') as Partial<RegisterView>) };
  } catch {
    return defaults();
  }
}

/** The register filter, remembered per account (brief 5.2). */
export function useRegisterView(accountId: string): [RegisterView, (patch: Partial<RegisterView>) => void] {
  const [state, setState] = useState(() => ({ accountId, view: load(accountId) }));
  // Switching account loads that account's filter.
  const current = state.accountId === accountId ? state.view : load(accountId);
  if (state.accountId !== accountId) setState({ accountId, view: current });
  useEffect(() => {
    try { localStorage.setItem(key(state.accountId), JSON.stringify(state.view)); } catch { /* private mode */ }
  }, [state]);
  return [current, (patch) => setState((s) => ({ ...s, view: { ...s.view, ...patch } }))];
}

/** Whether anything differs from showing everything. */
export const isFiltered = (v: RegisterView): boolean => v.range !== 'all' || !v.showRec || !v.showRun || !v.showNote;

export function viewLabel(v: RegisterView): string {
  const name = v.range === 'custom' ? 'Custom dates' : RANGES.find((r) => r[0] === v.range)?.[1] ?? '';
  return name + (v.showRec ? '' : ', reconciled hidden');
}
