import { useEffect, useRef, useState } from 'react';
import { Link, useLocation } from 'react-router-dom';
import type { Budget } from '../api/types';
import { switchPath } from '../budgets/paths';

/**
 * The current budget's name beside the app name; with more than one visible budget, a menu to switch (SPEC 4.10).
 * Switching goes to the same page of the other budget (its Budget page from an account, or from Settings).
 */
export function BudgetMenu({ current, budgets }: { current: Budget; budgets: Budget[] }) {
  const { pathname, search } = useLocation();
  const [open, setOpen] = useState(false);
  const box = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    if (!open) return;
    box.current?.querySelector<HTMLAnchorElement>('a[aria-current]')?.focus();
    const away = (e: MouseEvent) => { if (!box.current?.contains(e.target as Node)) setOpen(false); };
    document.addEventListener('mousedown', away);
    return () => document.removeEventListener('mousedown', away);
  }, [open]);
  // A change of page (a switch, or anything else) closes the menu.
  useEffect(() => { setOpen(false); }, [pathname]);

  if (budgets.length < 2) return <span className="budgetpick"><span className="budgetname">{current.name}</span></span>;
  return (
    <div className="budgetpick" ref={box}
      onKeyDown={(e) => { if (e.key === 'Escape' && open) { e.stopPropagation(); setOpen(false); button.current?.focus(); } }}>
      <button type="button" className="budgetname" ref={button} aria-expanded={open} aria-controls="budget-menu"
        aria-label={`Budget: ${current.name}. Switch budget`} onClick={() => setOpen(!open)}>
        {current.name} <span aria-hidden="true">▾</span>
      </button>
      {open && (
        <div className="budgetmenu" id="budget-menu" role="group" aria-label="Switch budget">
          {budgets.map((b) => (
            <Link key={b.id} to={switchPath(pathname, search, b.id)} aria-current={b.id === current.id ? 'true' : undefined}
              onClick={() => setOpen(false)}>{b.name}</Link>
          ))}
        </div>
      )}
    </div>
  );
}
