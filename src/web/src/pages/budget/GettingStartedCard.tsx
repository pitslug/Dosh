import { useEffect, useLayoutEffect, useRef, type MouseEvent, type ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { api, errorText } from '../../api';
import type { Account, BudgetCategory, BudgetMonth, GettingStarted } from '../../api/types';
import { accountPath, allAccountsPath } from '../../budgets/paths';
import { formatMoney } from '../../money';
import { useInvalidatePlan } from '../../queries';
import { useAddAccount } from '../../shell/editAccount';
import { useToast } from '../../ui/Toast';
import { focusHome } from '../../shell/focusHome';
import { useOpenWindow } from '../../windows/BudgetWindows';

const INTRO = 'Dosh works like envelopes: every dollar you have goes into one, and you spend from the envelope. When one runs low, you choose which other envelope to take from.';
/** A press while the list, or the refresh after it, is on its way does nothing, and says so. */
const STARTER_ON_WAY = 'The suggested list is still being added.';

/** The first open Cash account in the side panel's order, otherwise All accounts. */
const spendPath = (budgetId: string, accounts: Account[]) => {
  const cash = accounts.find((a) => a.group === 'cash' && !a.isClosed);
  return cash ? accountPath(budgetId, cash.id) : allAccountsPath(budgetId);
};

const FOCUSABLE = 'button, a[href], input, select, textarea, [tabindex]';

/** Whether a control can take the focus: enabled, in the tab order and not hidden (judged without layout, which jsdom lacks). */
function takesFocus(el: HTMLElement): boolean {
  if ((el as HTMLButtonElement).disabled || el.tabIndex < 0) return false;
  if (el.closest('[hidden], [inert], [aria-hidden="true"]')) return false;
  for (let n: HTMLElement | null = el; n; n = n.parentElement) {
    const style = getComputedStyle(n);
    if (style.display === 'none' || style.visibility === 'hidden') return false;
  }
  return true;
}

/** The first control after `el` in the page that can take the focus, outside it. */
function firstAfter(el: HTMLElement): HTMLElement | null {
  return [...document.querySelectorAll<HTMLElement>(FOCUSABLE)]
    .find((x) => !el.contains(x) && (el.compareDocumentPosition(x) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0 && takesFocus(x)) ?? null;
}

/** Whether a window or dialog is open over the page: it owns the focus. */
const windowOver = (): boolean => document.querySelector('.win, [aria-modal="true"]') !== null;

const Tick = () => (
  <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M3.5 8.5l3 3 6-7" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" /></svg>
);

/**
 * Getting started (owner, 19 December 2026; SPEC 4.38; mockups/budget.html `gettingStarted`): for someone new to envelope
 * budgeting, the idea in two sentences and six steps, each ticked only from the server's facts (`facts`). The first step not
 * done is open with its sentence and button; a done one shows a tick and Done; any other is one line. Brought back from the
 * budget menu, every step says its sentence.
 *
 * A step's button goes when its step is done. The open step's first button (or the heading, when it has none) carries
 * `data-focus-home`, so a dialog or window whose opener has gone returns there (`focusHome`); a button that goes while it has
 * the focus hands it there too; and when the card itself goes with the focus in it (Skip, Close, or the last step done), the first
 * control after it that can take the focus gets it.
 */
export function GettingStartedCard({ data, facts, accounts, withoutNeed, onSetNeeds, reopened, onAway }: {
  data: BudgetMonth; facts: GettingStarted; accounts: Account[];
  /** The first category on the page that may be given a need and has none: the needs step's button opens its need window (without one, the Categories window). */
  withoutNeed: BudgetCategory | undefined;
  onSetNeeds: (categoryId: string) => void;
  /** Above zero while brought back from the budget menu, one more for each press: every step says its sentence, and Close puts it away. */
  reopened: number;
  onAway: () => void;
}) {
  const budgetId = data.budgetId;
  const openWindow = useOpenWindow();
  const addAccount = useAddAccount();
  const invalidate = useInvalidatePlan();
  const toast = useToast();
  const root = useRef<HTMLElement>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  const sending = useRef(false);
  /** The control in the card that last took the focus, until the focus lands anywhere real outside the card. */
  const focused = useRef<HTMLElement | null>(null);

  // Forgotten once the focus lands outside the card, even by way of nothing first (a click on plain text), so a later
  // removal elsewhere never brings it back here (review, 19 December 2026).
  useEffect(() => {
    const landed = (e: FocusEvent) => {
      if (e.target instanceof Node && !root.current?.contains(e.target)) focused.current = null;
    };
    document.addEventListener('focusin', landed);
    return () => document.removeEventListener('focusin', landed);
  }, []);

  // Asked for from the menu, whose link has gone with it: reading starts at the heading.
  // The card may land well after the press, with the read: never behind a window or dialog opened meanwhile.
  useEffect(() => { if (reopened > 0 && !windowOver()) heading.current?.focus(); }, [reopened]);

  // After every render: the card's place to return to is the open step's first button, or the heading when it has none (an
  // attribute React does not manage); and a button that went while it had the focus (its step done) hands it there.
  useLayoutEffect(() => {
    const card = root.current;
    if (!card) return;
    card.querySelectorAll('[data-focus-home]').forEach((x) => x.removeAttribute('data-focus-home'));
    (card.querySelector('li[aria-current="step"] .gs-act .btn') ?? card.querySelector('#gs-t'))?.setAttribute('data-focus-home', '');
    const was = focused.current;
    if (!was || was.isConnected) return;
    focused.current = null;
    // A window or dialog over the page owns the focus: never pulled behind one.
    if (windowOver()) return;
    if (document.activeElement === document.body || document.activeElement === null) focusHome();
  });
  // The card going with the focus in it hands it to the first control after it.
  useLayoutEffect(() => {
    const card = root.current;
    return () => {
      if (!card || !card.contains(document.activeElement)) return;
      const after = firstAfter(card);
      queueMicrotask(() => {
        if (document.activeElement !== document.body && document.activeElement !== null) return;
        if (after?.isConnected) after.focus(); else focusHome();
      });
    };
  }, []);

  /** The dialog gives the focus back to what had it when it opened, so the button pressed takes it first. */
  const opening = (open: (back: HTMLElement) => void) => (e: MouseEvent<HTMLButtonElement>) => { e.currentTarget.focus(); open(e.currentTarget); };

  async function addStarter() {
    if (sending.current) { toast(STARTER_ON_WAY); return; }
    sending.current = true;
    try {
      try {
        const added = await api.forBudget(budgetId).addStarterCategories();
        toast(`Added ${added.categoryCount} categories in ${added.groupCount} groups. Rename or delete any in Categories.`);
      } catch (e) {
        toast(errorText(e));
      }
      // Held until the refresh lands, so a second press before the button goes sends nothing.
      await invalidate(budgetId);
    } finally {
      sending.current = false;
    }
  }

  const addMyOwn = <button className="btn ghost" type="button" aria-haspopup="dialog" onClick={opening((back) => openWindow({ kind: 'categories', back }))}>Add my own</button>;
  const steps: { title: string; done: boolean; why: ReactNode; act?: ReactNode }[] = [
    {
      title: 'Add your accounts', done: facts.accounts,
      why: 'Your bank accounts and cards, with today’s balances. That is the money you have to give jobs to.',
      act: <button className="btn" type="button" aria-haspopup="dialog" onClick={opening(() => addAccount?.())}>Add an account</button>,
    },
    {
      title: 'Set up your pay', done: facts.pay,
      why: 'When you are paid and roughly how much, so Dosh can plan from one pay to the next.',
      act: <button className="btn" type="button" aria-haspopup="dialog" onClick={opening((back) => openWindow({ kind: 'income', back }))}>Set up pay</button>,
    },
    {
      title: 'Make your envelopes', done: facts.envelopes,
      why: 'A category for each thing your money is for: rent, groceries, petrol, a holiday. Start with a few; you can add more any time.',
      act: <>
        {facts.offersSuggestedList && <><button className="btn" type="button" onClick={() => void addStarter()}>Use a suggested list</button>{' '}</>}
        {addMyOwn}
      </>,
    },
    {
      title: 'Say what each one needs', done: facts.needs,
      why: 'Groceries might need $200 a week, and rent $2,000 by the 1st. Dosh then shows what is still short, and Fund it fills it. Click any category to set the rest.',
      act: withoutNeed
        ? <button className="btn" type="button" aria-haspopup="dialog" onClick={opening(() => onSetNeeds(withoutNeed.id))}>Set Needs for {withoutNeed.name}</button>
        : addMyOwn,
    },
    {
      title: 'Give every dollar a job', done: facts.allocated,
      why: <>
        Move this month’s money from Unallocated into your categories until it is $0.{' '}
        {!facts.allocated && facts.stillNeedsAJobCents > 0 && <><b>{formatMoney(facts.stillNeedsAJobCents)}</b> still needs a job.{' '}</>}
        Type an amount in a category’s Allocated box, or use Fund it.
      </>,
    },
    {
      title: 'Spend from the envelopes', done: facts.spending,
      why: 'Add spending as it happens, or let a bank feed bring it in. Each one comes out of its category, so you always see what is left.',
      act: <Link className="btn ghost" to={spendPath(budgetId, accounts)}>Open an account</Link>,
    },
  ];
  const next = steps.findIndex((s) => !s.done);
  const doneCount = steps.filter((s) => s.done).length;

  return (
    <section className="getting-started" aria-labelledby="gs-t" ref={root}
      onFocus={(e) => { focused.current = e.target; }}>
      <div className="gs-head">
        <div><h2 id="gs-t" ref={heading} tabIndex={-1}>Getting started</h2><p>{INTRO}</p></div>
        <button className="linkbtn" type="button" onClick={onAway}>{reopened > 0 ? 'Close' : 'Skip'}</button>
      </div>
      <ol className="gs-steps">
        {steps.map((s, i) => {
          const state = s.done ? 'done' : i === next ? 'next' : 'later';
          return (
            <li key={s.title} className={`gs-step ${state}`} aria-current={i === next ? 'step' : undefined}>
              <span className="gs-mark">{s.done ? <Tick /> : <span aria-hidden="true">{i + 1}</span>}</span>
              <div className="gs-body">
                <b>{s.title}</b>
                {s.done && <span className="gs-done">Done</span>}
                {(i === next || reopened > 0) && <p>{s.why}</p>}
                {i === next && s.act && <div className="gs-act">{s.act}</div>}
              </div>
            </li>
          );
        })}
      </ol>
      <p className="gs-count">{doneCount} of {steps.length} done</p>
    </section>
  );
}
