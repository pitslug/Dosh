import { useContext, useEffect, useId, useRef, useState } from 'react';
import { Link, useLocation } from 'react-router-dom';
import { budgetSettingsPath, PAY_SECTION_ID, switchPath } from '../budgets/paths';
import { useBudgetId } from '../budgets/scope';
import { L } from '../labels';
import { useBudgets, useMe } from '../queries';
import { newBudgetPath } from '../settings/logic';
import { BudgetMenuInPage } from './budgetMenuPlacement';

/**
 * The budget menu (SPEC 4.10): the open budget's name at the top of the side panel, opening a menu of this budget's
 * own settings and pay, the other budgets the person can see (to switch to the same page of another), and for an
 * administrator New budget. It is on every page of a budget and on no other page.
 */
export function BudgetMenu() {
  const budgetId = useBudgetId();
  const { data: budgets } = useBudgets();
  const isAdmin = useMe().data?.isAdmin ?? false;
  const { pathname, search } = useLocation();
  const [open, setOpen] = useState(false);
  const box = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const id = useId();

  useEffect(() => {
    if (!open) return;
    box.current?.querySelector<HTMLAnchorElement>('.budgetmenu a')?.focus();
    const away = (e: MouseEvent) => { if (!box.current?.contains(e.target as Node)) setOpen(false); };
    document.addEventListener('mousedown', away);
    return () => document.removeEventListener('mousedown', away);
  }, [open]);
  // A change of page (a switch, or anything else) closes the menu.
  useEffect(() => { setOpen(false); }, [pathname]);

  const current = budgets?.find((b) => b.id === budgetId);
  if (!budgets || !current) return null;
  const others = budgets.filter((b) => b.id !== current.id);
  const menuId = `${id}-menu`;
  const close = () => setOpen(false);

  return (
    <div className="budgetpick" ref={box}
      onKeyDown={(e) => { if (e.key === 'Escape' && open) { e.stopPropagation(); setOpen(false); button.current?.focus(); } }}>
      <button type="button" className="budgetname" ref={button} aria-expanded={open} aria-controls={menuId}
        aria-label={`${current.name}: budget menu`} onClick={() => setOpen(!open)}>
        <span>{current.name}</span><span aria-hidden="true">▾</span>
      </button>
      {open && (
        <div className="budgetmenu" id={menuId}>
          <div role="group" aria-labelledby={`${id}-this`}>
            <h3 id={`${id}-this`}>This budget</h3>
            <Link to={budgetSettingsPath(current.id)} onClick={close}>{L.budgetSettings}</Link>
            <Link to={budgetSettingsPath(current.id, PAY_SECTION_ID)} onClick={close}>{L.pay}</Link>
          </div>
          {others.length > 0 && (
            <div role="group" aria-labelledby={`${id}-switch`}>
              <h3 id={`${id}-switch`}>Switch to</h3>
              {others.map((b) => <Link key={b.id} to={switchPath(pathname, search, b.id)} onClick={close}>{b.name}</Link>)}
            </div>
          )}
          {isAdmin && <div className="bmfoot"><Link to={newBudgetPath()} onClick={close}>{L.newBudget}</Link></div>}
        </div>
      )}
    </div>
  );
}

/** The budget menu at the top of a budget page's content, where the side panel is not beside the page. */
export function PageBudgetMenu() {
  return useContext(BudgetMenuInPage) ? <div className="budgetbar"><BudgetMenu /></div> : null;
}
