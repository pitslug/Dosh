import { useEffect, useState, type FormEvent } from 'react';
import { Navigate } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../../api';
import type { Budget, Weekday } from '../../api/types';
import { useBudgetId } from '../../budgets/scope';
import { budgetPath } from '../../budgets/paths';
import { today } from '../../clock';
import { monthTitle, toIsoMonth, WEEKDAY_NAME, WEEKDAYS } from '../../dates';
import { L } from '../../labels';
import { keys, refreshAfterWrite, useBudget, useBudgets, useMe } from '../../queries';
import { reportBudgetGone } from '../../api/budgetGone';
import { useToast } from '../../ui/Toast';
import { InfoTip } from '../../ui/InfoTip';
import { BufferSetting } from './BufferSetting';
import { YnabImportSection } from './YnabImport';
import { BankFeedConnections } from './BankFeedConnections';
import { AssistantSection } from './AssistantSection';

/**
 * Budget settings, `/b/{budgetId}/settings` (SPEC 4.10): the settings of the open budget only, reached from the budget
 * menu. Its name (renamed by an administrator), the weekday weeks are counted by, its monthly buffer and, for an
 * administrator, its bank feed connections, AI assistant and import. Its
 * categories, income and payees are windows over any of its pages, opened from the budget menu (owner, 2 December 2026),
 * so an old link to `#categories`, `#pay` or `#payees` simply shows this page. The budget in the address decides what is
 * read; every write goes to the budget on screen, from the server's list. Someone who may only view the budget has none: the address
 * goes to its budget page (SPEC 4.39).
 */
export function BudgetSettingsPage() {
  const budgetId = useBudgetId();
  const { data: budgets, error } = useBudgets();
  const isAdmin = useMe().data?.isAdmin ?? false;
  const budget = budgets?.find((b) => b.id === budgetId);
  const loaded = budget !== undefined;
  const gone = budgets !== undefined && !loaded;
  // The list no longer has this budget: it was deleted, or this person lost sight of it. Reported as any other vanished
  // budget, so the page leaves and the budget is forgotten (useBudgetGone).
  useEffect(() => { if (gone) reportBudgetGone(budgetId); }, [gone, budgetId]);

  if (error) return <div className="pane setpane"><p className="err" role="alert">{error.message}</p></div>;
  if (!budget) return <div className="pane setpane" aria-busy="true" />;
  if (!budget.canEdit) return <Navigate to={budgetPath(budgetId)} replace />;

  return (
    <div className="pane setpane">
      <section aria-labelledby="bs-title">
        <div className="sechead">
          <h1 id="bs-title" tabIndex={-1}>{L.budgetSettings}</h1>
          <p>Settings for {budget.name}, for everyone who uses it.</p>
        </div>
        <NameSetting budget={budget} isAdmin={isAdmin} />
        <WeekdaySetting budget={budget} />
        <BufferSetting key={budget.id} budget={budget} />
      </section>
      {/* Administrators only; the server remains the authority. Bank feed connections, the AI assistant, then import, last. */}
      {isAdmin && <BankFeedConnections key={`fc-${budget.id}`} budgetId={budget.id} />}
      {isAdmin && <AssistantSection key={`ai-${budget.id}`} budgetId={budget.id} />}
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
            ? 'Up to 60 characters.'
            : 'An administrator can rename it.'}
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
      // Every budget figure may move: refreshed so no read begun before the change lands as current.
      await Promise.all([qc.invalidateQueries({ queryKey: keys.budgets }), refreshAfterWrite(qc, b.id, [keys.settings(b.id), keys.budgetAll(b.id)])]);
      toast(`${b.name}: weeks are now counted by ${WEEKDAY_NAME[w]}s`);
    } catch (e) {
      setProblem(errorText(e));
    }
  }

  return (
    <div className="setting">
      <div>
        <h2>
          <label htmlFor="bs-weekday">Week counted by</label>{' '}
          <InfoTip label="About the weekday">
            <span>A weekly amount needs a week of money each time this day falls in the month, so 4 or 5 weeks.</span>
            <span>Usually payday.</span>
          </InfoTip>
        </h2>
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
