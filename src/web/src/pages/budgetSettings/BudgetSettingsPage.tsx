import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useLocation } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../../api';
import type { Budget, Weekday } from '../../api/types';
import { CATEGORIES_SECTION_ID, PAY_SECTION_ID, PAYEES_SECTION_ID } from '../../budgets/paths';
import { useBudgetId } from '../../budgets/scope';
import { today } from '../../clock';
import { monthTitle, toIsoMonth, WEEKDAY_NAME, WEEKDAYS } from '../../dates';
import { L } from '../../labels';
import { keys, useBudget, useBudgets, useCategories, useMe } from '../../queries';
import { reportBudgetGone } from '../../api/budgetGone';
import { useToast } from '../../ui/Toast';
import { CategoryManager } from './CategoryManager';
import { PayManager } from './PayManager';
import { YnabImportSection } from './YnabImport';
import { PayeesSection } from './Payees';

/**
 * Budget settings, `/b/{budgetId}/settings` (SPEC 4.10): the settings of the open budget only, reached from the budget
 * menu. Its name (renamed by an administrator), the weekday weeks are counted by, its categories, its income (its pays), its payees and, for an administrator, import. The budget in the address
 * decides what is read; every write goes to the budget on screen, from the server's list.
 */
export function BudgetSettingsPage() {
  const budgetId = useBudgetId();
  const { data: budgets, error } = useBudgets();
  const isAdmin = useMe().data?.isAdmin ?? false;
  const budget = budgets?.find((b) => b.id === budgetId);
  const loaded = budget !== undefined;
  const gone = budgets !== undefined && !loaded;
  const { hash, key } = useLocation();
  // Whether the categories, which sit above Income and Payees, have arrived (or failed): a boolean, so a later refetch
  // changes nothing here.
  const categoriesSettled = !useCategories(budgetId).isPending;
  const payTitle = useRef<HTMLHeadingElement>(null);
  const categoriesTitle = useRef<HTMLHeadingElement>(null);
  const payeesTitle = useRef<HTMLHeadingElement>(null);

  // The budget menu's Categories, Income and Payees, the budget page's Add groups and categories and Set up pay, come
  // here with #categories, #pay or #payees: go to that section, once per arrival. It depends on the page having loaded,
  // not on the budget's data, so a refetch after a change never moves the focus. It also waits for the categories:
  // drawn after the scroll, they would push a section below them off screen (Safari does not anchor the scroll).
  useEffect(() => {
    if (!loaded || !categoriesSettled) return;
    const titles: Record<string, HTMLHeadingElement | null> = {
      [`#${CATEGORIES_SECTION_ID}`]: categoriesTitle.current, [`#${PAY_SECTION_ID}`]: payTitle.current, [`#${PAYEES_SECTION_ID}`]: payeesTitle.current,
    };
    const title = titles[hash] ?? null;
    title?.scrollIntoView?.({ block: 'start' });
    title?.focus();
  }, [hash, key, loaded, categoriesSettled]);

  // The list no longer has this budget: it was deleted, or this person lost sight of it. Reported as any other vanished
  // budget, so the page leaves and the budget is forgotten (useBudgetGone).
  useEffect(() => { if (gone) reportBudgetGone(budgetId); }, [gone, budgetId]);

  if (error) return <div className="pane setpane"><p className="err" role="alert">{error.message}</p></div>;
  if (!budget) return <div className="pane setpane" aria-busy="true" />;

  return (
    <div className="pane setpane">
      <section aria-labelledby="bs-title">
        <div className="sechead">
          <h1 id="bs-title" tabIndex={-1}>{L.budgetSettings}</h1>
          <p>Settings for {budget.name}. They apply to everyone who uses it. Who can sign in, and creating or deleting budgets, are in {L.settings}.</p>
        </div>
        <NameSetting budget={budget} isAdmin={isAdmin} />
        <WeekdaySetting budget={budget} />
      </section>
      {/* Anyone who can see the budget. */}
      <section aria-labelledby="categories-title" id={CATEGORIES_SECTION_ID}>
        <div className="sechead">
          <h2 id="categories-title" tabIndex={-1} ref={categoriesTitle}>{L.categories}</h2>
          <p>The groups and categories money is allocated to. Money goes to a category, or to its line items when it has some. Hidden categories stay in the totals but leave the budget page.</p>
        </div>
        {/* Keyed by budget, so a rename or a new line item left open never carries over to another budget. */}
        <CategoryManager key={budget.id} budgetId={budget.id} />
      </section>
      <section aria-labelledby="pay-title" id={PAY_SECTION_ID}>
        <div className="sechead">
          <h2 id="pay-title" tabIndex={-1} ref={payTitle}>{L.income}</h2>
          <p>Each pay and when it arrives. It feeds the weeks until pay, the coming-up strip, the Runway and the {L.plan} totals.</p>
        </div>
        {/* Keyed by budget, so a form left open never carries over to another budget. */}
        <PayManager key={budget.id} budgetId={budget.id} />
      </section>
      {/* Anyone who can see the budget. Keyed by budget, so nothing selected or typed carries over to another. */}
      <PayeesSection key={budget.id} budget={budget} titleRef={payeesTitle} />
      {/* Administrators only, and last; the server remains the authority. */}
      {isAdmin && <YnabImportSection key={budget.id} budget={budget} />}
    </div>
  );
}

/** The budget's name. Only an administrator can rename it, so a member sees the name and no control. */
function NameSetting({ budget: b, isAdmin }: { budget: Budget; isAdmin: boolean }) {
  const qc = useQueryClient();
  const toast = useToast();
  const [name, setName] = useState(b.name);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  // A rename made elsewhere (or this one, once saved) shows here.
  useEffect(() => { setName(b.name); }, [b.name]);

  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setProblem('');
    try {
      // The budget comes from the list on screen.
      const renamed = await api.renameBudget(b.id, name.trim());
      qc.setQueryData<Budget[]>(keys.budgets, (old) => old?.map((x) => (x.id === renamed.id ? renamed : x)));
      void qc.invalidateQueries({ queryKey: keys.budgets });
      toast('Budget renamed');
    } catch (err) {
      setProblem(errorText(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="setting">
      <div>
        <h2>{isAdmin ? <label htmlFor="bs-name">Name</label> : 'Name'}</h2>
        <p className="note">
          {isAdmin
            ? 'Shown at the top of the side panel and in the budget menu, for everyone who uses this budget. Up to 60 characters.'
            : 'Shown at the top of the side panel and in the budget menu. An administrator can rename it.'}
        </p>
      </div>
      <div className="field sm">
        {isAdmin ? (
          <form className="namerow" onSubmit={(e) => void save(e)}>
            <input id="bs-name" value={name} autoComplete="off" onChange={(e) => setName(e.target.value)} />
            <button type="submit" className="btn blue sm" disabled={busy || !name.trim() || name.trim() === b.name}>Save name</button>
          </form>
        ) : <p className="shown">{b.name}</p>}
        {problem && <p className="err" role="alert">{problem}</p>}
      </div>
    </div>
  );
}

/** The weekday weeks are counted by, which anyone who can see the budget may change. */
function WeekdaySetting({ budget: b }: { budget: Budget }) {
  const qc = useQueryClient();
  const toast = useToast();
  const [problem, setProblem] = useState('');
  // How many weeks this month has under the setting is the server's figure, not worked out here.
  const month = toIsoMonth(today());
  const { data: figures } = useBudget(b.id, month, 'month', 'now');

  async function weekday(w: Weekday) {
    setProblem('');
    try {
      // The budget comes from the list on screen, not the address.
      await api.forBudget(b.id).updateSettings({ weekCountWeekday: w });
      await Promise.all([
        qc.invalidateQueries({ queryKey: keys.budgets }), qc.invalidateQueries({ queryKey: keys.settings(b.id) }), qc.invalidateQueries({ queryKey: keys.budgetAll(b.id) }),
      ]);
      toast(`${b.name}: weeks are now counted by ${WEEKDAY_NAME[w]}s`);
    } catch (e) {
      setProblem(errorText(e));
    }
  }

  return (
    <div className="setting">
      <div>
        <h2><label htmlFor="bs-weekday">Weekday used to count weeks</label></h2>
        <p className="note">
          A weekly amount needs one week of money for each time this weekday falls in the month, so some months need 4 weeks and some 5.
          Pick the day most of your weekly spending is counted from, usually payday.
        </p>
      </div>
      <div className="field sm">
        <select id="bs-weekday" value={b.weekCountWeekday} onChange={(e) => void weekday(e.target.value as Weekday)}>
          {WEEKDAYS.map((w) => <option key={w} value={w}>{WEEKDAY_NAME[w]}</option>)}
        </select>
        {figures && figures.budgetId === b.id && figures.weekCountWeekday === b.weekCountWeekday && <small>{monthTitle(month)} has {figures.weeksInMonth} of them.</small>}
        {problem && <p className="err" role="alert">{problem}</p>}
      </div>
    </div>
  );
}
