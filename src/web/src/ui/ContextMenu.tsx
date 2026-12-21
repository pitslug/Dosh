import { useEffect, useLayoutEffect, useRef, type KeyboardEvent, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { useCloseOnScroll } from './floating';

/** One choice in a row menu. `off` is why it cannot act ('' when it can); `key` the letter that chooses it, if any. */
export interface MenuEntry<T extends string> { go: T; label: string; key: string; off: string; separatorBefore?: boolean }

/**
 * A row menu (the register's, owner 1 December 2026, and the budget page's, 2 December 2026): `role="menu"` at the
 * pointer (or under the row it is for), the first choice that can act focused. Up and Down move round it, Home and End
 * go to either end, Enter or Space chooses, a choice's letter chooses it; Escape or Tab closes it and the focus goes back
 * where it was. A held key chooses nothing. A click outside, a scroll, a resize or the window losing the focus closes it.
 * A choice that cannot act says why (`onRefused`) instead.
 * `under`: a button it opens from (a row's ⋯), so it sits below it with their right edges lined up (above it when there is no
 * room below), and `x` and `y` are not read. `inPlace`: drawn where it is rendered rather than at the end of the page, so a
 * window over the page (`BudgetWindows`) keeps its keys.
 */
export function ContextMenu<T extends string>({ items, label, head, x, y, under, inPlace, onAction, onRefused, onClose }: {
  items: MenuEntry<T>[]; label: string; head?: ReactNode; x: number; y: number; under?: DOMRect; inPlace?: boolean;
  onAction: (go: T) => void; onRefused: (why: string) => void; onClose: (refocus: boolean) => void;
}) {
  const ref = useRef<HTMLDivElement>(null);
  const closeRef = useRef(onClose);
  closeRef.current = onClose;

  useLayoutEffect(() => {
    const m = ref.current;
    if (!m) return;
    const w = m.offsetWidth, h = m.offsetHeight;
    const left = under ? under.right - w : x;
    const top = under ? (under.bottom + 4 + h > innerHeight - 8 ? under.top - 4 - h : under.bottom + 4) : y + h > innerHeight - 8 ? y - h : y;
    m.style.left = `${Math.max(8, Math.min(left, innerWidth - w - 8))}px`;
    m.style.top = `${Math.max(8, top)}px`;
    (m.querySelector<HTMLElement>('[role=menuitem]:not([aria-disabled])') ?? m.querySelector<HTMLElement>('[role=menuitem]'))?.focus();
    // Placed once, as it opens: `under` is a new rectangle on every render.
    // eslint-disable-next-line react-hooks/exhaustive-deps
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

  const choose = (it: MenuEntry<T>) => (it.off ? onRefused(it.off) : onAction(it.go));

  function keys(e: KeyboardEvent<HTMLDivElement>) {
    e.stopPropagation();
    const buttons = [...(ref.current?.querySelectorAll<HTMLElement>('[role=menuitem]') ?? [])];
    const at = buttons.indexOf(document.activeElement as HTMLElement), n = buttons.length;
    const k = e.key.length === 1 ? e.key.toUpperCase() : e.key;
    const plain = !e.ctrlKey && !e.metaKey && !e.altKey;
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') buttons[at < 0 ? 0 : (at + (e.key === 'ArrowDown' ? 1 : n - 1)) % n]?.focus();
    else if (e.key === 'Home' || e.key === 'End') buttons[e.key === 'Home' ? 0 : n - 1]?.focus();
    else if (e.key === 'Enter' || e.key === ' ') { const it = items[at]; if (it && !e.repeat) choose(it); }
    else if (e.key === 'Escape' || e.key === 'Tab') onClose(true);
    else if (plain && items.some((it) => it.key === k)) { if (!e.repeat) choose(items.find((it) => it.key === k) as MenuEntry<T>); }
    else return;
    e.preventDefault();
  }

  const box = (
    <div ref={ref} className="ctx" role="menu" aria-label={label} onKeyDown={keys} onContextMenu={(e) => e.preventDefault()}>
      {head}
      {items.map((it) => (
        <div key={it.go} role="none">
          {it.separatorBefore && <div className="ctxsep" role="separator" />}
          <button type="button" role="menuitem" tabIndex={-1} data-ctx={it.go} aria-keyshortcuts={it.key || undefined}
            aria-disabled={it.off ? true : undefined} title={it.off || undefined} onClick={() => choose(it)}>
            <span>{it.label}</span>{it.key && <span className="ctxkey" aria-hidden="true">{it.key}</span>}
          </button>
        </div>
      ))}
    </div>
  );
  return inPlace ? box : createPortal(box, document.body);
}
