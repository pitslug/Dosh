import type { Figures } from '../../api/types';

export const PILL = { covered: 'ok', short: 'short', overspent: 'over' } as const;
/** The Available box's colour: its status, except that a category holding exactly nothing with nothing wrong is grey. */
export const availableClass = (f: Pick<Figures, 'availableCents' | 'status'>): string =>
  f.availableCents === 0 && f.status === 'covered' ? 'zero' : PILL[f.status];
