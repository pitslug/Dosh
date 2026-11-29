import { useMemo, useState } from 'react';
import { today } from '../../clock';
import { toIsoMonth } from '../../dates';
import { findCategory, leaves } from '../../budget/logic';
import type { TextContext } from '../../budget/text';
import { useAccounts, useBudget, useScheduledItems } from '../../queries';
import { useBodyClass } from '../../ui/useBodyClass';
import { Headline } from './Headline';
import { ModeBar } from './ModeBar';
import { ListLayout } from './ListLayout';
import { ExplainPanel } from './ExplainPanel';
import { useAllocate } from './useAllocate';
import { useBudgetView } from './useBudgetView';

export function BudgetPage() {
  const [view, setView] = useBudgetView();
  useBodyClass('plan', view.mode === 'plan');
  const month = toIsoMonth(today());
  const budget = useBudget(month, view.scale, view.mode);
  // Month-scale Now figures: the explain panel's "in December" lines and the
  // Underfunded total are month figures whatever scale is showing.
  const monthBudget = useBudget(month, 'month', 'now');
  const { data: scheduledItems = [] } = useScheduledItems();
  const { data: accounts = [] } = useAccounts();
  const [selected, setSelected] = useState<string | null>(null);
  const [collapsed, setCollapsed] = useState<Set<string>>(new Set());
  const allocate = useAllocate(month);

  const data = budget.data;
  const ctx: TextContext | null = useMemo(() => data ? {
    month, weeksInMonth: data.weeksInMonth, weekCountWeekday: data.weekCountWeekday,
    scheduled: new Map(scheduledItems.map((s) => [s.id, s])), accounts,
  } : null, [data, month, scheduledItems, accounts]);

  if (budget.error) return <div className="col"><p className="pane pad" role="alert">{budget.error.message}</p></div>;
  if (!data || !ctx) return <div className="col" aria-busy="true" />;

  const all = leaves(data.groups);
  const selectedId = selected ?? (all.find((c) => c.need?.kind === 'weekly') ?? all[0])?.id ?? null;
  const selectedCat = selectedId ? findCategory(data.groups, selectedId) : undefined;
  const monthCat = selectedId && monthBudget.data ? findCategory(monthBudget.data.groups, selectedId) : undefined;
  const toggle = (id: string) => setCollapsed((s) => { const n = new Set(s); if (n.has(id)) n.delete(id); else n.add(id); return n; });

  return (
    <div className="col">
      <Headline data={data} monthData={monthBudget.data} view={view} onView={setView} />
      <ModeBar data={data} view={view} scheduledItems={scheduledItems} />
      <div className="inner">
        {view.layout === 'list' && (
          <ListLayout data={data} view={view} ctx={ctx} selectedId={selectedId} onSelect={setSelected}
            collapsed={collapsed} onToggle={toggle} allocate={allocate} scheduledItems={scheduledItems} />
        )}
        {selectedCat && <ExplainPanel category={selectedCat} monthCategory={monthCat} data={data} view={view} ctx={ctx} allocate={allocate} />}
      </div>
    </div>
  );
}
