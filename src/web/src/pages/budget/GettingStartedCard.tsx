import { useRef, type MouseEvent, type ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { api, errorText } from '../../api';
import type { Account, BudgetMonth, GettingStarted } from '../../api/types';
import { accountPath, allAccountsPath } from '../../budgets/paths';
import { formatMoney } from '../../money';
import { useInvalidatePlan } from '../../queries';
import { useAddAccount } from '../../shell/editAccount';
import { useToast } from '../../ui/Toast';
import type { FocusTarget } from '../../ui/useFocusTarget';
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

const Tick = () => (
  <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M3.5 8.5l3 3 6-7" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" /></svg>
);

/**
 * Getting started (owner, 19 December 2026; SPEC 4.38; mockups/budget.html `gettingStarted`): for someone new to envelope
 * budgeting, the idea in two sentences and five steps, each ticked only from the server's facts (`facts`). The first step not
 * done is open with its sentence and button; a done one shows a tick and Done; any other is one line.
 *
 * A step's button goes when its step is done, often while the window it opened is still open, so the focus it had is moved
 * deliberately (`focusTo`, the page's, which outlives the card): back to the button if it is still there, otherwise to the
 * open step's first button, otherwise the card's heading, and once the card has gone, the first control after where it was.
 */
export function GettingStartedCard({ data, facts, accounts, onSkip, focusTo }: {
  data: BudgetMonth; facts: GettingStarted; accounts: Account[]; onSkip: (next: HTMLElement | null) => void; focusTo: (t: FocusTarget) => void;
}) {
  const budgetId = data.budgetId;
  const openWindow = useOpenWindow();
  const addAccount = useAddAccount();
  const invalidate = useInvalidatePlan();
  const toast = useToast();
  const root = useRef<HTMLElement>(null);
  const sending = useRef(false);

  /** Where the focus goes once `pressed` may have gone (see above), worked out when it is asked. */
  const returnFrom = (pressed: HTMLElement) => {
    const after = root.current ? firstAfter(root.current) : null;
    return (): HTMLElement | null => {
      if (pressed.isConnected) return pressed;
      const card = root.current?.isConnected ? root.current : null;
      if (card) return card.querySelector<HTMLElement>('li[aria-current="step"] .gs-act .btn') ?? card.querySelector<HTMLElement>('#gs-t');
      return after?.isConnected ? after : null;
    };
  };

  /** The dialog gives the focus back to what had it when it opened, so the button pressed takes it first. */
  const opening = (open: (back: () => HTMLElement | null) => void) => (e: MouseEvent<HTMLButtonElement>) => {
    e.currentTarget.focus();
    open(returnFrom(e.currentTarget));
  };

  async function addStarter(pressed: HTMLElement) {
    if (sending.current) { toast(STARTER_ON_WAY); return; }
    sending.current = true;
    const back = returnFrom(pressed);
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
    // Only if the focus is still where the press left it: a person who moved on meanwhile keeps their place.
    focusTo(() => {
      const now = document.activeElement;
      if (now instanceof HTMLElement && now !== document.body && now !== pressed && !root.current?.contains(now)) return now;
      return back() ?? document.body;
    });
  }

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
        {facts.offersSuggestedList && <><button className="btn" type="button" onClick={(e) => void addStarter(e.currentTarget)}>Use a suggested list</button>{' '}</>}
        <button className="btn ghost" type="button" aria-haspopup="dialog" onClick={opening((back) => openWindow({ kind: 'categories', back }))}>Add my own</button>
      </>,
    },
    {
      title: 'Give every dollar a job', done: facts.everyDollarHasAJob,
      why: <>
        Move this month’s money from Unallocated into your categories until it is $0.{' '}
        {facts.stillNeedsAJobCents > 0 && <><b>{formatMoney(facts.stillNeedsAJobCents)}</b> still needs a job.{' '}</>}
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
    <section className="getting-started" aria-labelledby="gs-t" ref={root}>
      <div className="gs-head">
        <div><h2 id="gs-t" tabIndex={-1}>Getting started</h2><p>{INTRO}</p></div>
        <button className="linkbtn" type="button" onClick={() => onSkip(root.current ? firstAfter(root.current) : null)}>Skip</button>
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
                {i === next && <><p>{s.why}</p>{s.act && <div className="gs-act">{s.act}</div>}</>}
              </div>
            </li>
          );
        })}
      </ol>
      <p className="gs-count">{doneCount} of {steps.length} done</p>
    </section>
  );
}
