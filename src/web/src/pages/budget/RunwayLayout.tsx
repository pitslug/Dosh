import type { CSSProperties, ReactNode } from 'react';
import type { BudgetCategory, BudgetGroup, BudgetMonth, Runway, Scale } from '../../api/types';
import { payFlag, periodHolding, runwayCellClass } from '../../budget/layouts';
import type { EmptyReason } from '../../budget/logic';
import { dayText, toIso } from '../../dates';
import { L, RUNWAY_TEXT } from '../../labels';
import { formatMoney } from '../../money';
import { useRunway } from '../../queries';
import type { RowMenuHooks } from './BudgetRowMenu';
import { EmptyCategories } from './EmptyCategories';
import { GroupTwist, type GroupFolding } from './GroupTwist';
import { HiddenList } from './HiddenList';
import { availableClass } from '../../budget/logic';

/** The Runway's own columns: it always shows weeks (owner, 3 December 2026), whatever the budget table shows. */
const RUNWAY_SCALE: Scale = 'week';

type RunwayRow = Runway['rows'][number];

interface Shared {
  runway: Runway;
  rowsById: Map<string, RunwayRow>;
  selectedId: string | null;
  onSelect: (id: string) => void;
  collapsed: Set<string>;
  onToggle: (id: string) => void;
  rowMenu: RowMenuHooks;
}

const BLANK = ' ';

function Cells({ c, runway, rowsById }: Pick<Shared, 'runway' | 'rowsById'> & { c: BudgetCategory }) {
  const periods = runway.periods;
  const row = rowsById.get(c.id);
  // The runway has rows for leaves with a need and for categories whose line items have one (the server's sums);
  // anything else has nothing to show over time.
  if (!row) return <>{periods.map((p) => <td key={p.start} />)}</>;
  return (
    <>
      {row.cells.map((cell, i) => {
        const p = periods[i];
        if (!p) return null;
        return <td key={p.start} className={runwayCellClass(cell, p, runway.fundedUntil)}><i>{cell.neededCents ? formatMoney(cell.neededCents, true) : BLANK}</i></td>;
      })}
    </>
  );
}

function Row({ c, child, ...shared }: Shared & { c: BudgetCategory; child?: boolean }) {
  const { selectedId, onSelect, collapsed, onToggle, rowMenu } = shared;
  const menu = rowMenu.props(c);
  const open = !collapsed.has(c.id);
  const f = c.figures;
  return (
    <>
      <tr className={'row' + (child ? ' child' : '') + (selectedId === c.id ? ' sel' : '')} tabIndex={0} aria-selected={selectedId === c.id}
        data-cat={menu['data-cat']} onContextMenu={menu.onContextMenu}
        onClick={() => onSelect(c.id)}
        onKeyDown={(e) => { if (e.key === 'Enter' && e.target === e.currentTarget) onSelect(c.id); else menu.onKeyDown(e); }}>
        <td className="name">
          {c.items.length > 0 && (
            <button type="button" className="twist" aria-expanded={open} aria-label={open ? `Hide line items of ${c.name}` : `Show line items of ${c.name}`}
              onClick={(e) => { e.stopPropagation(); onToggle(c.id); }}>{open ? '▾' : '▸'}</button>
          )}
          {rowMenu.name(c, selectedId === c.id)}
        </td>
        <td className="num"><span className={'pill ' + availableClass(f)}>{formatMoney(f.availableCents, true)}</span></td>
        <Cells c={c} {...shared} />
      </tr>
      {open && c.items.map((item) => <Row key={item.id} c={item} child {...shared} />)}
    </>
  );
}

const swatch = (style: CSSProperties) => <i style={style} />;

/**
 * The Runway layout: time across the page, a column per period from the server's runway (brief 9.2). Each cell is what
 * falls due then and whether the category's money already covers it. It always shows Now: Plan belongs to the List alone
 * (owner, 21 December 2026), because an averaged figure is the same in every week. Nothing here works out a date or a figure. `data.groups` is `visibleGroups`: hidden categories out (the server gives those no runway row either).
 */
export function RunwayLayout({ data, empty, today, selectedId, onSelect, collapsed, onToggle, shutGroups, onToggleGroup, rowMenu, allGroups, groupName }: GroupFolding & {
  data: BudgetMonth; empty: EmptyReason | null; today: Date; selectedId: string | null; onSelect: (id: string) => void;
  collapsed: Set<string>; onToggle: (id: string) => void; rowMenu: RowMenuHooks;
  /** The budget as the server sent it: Hidden ({n}) under the last row lists its hidden categories (owner, 4 December 2026). */
  allGroups: BudgetGroup[];
  /** A group's name on its heading: the group panel's button (owner, 4 December 2026). */
  groupName?: (g: BudgetGroup) => ReactNode;
}) {
  // Its own read at its own scale, under a key of its own: the table's month read is never its placeholder.
  const runwayQuery = useRunway(data.budgetId, data.month, RUNWAY_SCALE);
  const runway = runwayQuery.data;
  const error = runwayQuery.error;
  if (error) return <section className="pane runway" aria-label="Runway"><p className="emptynote" role="alert">{error.message}</p></section>;
  if (!runway) return <section className="pane runway" aria-busy="true" aria-label="Runway" />;

  const periods = runway.periods;
  const cur = periodHolding(periods, toIso(today));
  const edge = periodHolding(periods, runway.fundedUntil);
  const shared: Shared = {
    runway, rowsById: new Map(runway.rows.map((r) => [r.categoryId, r])), selectedId, onSelect, collapsed, onToggle, rowMenu,
  };
  // Every group `visibleGroups` keeps: one with a shown category, or one with no categories at all (owner, 4 December 2026).
  const groups = data.groups;
  // While another month loads, the old columns stay on screen: dim them and say so, so they are never read as the new month's.
  const stale = runwayQuery.isPlaceholderData;

  return (
    <section className={'pane runway' + (stale ? ' stale' : '')} aria-label="Runway" aria-busy={stale || undefined}>
      <table>
        <thead>
          <tr>
            <th>{L.category}</th>
            <th className="num">{L.available}</th>
            {periods.map((p, i) => (
              <th key={p.start} className={'per' + (i === cur ? ' cur' : '') + (i === edge ? ' edge' : '')}>
                {p.label}{p.pays.length > 0 && <span className="payflag">{payFlag(p)}</span>}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          <tr className="payrow">
            <td>{RUNWAY_TEXT.payRow}</td>
            <td />
            {periods.map((p) => <td key={p.start} className="cell">{p.payCents ? formatMoney(p.payCents, true) : ''}</td>)}
          </tr>
          {groups.map((g) => (
            <GroupRows key={g.id} id={g.id} name={g.name} label={groupName?.(allGroups.find((x) => x.id === g.id) ?? g)} span={periods.length + 2} categories={g.categories} shared={shared}
              open={!shutGroups.has(g.id)} onFold={() => onToggleGroup(g.id)} />
          ))}
        </tbody>
      </table>
      <HiddenList groups={allGroups} budgetId={data.budgetId} />
      {empty && <EmptyCategories reason={empty} />}
      <div className="legend">
        <span>{swatch({ background: 'var(--now-bg)' })}{RUNWAY_TEXT.moneyThere}</span>
        <span>{swatch({ background: 'repeating-linear-gradient(135deg,#fff 0 5px,#c9d2d0 5px 6px)' })}{RUNWAY_TEXT.notFunded}</span>
        <span>{swatch({ outline: '2px solid var(--ink)', outlineOffset: -2 })}{RUNWAY_TEXT.billFalls}</span>
        <span>{swatch({ outline: '2px solid var(--over)', outlineOffset: -2 })}{RUNWAY_TEXT.billNotCovered}</span>
        <span>{swatch({ width: 3, background: 'var(--over)' })}{RUNWAY_TEXT.fundedLine}, {dayText(runway.fundedUntil)}</span>
      </div>
    </section>
  );
}

function GroupRows({ id, name, label, span, categories, shared, open, onFold }: {
  id: string; name: string; label?: ReactNode; span: number; categories: BudgetCategory[]; shared: Shared; open: boolean; onFold: () => void;
}) {
  return (
    <>
      <tr className="group" data-group={id}><td colSpan={span}><GroupTwist name={name} open={open} onToggle={onFold} />{label ?? name}</td></tr>
      {open && categories.map((c) => <Row key={c.id} c={c} {...shared} />)}
    </>
  );
}
