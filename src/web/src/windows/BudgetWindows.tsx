import { createContext, useCallback, useContext, useEffect, useRef, useState, type KeyboardEvent, type ReactNode } from 'react';
import type { Budget } from '../api/types';
import { useMayEdit } from '../budgets/access';
import { L } from '../labels';
import { focusHome } from '../shell/focusHome';
import { AccountsWindow } from './AccountsWindow';
import { CategoriesWindow } from './CategoriesWindow';
import { IncomeWindow } from './IncomeWindow';
import { PayeesWindow } from './PayeesWindow';

/** The windows a budget's pages open over themselves (owner, 2 December 2026; Accounts, 17 December 2026). */
export type WindowKind = 'accounts' | 'categories' | 'income' | 'payees';

export interface WindowRequest {
  kind: WindowKind;
  /** Categories only: the category to scroll to and mark (the budget page's Edit categories). */
  at?: string;
  /** Where the focus goes back to on close; by default whatever had it when the window opened. */
  back?: HTMLElement | null;
}

const OpenContext = createContext<(r: WindowRequest) => void>(() => undefined);
const ClosingContext = createContext<() => boolean>(() => false);

/** Opens one of the budget's windows over the page. Outside a budget's pages it does nothing. */
// eslint-disable-next-line react-refresh/only-export-components
export const useOpenWindow = () => useContext(OpenContext);

/**
 * Whether the window is closing by Escape. Closing moves the focus while the window's contents are still mounted, so a
 * box that saves when it is left asks this first and saves nothing then: a key pressed to back out never stores
 * anything. Done and the X are pressed, which leaves the box first, so it saves as it does on any other leaving.
 */
// eslint-disable-next-line react-refresh/only-export-components
export const useWindowClosing = () => useContext(ClosingContext);

const TITLES: Record<WindowKind, string> = { accounts: L.accounts, categories: L.categories, income: L.income, payees: L.payees };

/**
 * The windows of one budget (mockups/assets/windows.js): Accounts, Categories, Income and Payees, each over whatever page of the
 * budget is open. They have no address and no history entry. `budget` is the server's own entry for the budget in the
 * address, which every write in a window goes to; until the list has it, a request waits. Mounted inside the budget's
 * frame, which is keyed by budget, so a window never outlives a switch to another budget. Each changes the budget, so none
 * opens, and one that is open closes, for someone who may only view it (SPEC 4.39).
 */
export function BudgetWindows({ budget, children }: { budget: Budget | undefined; children: ReactNode }) {
  const [req, setReq] = useState<WindowRequest | null>(null);
  const mayEdit = useMayEdit();
  useEffect(() => { if (!mayEdit) setReq(null); }, [mayEdit]);
  const open = useCallback((r: WindowRequest) => {
    if (!mayEdit) return;
    setReq({ ...r, back: r.back ?? (document.activeElement instanceof HTMLElement ? document.activeElement : null) });
  }, [mayEdit]);
  const close = useCallback(() => {
    const back = req?.back;
    setReq(null);
    // Back where it was opened from; failing that, the page's own place to return to (`focusHome`).
    if (back?.isConnected) back.focus();
    else focusHome();
  }, [req]);

  return (
    <OpenContext.Provider value={open}>
      {children}
      {req && budget && mayEdit && (
        <WindowFrame title={TITLES[req.kind]} sub={budget.name} split={req.kind === 'payees'} onClose={close} focusTitle={!(req.kind === 'categories' && req.at)}>
          {req.kind === 'accounts' && <AccountsWindow budgetId={budget.id} />}
          {req.kind === 'categories' && <CategoriesWindow budgetId={budget.id} at={req.at ?? null} />}
          {req.kind === 'income' && <IncomeWindow budgetId={budget.id} />}
          {req.kind === 'payees' && <PayeesWindow budget={budget} />}
        </WindowFrame>
      )}
    </OpenContext.Provider>
  );
}

const XICON = (
  <svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true">
    <path d="M3.5 3.5l9 9M12.5 3.5l-9 9" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" />
  </svg>
);
/** Whether an `aria-modal` dialog other than this window comes after its veil in the document, so is drawn over it. */
function overWindow(veil: HTMLElement | null): boolean {
  if (!veil) return false;
  return [...document.querySelectorAll('[role="dialog"][aria-modal="true"]')]
    .some((d) => !veil.contains(d) && !!(veil.compareDocumentPosition(d) & Node.DOCUMENT_POSITION_FOLLOWING));
}
const STOPS = 'button:not(:disabled), input:not(:disabled), select:not(:disabled), textarea:not(:disabled), [tabindex="0"]';

/**
 * A window over the page: about 90% of the viewport's height and half its width, at least 720 px. It closes only by Done,
 * the X or Escape (a key that something inside handled first, closing a list or putting a name back, is not one); a
 * click on the dimmed page does nothing, not even take the focus out. The focus starts on the title (unless the window
 * puts it somewhere itself) and Tab stays inside. No key reaches the page behind.
 */
function WindowFrame({ title, sub, split, onClose, focusTitle, children }: {
  title: string; sub: string; split: boolean; onClose: () => void; focusTitle: boolean; children: ReactNode;
}) {
  const veil = useRef<HTMLDivElement>(null);
  const titleRef = useRef<HTMLHeadingElement>(null);
  // Set before the focus moves on a close by Escape (`useWindowClosing`).
  const closing = useRef(false);
  const isClosing = useCallback(() => closing.current, []);
  const escape = () => { closing.current = true; onClose(); };
  const escapeRef = useRef(escape);
  escapeRef.current = escape;

  useEffect(() => {
    if (focusTitle) titleRef.current?.focus();
    // Should the focus be outside the window anyway, Escape still closes it and no key reaches the page behind. The
    // browser's own keys (F5, Ctrl+R and the like) keep their meaning, and the focus goes back into the window.
    const outside = (e: globalThis.KeyboardEvent) => {
      if (e.target instanceof Node && veil.current?.contains(e.target)) return;
      // While a dialog is drawn over the window (the Accounts window's account dialog), every key is the dialog's, wherever
      // the focus is (a click on its plain text leaves it on nothing): the window neither closes nor takes the focus. A
      // dialog drawn before the window is under it, so a key there is still outside.
      if (overWindow(veil.current)) return;
      e.stopPropagation();
      if (e.key === 'Escape') { e.preventDefault(); escapeRef.current(); return; }
      const browsers = /^F\d+$/.test(e.key) || e.ctrlKey || e.metaKey || e.altKey;
      if (!browsers) e.preventDefault();
      titleRef.current?.focus();
    };
    document.addEventListener('keydown', outside, true);
    return () => document.removeEventListener('keydown', outside, true);
    // Once, as the window opens.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  function keys(e: KeyboardEvent<HTMLDivElement>) {
    // Keys inside the window never reach the page's own shortcuts.
    e.stopPropagation();
    if (e.defaultPrevented) return;
    if (e.key === 'Escape') { e.preventDefault(); escape(); return; }
    if (e.key !== 'Tab' || !veil.current) return;
    const stops = [...veil.current.querySelectorAll<HTMLElement>(STOPS)];
    const at = stops.indexOf(e.target as HTMLElement);
    if (e.shiftKey && at <= 0) { e.preventDefault(); stops[stops.length - 1]?.focus(); }
    else if (!e.shiftKey && at === stops.length - 1) { e.preventDefault(); stops[0]?.focus(); }
  }

  return (
    <ClosingContext.Provider value={isClosing}>
    <div className="winveil" ref={veil} onKeyDown={keys}
      onMouseDown={(e) => { if (!(e.target instanceof Element && e.target.closest('.win'))) e.preventDefault(); }}>
      <div className="win" role="dialog" aria-modal="true" aria-labelledby="win-title" aria-describedby="win-sub">
        <header className="winhead">
          <div><h2 id="win-title" tabIndex={-1} ref={titleRef}>{title}</h2><p id="win-sub">{sub}</p></div>
          <button type="button" className="winx" aria-label={`Close ${title}`} title="Close (Esc)" onClick={onClose}>{XICON}</button>
        </header>
        <div className={'winbody' + (split ? ' split' : '')}>{children}</div>
        <footer className="winfoot">
          <p className="note">Every change is saved as you make it.</p>
          <button type="button" className="btn blue" onClick={onClose}>Done</button>
        </footer>
      </div>
    </div>
    </ClosingContext.Provider>
  );
}
