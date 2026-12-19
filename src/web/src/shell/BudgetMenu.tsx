import { useEffect, useId, useRef, useState } from 'react';
import { Link, useLocation } from 'react-router-dom';
import { budgetPath, budgetSettingsPath, REOPEN_GETTING_STARTED, switchPath } from '../budgets/paths';
import { useBudgetId } from '../budgets/scope';
import { L } from '../labels';
import { useBudgets, useMe } from '../queries';
import { newBudgetPath } from '../settings/logic';
import { useOpenWindow, type WindowKind } from '../windows/BudgetWindows';

/**
 * The budget menu (SPEC 4.10): the open budget's name at the top of the side panel, opening a menu of this budget's
 * own settings, then its Accounts, Categories, Income and Payees (each a window over the page, owner 2 December 2026; Accounts
 * 17 December 2026) and Getting started (the card on the budget page, SPEC 4.38), the other
 * budgets the person can see (to switch to the same page of another), and for an administrator New budget. It is on
 * every page of a budget and on no other page.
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

  // Until the budget list has loaded (or if it cannot be read) the menu is still there, under a plain name: this
  // budget's own items need only its id from the address. A budget missing from a loaded list is reported gone by the
  // page that reads it.
  const name = budgets?.find((b) => b.id === budgetId)?.name ?? L.budget;
  const others = (budgets ?? []).filter((b) => b.id !== budgetId);
  const menuId = `${id}-menu`;
  const close = () => setOpen(false);
  const openWindow = useOpenWindow();
  // The menu closes and the window opens over the page; closing the window puts the focus back on the menu's button.
  const windowEntry = (kind: WindowKind, label: string) => (
    <button type="button" className="bmwin" aria-haspopup="dialog" onClick={() => { close(); openWindow({ kind, back: button.current }); }}>{label}</button>
  );

  return (
    <div className="budgetpick" ref={box}
      onKeyDown={(e) => { if (e.key === 'Escape' && open) { e.stopPropagation(); setOpen(false); button.current?.focus(); } }}
      // The focus moving to something outside the menu (tabbing on past its last item, say) closes it. A blur to nowhere
      // does not: Safari blurs that way when an item or the menu's own heading is pressed, and closing then would drop
      // the click. Clicks outside are closed by the mousedown listener above.
      onBlur={(e) => { if (open && e.relatedTarget && !box.current?.contains(e.relatedTarget as Node)) setOpen(false); }}>
      <button type="button" className="budgetname" ref={button} aria-expanded={open} aria-controls={menuId}
        aria-label={`${name}: budget menu`} onClick={() => setOpen(!open)}>
        <span>{name}</span><span aria-hidden="true">▾</span>
      </button>
      {open && (
        <div className="budgetmenu" id={menuId}>
          <div role="group" aria-labelledby={`${id}-this`}>
            <h3 id={`${id}-this`}>This budget</h3>
            <Link to={budgetSettingsPath(budgetId)} onClick={close}>{L.budgetSettings}</Link>
            {windowEntry('accounts', L.accounts)}
            {windowEntry('categories', L.categories)}
            {windowEntry('income', L.income)}
            {windowEntry('payees', L.payees)}
            {/* The card on the budget page, at any time (owner, 19 December 2026); the month on screen stays. */}
            <Link to={budgetPath(budgetId) + (pathname === budgetPath(budgetId) ? search : '')} state={REOPEN_GETTING_STARTED} onClick={close}>{L.gettingStarted}</Link>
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
