import type { Account } from '../api/types';

export type PanelGroup = 'cash' | 'credit' | 'loan' | 'tracking' | 'closed';
export const PANEL_GROUPS: PanelGroup[] = ['cash', 'credit', 'loan', 'tracking', 'closed'];

/** Side panel grouping (brief 5.1): open accounts by group, closed accounts on their own. */
export function groupAccounts(accounts: Account[]): { group: PanelGroup; accounts: Account[]; totalCents: number }[] {
  return PANEL_GROUPS.map((group) => {
    const list = accounts.filter((a) => (group === 'closed' ? a.isClosed : !a.isClosed && a.group === group));
    return { group, accounts: list, totalCents: list.reduce((t, a) => t + a.balanceCents, 0) };
  }).filter((g) => g.accounts.length > 0);
}
