import { useEffect, useId, useRef, useState } from 'react';
import { Link, useLocation } from 'react-router-dom';
import { budgetPath, budgetSettingsPath, REOPEN_GETTING_STARTED, switchPath } from '../budgets/paths';
import { useBudgetId } from '../budgets/scope';
import { useCanEdit } from '../budgets/access';
import { L } from '../labels';
import { useAuthConfig, useBudgets, useMe } from '../queries';
import { newBudgetPath } from '../settings/logic';
import { useOpenWindow, type WindowKind } from '../windows/BudgetWindows';
import { choosePhoneVersion, PHONE_PATH, PHONE_SCREEN_QUERY } from '../phoneSite';
import { useMediaQuery } from '../ui/useMediaQuery';

/**
 * The budget menu (SPEC 4.10): the open budget's name at the top of the side panel, opening a menu of this budget's
 * own settings, then its Accounts, Categories, Income and Payees (each a window over the page, owner 2 December 2026; Accounts
 * 17 December 2026) and Getting started (the card on the budget page, SPEC 4.38), the other
 * budgets the person can see (to switch to the same page of another), and for an administrator New budget. It is on
 * every page of a budget and on no other page.
 *
 * For someone who may only view the budget (SPEC 4.39) "View only" sits beside the name, the one notice of it, and the menu keeps
 * only the other budgets; with nothing in it the name is plain text. When the budget list cannot be read, so that nothing can be
 * changed, it says so here, on every page alike.
 */
export function BudgetMenu() {
  const budgetId = useBudgetId();
  const { data: budgets, error, refetch } = useBudgets();
  const canEdit = useCanEdit();
  const isAdmin = useMe().data?.isAdmin ?? false;
  // Phone version (SPEC 4.44) is offered only where a phone at the bare address would be moved to it: a phone's screen and a
  // server that holds the phone version.
  const phoneScreen = useMediaQuery(PHONE_SCREEN_QUERY);
  const holdsPhoneVersion = useAuthConfig().data?.phoneVersion === true;
  const phone = phoneScreen && holdsPhoneVersion;
  const forgetFullSite = () => { try { choosePhoneVersion(window.localStorage); } catch { /* storage switched off: nothing kept */ } };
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

  // Until the budget list has loaded (or if it cannot be read) there is a plain name and nothing of this budget's own. A budget
  // missing from a loaded list is reported gone by the page that reads it.
  const name = budgets?.find((b) => b.id === budgetId)?.name ?? L.budget;
  const others = (budgets ?? []).filter((b) => b.id !== budgetId);
  const menuId = `${id}-menu`;
  const close = () => setOpen(false);
  const openWindow = useOpenWindow();
  // The menu closes and the window opens over the page; closing the window puts the focus back on the menu's button.
  const windowEntry = (kind: WindowKind, label: string) => (
    <button type="button" className="bmwin" aria-haspopup="dialog" onClick={() => { close(); openWindow({ kind, back: button.current }); }}>{label}</button>
  );

  const viewTag = canEdit === 'no' ? <span className="tag viewtag">{L.viewOnly}</span> : null;
  const unread = error && !budgets ? (
    <p className="err" role="alert">{L.budgetsUnread}{' '}<button type="button" className="btn ghost sm" onClick={() => void refetch()}>{L.tryAgain}</button></p>
  ) : null;
  // Nothing to offer but Phone version (view only, one budget, not an administrator): a menu holding it alone, so the full-site
  // choice can always be cleared (SPEC 4.44). Without it, the name is plain text.
  const alone = canEdit !== 'yes' && !others.length && !isAdmin;
  if (alone && !phone) {
    // Focusable by the app, not by Tab: the last of the places the focus goes to when what held it has gone (`focusHome`).
    return <div className="budgetpick"><p className="budgetname plain" title={name} tabIndex={-1}><span>{name}</span>{viewTag}</p>{unread}</div>;
  }

  return (
    <div className="budgetpick" ref={box}
      onKeyDown={(e) => { if (e.key === 'Escape' && open) { e.stopPropagation(); setOpen(false); button.current?.focus(); } }}
      // The focus moving to something outside the menu (tabbing on past its last item, say) closes it. A blur to nowhere
      // does not: Safari blurs that way when an item or the menu's own heading is pressed, and closing then would drop
      // the click. Clicks outside are closed by the mousedown listener above.
      onBlur={(e) => { if (open && e.relatedTarget && !box.current?.contains(e.relatedTarget as Node)) setOpen(false); }}>
      <button type="button" className="budgetname" title={name} ref={button} aria-expanded={open} aria-controls={menuId}
        aria-label={`${name}${viewTag ? ', view only' : ''}: budget menu`} onClick={() => setOpen(!open)}>
        <span>{name}</span>{viewTag}<span aria-hidden="true">▾</span>
      </button>
      {unread}
      {open && (
        <div className="budgetmenu" id={menuId}>
          {canEdit === 'yes' && <div role="group" aria-labelledby={`${id}-this`}>
            <h3 id={`${id}-this`}>This budget</h3>
            <Link to={budgetSettingsPath(budgetId)} onClick={close}>{L.budgetSettings}</Link>
            {windowEntry('accounts', L.accounts)}
            {windowEntry('categories', L.categories)}
            {windowEntry('income', L.income)}
            {windowEntry('payees', L.payees)}
            {/* The card on the budget page, at any time (owner, 19 December 2026); the month on screen stays. */}
            <Link to={budgetPath(budgetId) + (pathname === budgetPath(budgetId) ? search : '')} state={REOPEN_GETTING_STARTED} onClick={close}>{L.gettingStarted}</Link>
          </div>}
          {others.length > 0 && (
            <div role="group" aria-labelledby={`${id}-switch`}>
              <h3 id={`${id}-switch`}>Switch to</h3>
              {others.map((b) => <Link key={b.id} to={switchPath(pathname, search, b.id)} onClick={close}>{b.name}</Link>)}
            </div>
          )}
          {isAdmin && <div className="bmfoot"><Link to={newBudgetPath()} onClick={close}>{L.newBudget}</Link></div>}
          {/* A page load of its own (the phone version is not this client's), after forgetting the full-site choice. */}
          {phone && <div className={alone ? 'bmphone' : 'bmfoot bmphone'}><a href={PHONE_PATH} onClick={forgetFullSite}>{L.phoneVersion}</a></div>}
        </div>
      )}
    </div>
  );
}
