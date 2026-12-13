// Which parts of the simulator's inputs are folded away (docs/SPEC.md 4.27, "The inputs' layout"): display only,
// remembered per browser under one key, the same for every budget and scenario.

export interface SimFolds { details: boolean; strategy: boolean; recycling: boolean }

export const FOLDS_KEY = 'sim-folds';
const NONE: SimFolds = { details: false, strategy: false, recycling: false };

/** The stored folds as read: each fold that is a boolean; anything else (not JSON, not an object, another type) is ignored. */
export function readFolds(raw: string | null): SimFolds {
  let parsed: unknown;
  try { parsed = raw === null ? null : JSON.parse(raw); } catch { return { ...NONE }; }
  if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)) return { ...NONE };
  const o = parsed as Record<string, unknown>;
  const pick = (k: keyof SimFolds) => (typeof o[k] === 'boolean' ? (o[k] as boolean) : NONE[k]);
  return { details: pick('details'), strategy: pick('strategy'), recycling: pick('recycling') };
}

export function loadFolds(): SimFolds {
  try { return readFolds(localStorage.getItem(FOLDS_KEY)); } catch { return { ...NONE }; }
}

export function saveFolds(folds: SimFolds): void {
  try { localStorage.setItem(FOLDS_KEY, JSON.stringify(folds)); } catch { /* private mode */ }
}
