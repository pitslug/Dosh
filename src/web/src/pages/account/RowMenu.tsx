import { useEffect, useLayoutEffect, useRef, type KeyboardEvent } from 'react';
import { createPortal } from 'react-dom';
import type { Transaction } from '../../api/types';
import { splitOff } from '../../register/logic';
import { useCloseOnScroll } from './floating';

export type MenuAction = 'edit' | 'split' | 'approve' | 'clear' | 'unclear' | 'duplicate' | 'delete';
interface MenuItem { go: MenuAction; label: string; key: string; off: string }

const LOCKED = 'Reconciled. Unlock it first.';

/**
 * What the menu offers for these rows (mockups/register.html): Edit and Duplicate for one row only; Split as `splitOff`
 * allows; Approve while one waits
 * for approval; Mark cleared and Mark not cleared as their states allow, both when they differ; Delete unless every row
 * is reconciled. A choice that cannot act says why (`off`). Whether a waiting row can be approved is the server's to say.
 */
function menuItems(list: Transaction[]): MenuItem[] {
  const one = list.length === 1;
  const open = list.filter((t) => t.state !== 'reconciled');
  const items: MenuItem[] = [{ go: 'edit', label: 'Edit', key: 'E', off: one ? '' : 'Edit one transaction at a time' }];
  items.push({ go: 'split', label: 'Split', key: 'S', off: splitOff(list) });
  if (list.some((t) => t.needsApproval)) items.push({ go: 'approve', label: 'Approve', key: 'A', off: '' });
  const toClear = open.some((t) => t.state === 'uncleared'), toUnclear = open.some((t) => t.state === 'cleared');
  // C does what the register's C key does for these rows: marks them cleared while any is left to clear, else not cleared.
  if (toClear) items.push({ go: 'clear', label: 'Mark cleared', key: 'C', off: '' });
  if (toUnclear || !toClear) items.push({ go: 'unclear', label: 'Mark not cleared', key: toClear ? '' : 'C', off: toUnclear ? '' : LOCKED });
  items.push({ go: 'duplicate', label: 'Duplicate', key: 'D', off: one ? '' : 'Duplicate one transaction at a time' });
  items.push({ go: 'delete', label: 'Delete', key: 'Delete', off: open.length ? '' : LOCKED });
  return items;
}

/**
 * The register's row menu (owner, 1 December 2026): `role="menu"` at the pointer (or under the current row's date), the
 * first choice focused. Up and Down move round it, Home and End to either end, Enter or Space chooses, a choice's letter
 * chooses it; Escape or Tab closes it and the focus goes back where it was. A click outside, a scroll, a resize or the
 * window losing the focus closes it.
 */
export function RowMenu({ list, label, x, y, onAction, onRefused, onClose }: {
  list: Transaction[]; label: string; x: number; y: number;
  onAction: (go: MenuAction) => void; onRefused: (why: string) => void; onClose: (refocus: boolean) => void;
}) {
  const ref = useRef<HTMLDivElement>(null);
  const items = menuItems(list);
  const many = list.length > 1;
  const closeRef = useRef(onClose);
  closeRef.current = onClose;

  useLayoutEffect(() => {
    const m = ref.current;
    if (!m) return;
    const w = m.offsetWidth, h = m.offsetHeight;
    m.style.left = `${Math.max(8, Math.min(x, innerWidth - w - 8))}px`;
    m.style.top = `${Math.max(8, y + h > innerHeight - 8 ? y - h : y)}px`;
    (m.querySelector<HTMLElement>('[role=menuitem]:not([aria-disabled])') ?? m.querySelector<HTMLElement>('[role=menuitem]'))?.focus();
  }, [x, y]);
  useCloseOnScroll(true, () => ref.current, () => closeRef.current(false));
  useEffect(() => {
    const opened = Date.now();
    const down = (e: Event) => { if (!(e.target instanceof Node && ref.current?.contains(e.target))) closeRef.current(false); };
    // The Menu key and Shift+F10 also send the browser's contextmenu event, just after the menu opened from the key.
    const context = (e: Event) => { if (Date.now() - opened < 800 || (e.target instanceof Node && ref.current?.contains(e.target))) e.preventDefault(); };
    const blur = () => closeRef.current(false);
    document.addEventListener('mousedown', down, true);
    document.addEventListener('contextmenu', context, true);
    window.addEventListener('blur', blur);
    return () => { document.removeEventListener('mousedown', down, true); document.removeEventListener('contextmenu', context, true); window.removeEventListener('blur', blur); };
  }, []);

  const choose = (it: MenuItem) => (it.off ? onRefused(it.off) : onAction(it.go));

  function keys(e: KeyboardEvent<HTMLDivElement>) {
    e.stopPropagation();
    const buttons = [...(ref.current?.querySelectorAll<HTMLElement>('[role=menuitem]') ?? [])];
    const at = buttons.indexOf(document.activeElement as HTMLElement), n = buttons.length;
    const k = e.key.length === 1 ? e.key.toUpperCase() : e.key;
    const plain = !e.ctrlKey && !e.metaKey && !e.altKey;
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') buttons[at < 0 ? 0 : (at + (e.key === 'ArrowDown' ? 1 : n - 1)) % n]?.focus();
    else if (e.key === 'Home' || e.key === 'End') buttons[e.key === 'Home' ? 0 : n - 1]?.focus();
    else if (e.key === 'Enter' || e.key === ' ') { const it = items[at]; if (it) choose(it); }
    else if (e.key === 'Escape' || e.key === 'Tab') onClose(true);
    else if (plain && items.some((it) => it.key === k)) choose(items.find((it) => it.key === k) as MenuItem);
    else return;
    e.preventDefault();
  }

  return createPortal(
    <div ref={ref} className="ctx" role="menu" aria-label={many ? `Actions for ${list.length} selected transactions` : `Actions for ${label}`}
      onKeyDown={keys} onContextMenu={(e) => e.preventDefault()}>
      {many && <div className="ctxhead" role="presentation">{list.length} selected</div>}
      {items.map((it) => (
        <div key={it.go} role="none">
          {it.go === 'delete' && <div className="ctxsep" role="separator" />}
          <button type="button" role="menuitem" tabIndex={-1} data-ctx={it.go} aria-keyshortcuts={it.key || undefined}
            aria-disabled={it.off ? true : undefined} title={it.off || undefined} onClick={() => choose(it)}>
            <span>{it.label}</span>{it.key && <span className="ctxkey" aria-hidden="true">{it.key}</span>}
          </button>
        </div>
      ))}
    </div>,
    document.body,
  );
}
