import type { ReactNode } from 'react';
import type { BudgetCategory, BudgetMonth, Figures } from '../../api/types';
import { shareOfPay } from '../../budget/logic';
import { cadenceText, dueText, type TextContext } from '../../budget/text';
import { L, PRIORITY_MARK } from '../../labels';
import { formatMoney } from '../../money';
import { AllocCell } from './AllocCell';
import { GroupTwist, type GroupFolding } from './GroupTwist';
import type { Allocate } from './useAllocate';
import type { BudgetView } from './useBudgetView';

export const PILL = { covered: 'ok', short: 'short', overspent: 'over' } as const;

interface RowProps {
  c: BudgetCategory;
  child?: boolean;
  view: BudgetView;
  ctx: TextContext;
  payCents: number;
  selectedId: string | null;
  onSelect: (id: string) => void;
  collapsed: Set<string>;
  onToggle: (id: string) => void;
  allocate: Allocate;
}

function FigureCells({ f, view, payCents, allocCell }: { f: Figures; view: BudgetView; payCents: number; allocCell?: ReactNode }) {
  if (view.mode === 'plan') {
    return <><td className="num">{formatMoney(f.planCents)}</td><td className="num hide-s">{shareOfPay(f.planCents, payCents)}</td></>;
  }
  return (
    <>
      <td className="num">{formatMoney(f.neededCents)}</td>
      <td className="num hide-s">{allocCell ?? formatMoney(f.allocatedCents)}</td>
      <td className="num hide-s">{formatMoney(-f.activityCents)}</td>
    </>
  );
}

function Row({ c, child, view, ctx, payCents, selectedId, onSelect, collapsed, onToggle, allocate }: RowProps) {
  const open = !collapsed.has(c.id);
  const due = dueText(c);
  const f = c.figures;
  return (
    <>
      <tr className={'row' + (child ? ' child' : '') + (selectedId === c.id ? ' sel' : '')} tabIndex={0}
        aria-selected={selectedId === c.id}
        onClick={() => onSelect(c.id)}
        onKeyDown={(e) => { if (e.key === 'Enter' && e.target === e.currentTarget) onSelect(c.id); }}>
        <td className="name">
          {c.items.length > 0 && (
            <button type="button" className="twist" aria-expanded={open} aria-label={open ? `Hide line items of ${c.name}` : `Show line items of ${c.name}`}
              onClick={(e) => { e.stopPropagation(); onToggle(c.id); }}>{open ? '▾' : '▸'}</button>
          )}
          {c.name}
          {PRIORITY_MARK[c.priority] && <span className="prio">{PRIORITY_MARK[c.priority]}</span>}
          <small>{cadenceText(c, ctx)}{due ? ', ' + due.charAt(0).toLowerCase() + due.slice(1) : ''}</small>
        </td>
        <FigureCells f={f} view={view} payCents={payCents}
          allocCell={<AllocCell category={c} where="row" allocate={allocate} />} />
        <td className="num"><span className={'pill ' + PILL[f.status]}>{formatMoney(f.availableCents)}</span></td>
      </tr>
      {open && c.items.map((item) => (
        <Row key={item.id} c={item} child view={view} ctx={ctx} payCents={payCents} selectedId={selectedId} onSelect={onSelect}
          collapsed={collapsed} onToggle={onToggle} allocate={allocate} />
      ))}
    </>
  );
}

/** The List layout. `data.groups` should already have hidden categories taken out. A collapsed group keeps its totals row. */
export function ListLayout({ shutGroups, onToggleGroup, ...props }: Omit<RowProps, 'c' | 'child' | 'payCents'> & GroupFolding & { data: BudgetMonth; onManage: () => void }) {
  const { data, view, onManage } = props;
  const payCents = data.planPayCents;
  const per = view.scale;
  const empty = data.groups.every((g) => g.categories.length === 0);
  return (
    <section className="pane" style={{ overflow: 'auto' }} aria-label={L.categories}>
      <table>
        <thead>
          <tr>
            <th>{L.category}</th>
            {view.mode === 'now' ? (
              <><th className="num">{L.needed}</th><th className="num hide-s">{L.allocated}</th><th className="num hide-s">{L.spent}</th><th className="num">{L.available}</th></>
            ) : (
              <><th className="num">Averaged cost a {per}</th><th className="num hide-s">Share of pay</th><th className="num">{L.available} <span className="tag now">{L.actual}</span></th></>
            )}
          </tr>
        </thead>
        <tbody>
          {data.groups.filter((g) => g.categories.length > 0).map((g) => (
            <GroupRows key={g.id} {...props} payCents={payCents} name={g.name} totals={g.totals} categories={g.categories}
              open={!shutGroups.has(g.id)} onFold={() => onToggleGroup(g.id)} />
          ))}
        </tbody>
      </table>
      {empty && (
        <div className="emptynote">
          <p>Nothing to budget yet. Add a group, such as Bills or Living, then the categories money goes to.</p>
        </div>
      )}
      <div className="listfoot">
        <button type="button" className="btn ghost" onClick={onManage}>{empty ? 'Add groups and categories' : 'Edit categories'}</button>
      </div>
    </section>
  );
}

function GroupRows({ name, totals, categories, open, onFold, ...rest }: Omit<RowProps, 'c' | 'child'> & {
  name: string; totals: Figures; categories: BudgetCategory[]; open: boolean; onFold: () => void;
}) {
  return (
    <>
      <tr className="group">
        <td><GroupTwist name={name} open={open} onToggle={onFold} />{name}</td>
        <FigureCells f={totals} view={rest.view} payCents={rest.payCents} />
        <td className="num">{formatMoney(totals.availableCents)}</td>
      </tr>
      {open && categories.map((c) => <Row key={c.id} c={c} {...rest} />)}
    </>
  );
}
