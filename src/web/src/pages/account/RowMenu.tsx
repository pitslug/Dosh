import type { TransactionBase } from '../../api/types';
import { categoryOnly, splitOff } from '../../register/logic';
import { ContextMenu, type MenuEntry } from '../../ui/ContextMenu';

export type MenuAction = 'edit' | 'category' | 'split' | 'approve' | 'clear' | 'unclear' | 'duplicate' | 'delete';
type MenuItem = MenuEntry<MenuAction>;

const LOCKED = 'Reconciled. Unlock it first.';

/**
 * What the menu offers for these rows (mockups/register.html): Edit and Duplicate for one row only; Split as `splitOff`
 * allows; Approve while one waits
 * for approval; Mark cleared and Mark not cleared as their states allow, both when they differ; Delete unless every row
 * is reconciled. A choice that cannot act says why (`off`). Whether a waiting row can be approved is the server's to say.
 */
function menuItems(list: TransactionBase[], changeCategory: boolean): MenuItem[] {
  const one = list.length === 1;
  const open = list.filter((t) => t.state !== 'reconciled');
  // A reconciled row whose category may change opens on it alone (owner, 2 December 2026).
  const items: MenuItem[] = [{ go: 'edit', label: one && list[0] && categoryOnly(list[0]) ? 'Edit category' : 'Edit', key: 'E', off: one ? '' : 'Edit one transaction at a time' }];
  if (changeCategory) items.push({ go: 'category', label: 'Change category', key: 'G', off: list.some(takesCategory) ? '' : 'None of these can take a category here' });
  items.push({ go: 'split', label: 'Split', key: 'S', off: splitOff(list) });
  if (list.some((t) => t.needsApproval)) items.push({ go: 'approve', label: 'Approve', key: 'A', off: '' });
  const toClear = open.some((t) => t.state === 'uncleared'), toUnclear = open.some((t) => t.state === 'cleared');
  // C does what the register's C key does for these rows: marks them cleared while any is left to clear, else not cleared.
  if (toClear) items.push({ go: 'clear', label: 'Mark cleared', key: 'C', off: '' });
  if (toUnclear || !toClear) items.push({ go: 'unclear', label: 'Mark not cleared', key: toClear ? '' : 'C', off: toUnclear ? '' : LOCKED });
  items.push({ go: 'duplicate', label: 'Duplicate', key: 'D', off: one ? '' : 'Duplicate one transaction at a time' });
  items.push({ go: 'delete', label: 'Delete', key: 'Delete', off: open.length ? '' : LOCKED, separatorBefore: true });
  return items;
}

/** Whether a row can be given a category here: not a split (edit its lines), a starting balance, or a transfer with no category of its own. */
export const takesCategory = (t: TransactionBase): boolean =>
  !t.splits.length && !t.isStartingBalance && (!t.transferAccountId || (!!t.transferCategory && !t.transferCategory.fixed));

/**
 * The register's row menu (owner, 1 December 2026; `ContextMenu`): at the pointer (or under the current row's date), for
 * the ticked rows or the one row. Delete sits under a separator.
 */
export function RowMenu({ list, label, x, y, onAction, onRefused, onClose, changeCategory = false }: {
  list: TransactionBase[]; label: string; x: number; y: number;
  /** Offer Change category (G): All accounts. */
  changeCategory?: boolean;
  onAction: (go: MenuAction) => void; onRefused: (why: string) => void; onClose: (refocus: boolean) => void;
}) {
  const many = list.length > 1;
  return (
    <ContextMenu items={menuItems(list, changeCategory)} x={x} y={y} onAction={onAction} onRefused={onRefused} onClose={onClose}
      label={many ? `Actions for ${list.length} selected transactions` : `Actions for ${label}`}
      head={many ? <div className="ctxhead" role="presentation">{list.length} selected</div> : undefined} />
  );
}
