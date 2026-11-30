import { useMemo, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import type { IsoMonth } from '../../api/types';
import { today } from '../../clock';
import { parseMonthParam, toIsoMonth } from '../../dates';
import { effectiveLayout } from '../../budget/layouts';
import { findCategory, leaves, visibleGroups } from '../../budget/logic';
import { writeTarget } from '../../budget/target';
import type { TextContext } from '../../budget/text';
import { useAccounts, useBudget, useScheduledItems } from '../../queries';
import { useBudgetId } from '../../budgets/scope';
import { useBodyClass } from '../../ui/useBodyClass';
import { PHONE_QUERY, useMediaQuery } from '../../ui/useMediaQuery';
import { Headline } from './Headline';
import { ModeBar } from './ModeBar';
import { ListLayout } from './ListLayout';
import { BoardLayout, ComingUp } from './BoardLayout';
import { RunwayLayout } from './RunwayLayout';
import { ExplainPanel } from './ExplainPanel';
import { CategoryManager } from './CategoryManager';
import { NeedDialog } from './NeedDialog';
import { PageBudgetMenu } from '../../shell/BudgetMenu';
import { useAllocate } from './useAllocate';
import { useBudgetView } from './useBudgetView';
import { useCollapsedGroups } from './useCollapsedGroups';

type Open = { kind: 'categories' } | { kind: 'need'; categoryId: string } | null;

export function BudgetPage() {
  // The budget in the address decides what is read; writes go to `data.budgetId`, the budget whose figures are shown.
  const budgetId = useBudgetId();
  const [view, setView] = useBudgetView(budgetId);
  useBodyClass('plan', view.mode === 'plan');
  // A phone shows the Board whatever was chosen, and the choice is kept for a wider screen (brief 9.2).
  const phone = useMediaQuery(PHONE_QUERY);
  const layout = effectiveLayout(view.layout, phone);
  const [params, setParams] = useSearchParams();
  const currentMonth = toIsoMonth(today());
  const month = parseMonthParam(params.get('month')) ?? currentMonth;
  const setMonth = (m: IsoMonth) => setParams(m === currentMonth ? {} : { month: m }, { replace: true });
  const budget = useBudget(budgetId, month, view.scale, view.mode);
  const { data: scheduledItems = [] } = useScheduledItems(budgetId);
  const { data: accounts = [] } = useAccounts(budgetId);
  const [selected, setSelected] = useState<string | null>(null);
  const [collapsed, setCollapsed] = useState<Set<string>>(new Set());
  // Collapsed groups are display only: the selection, Fund it all and every figure are untouched.
  const [shutGroups, onToggleGroup] = useCollapsedGroups(budgetId);
  const [open, setOpen] = useState<Open>(null);

  const data = budget.data;
  // Every write goes to the month on screen, and none while another month is loading behind it.
  const target = writeTarget(data, budget.isPlaceholderData);
  const allocate = useAllocate(target);
  const shown = useMemo(() => (data ? { ...data, groups: visibleGroups(data.groups) } : undefined), [data]);
  const ctx: TextContext | null = useMemo(() => data ? {
    month: data.month, weeksInMonth: data.weeksInMonth, weekCountWeekday: data.weekCountWeekday,
    scheduled: new Map(scheduledItems.map((s) => [s.id, s])), accounts,
  } : null, [data, scheduledItems, accounts]);

  if (budget.error) return <div className="col"><PageBudgetMenu /><p className="pane pad" role="alert">{budget.error.message}</p></div>;
  if (!shown || !ctx) return <div className="col" aria-busy="true"><PageBudgetMenu /></div>;

  const all = leaves(shown.groups);
  const selectedId = (selected && findCategory(shown.groups, selected) ? selected : null) ?? (all.find((c) => c.need?.kind === 'weekly') ?? all[0])?.id ?? null;
  const selectedCat = selectedId ? findCategory(shown.groups, selectedId) : undefined;
  const toggle = (id: string) => setCollapsed((s) => { const n = new Set(s); if (n.has(id)) n.delete(id); else n.add(id); return n; });
  const needCategory = open?.kind === 'need' && data ? findCategory(data.groups, open.categoryId) : undefined;
  const manage = () => setOpen({ kind: 'categories' });

  return (
    <div className="col">
      <PageBudgetMenu />
      <Headline data={shown} target={target} month={month} view={view} onView={setView} currentMonth={currentMonth} onMonth={setMonth} layoutSwitch={!phone} />
      <ModeBar data={shown} view={view} />
      {layout === 'board' && <ComingUp data={shown} today={today()} />}
      <div className="inner">
        {layout === 'list' && (
          <ListLayout data={shown} view={view} ctx={ctx} selectedId={selectedId} onSelect={setSelected}
            collapsed={collapsed} onToggle={toggle} allocate={allocate} onManage={manage} shutGroups={shutGroups} onToggleGroup={onToggleGroup} />
        )}
        {layout === 'runway' && (
          <RunwayLayout data={shown} view={view} today={today()} selectedId={selectedId} onSelect={setSelected} collapsed={collapsed} onToggle={toggle}
            shutGroups={shutGroups} onToggleGroup={onToggleGroup} />
        )}
        {layout === 'board' && (
          <BoardLayout data={shown} view={view} ctx={ctx} selectedId={selectedId} onSelect={setSelected} onManage={manage}
            shutGroups={shutGroups} onToggleGroup={onToggleGroup} />
        )}
        {selectedCat && (
          <ExplainPanel category={selectedCat} data={shown} view={view} ctx={ctx} allocate={allocate}
            onEditNeed={() => setOpen({ kind: 'need', categoryId: selectedCat.id })} />
        )}
      </div>
      {open?.kind === 'categories' && <CategoryManager budgetId={shown.budgetId} onClose={() => setOpen(null)} />}
      {needCategory && <NeedDialog budgetId={shown.budgetId} category={needCategory} onClose={() => setOpen(null)} />}
    </div>
  );
}
