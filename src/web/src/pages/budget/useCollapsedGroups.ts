import { useEffect, useState } from 'react';
import { budgetGroupsKey } from '../../budgets/paths';

function load(key: string): Set<string> {
  try {
    const v: unknown = JSON.parse(localStorage.getItem(key) ?? '[]');
    return new Set(Array.isArray(v) ? v.filter((x): x is string => typeof x === 'string') : []);
  } catch {
    return new Set();
  }
}

/**
 * Which category groups are collapsed on the budget page, remembered in this browser for each budget and shared by the
 * three layouts. Display only: collapsing never changes a figure, the selection or what Fund it all does.
 */
export function useCollapsedGroups(budgetId: string): [ReadonlySet<string>, (groupId: string) => void] {
  const key = budgetGroupsKey(budgetId);
  const [state, setState] = useState(() => ({ key, shut: load(key), changed: false }));
  // Another budget has its own collapsed groups.
  const current = state.key === key ? state : { key, shut: load(key), changed: false };
  if (state.key !== key) setState(current);
  useEffect(() => {
    if (!state.changed) return;
    try { localStorage.setItem(state.key, JSON.stringify([...state.shut])); } catch { /* private mode */ }
  }, [state]);
  const toggle = (groupId: string) => setState((s) => {
    const shut = new Set(s.shut);
    if (shut.has(groupId)) shut.delete(groupId); else shut.add(groupId);
    return { ...s, shut, changed: true };
  });
  return [current.shut, toggle];
}
