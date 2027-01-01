import { useId, type ReactNode } from 'react';
import type { BudgetCategory, BudgetGroup, BudgetMonth, Figures } from '../../api/types';
import { availableClass } from '../../budget/logic';
import { shareOfPay, type EmptyReason } from '../../budget/logic';
import { cadenceText, dueText, type TextContext } from '../../budget/text';
import { BUFFER_TEXT, L, PRIORITY_MARK } from '../../labels';
import { formatMoney } from '../../money';
import { AllocCell } from './AllocCell';
import { BufferMark } from './BufferPanel';
import type { RowMenuHooks } from './BudgetRowMenu';
import { EmptyCategories } from './EmptyCategories';
import { HiddenList } from './HiddenList';
import { GroupTwist, type GroupFolding } from './GroupTwist';
import { MoveFigure } from './MoveBox';
import type { Allocate } from './useAllocate';
import type { BudgetView } from './useBudgetView';
import type { Mover } from './useMove';
import { rowPress, type OnPress } from './rowPress';

interface RowProps {
  c: BudgetCategory;
  child?: boolean;
  view: BudgetView;
  ctx: TextContext;
  payCents: number;
  selectedId: string | null;
  /** Chooses the category (its Allocated box opening); a press on the row itself is `onPress`. */
  onSelect: (id: string) => void;
  onPress: OnPress;
  collapsed: Set<string>;
  onToggle: (id: string) => void;
  allocate: Allocate;
  mover: Mover;
  /** The row menu's right-click and keys, and the name or Rename's box. */
  rowMenu: RowMenuHooks;
  /** The id of the description the buffer's row is read with (its mark's words), when a buffer is in effect. */
  bufferNote?: { categoryId: string; id: string } | null;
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

function Row({ c, child, view, ctx, payCents, selectedId, onSelect, onPress, collapsed, onToggle, allocate, mover, rowMenu, bufferNote }: RowProps) {
  const isBuffer = bufferNote?.categoryId === c.id;
  const menu = rowMenu.props(c);
  const open = !collapsed.has(c.id);
  const due = dueText(c);
  const f = c.figures;
  return (
    <>
      <tr className={'row' + (child ? ' child' : '') + (selectedId === c.id ? ' sel' : '')} tabIndex={0}
        aria-selected={selectedId === c.id} aria-describedby={isBuffer ? bufferNote?.id : undefined} data-cat={menu['data-cat']} onContextMenu={menu.onContextMenu}
        {...rowPress(c.id, selectedId === c.id, onPress, menu.onKeyDown)}>
        <td className="name">
          {c.items.length > 0 && (
            <button type="button" className="twist" aria-expanded={open} aria-label={open ? `Hide line items of ${c.name}` : `Show line items of ${c.name}`}
              onClick={(e) => { e.stopPropagation(); onToggle(c.id); }}>{open ? '▾' : '▸'}</button>
          )}
          {rowMenu.name(c, selectedId === c.id)}
          {isBuffer && <BufferMark />}
          {PRIORITY_MARK[c.priority] && <span className="prio">{PRIORITY_MARK[c.priority]}</span>}
          <small>{cadenceText(c, ctx)}{due ? ', ' + due.charAt(0).toLowerCase() + due.slice(1) : ''}</small>
        </td>
        <FigureCells f={f} view={view} payCents={payCents}
          allocCell={<AllocCell category={c} where="row" allocate={allocate} onOpen={() => onSelect(c.id)} />} />
        {/* Clicking Available opens the move box; a parent that only totals its line items keeps a plain figure. */}
        <td className="num"><MoveFigure category={c} mover={mover} mayEdit={ctx.mayEdit} className={'pill ' + availableClass(c)}>{formatMoney(f.availableCents)}</MoveFigure></td>
      </tr>
      {open && c.items.map((item) => (
        <Row key={item.id} c={item} child view={view} ctx={ctx} payCents={payCents} selectedId={selectedId} onSelect={onSelect} onPress={onPress}
          collapsed={collapsed} onToggle={onToggle} allocate={allocate} mover={mover} rowMenu={rowMenu} bufferNote={bufferNote} />
      ))}
    </>
  );
}

/**
 * The List layout. `data.groups` is `visibleGroups`: hidden categories out. A collapsed group keeps its totals row. Under the
 * last group, Hidden ({n}) lists the hidden ones from `allGroups`, the budget as the server sent it (owner, 4 December 2026).
 */
export function ListLayout({ shutGroups, onToggleGroup, allGroups, groupName, ...props }: Omit<RowProps, 'c' | 'child' | 'payCents'> & GroupFolding & {
  data: BudgetMonth; empty: EmptyReason | null; allGroups: BudgetGroup[];
  /** A group's name on its heading: the group panel's button (as sent, so it knows the group's hidden categories). */
  groupName?: (g: BudgetGroup) => ReactNode;
}) {
  const { data, view, empty } = props;
  const payCents = data.planPayCents;
  const noteId = useId();
  // The buffer's mark is aria-hidden: its words are the row's description, kept outside the table.
  const bufferNote = data.buffer?.inEffect ? { categoryId: data.buffer.categoryId, id: noteId } : null;
  return (
    <section className="pane" style={{ overflow: 'auto' }} aria-label={L.categories}>
      <table>
        <thead>
          <tr>
            <th>{L.category}</th>
            {view.mode === 'now' ? (
              <><th className="num">{L.needed}</th><th className="num hide-s">{L.allocated}</th><th className="num hide-s">{L.spent}</th><th className="num">{L.available}</th></>
            ) : (
              <><th className="num">Averaged cost a month</th><th className="num hide-s">Share of pay</th><th className="num">{L.available} <span className="tag now">{L.actual}</span></th></>
            )}
          </tr>
        </thead>
        <tbody>
          {/* Every group `visibleGroups` keeps: one with a shown category, or one with no categories at all (owner, 4 December 2026). */}
          {data.groups.map((g) => (
            <GroupRows key={g.id} {...props} bufferNote={bufferNote} payCents={payCents} id={g.id} name={g.name} totals={g.totals} categories={g.categories}
              label={groupName?.(allGroups.find((x) => x.id === g.id) ?? g)} open={!shutGroups.has(g.id)} onFold={() => onToggleGroup(g.id)} />
          ))}
        </tbody>
      </table>
      <HiddenList groups={allGroups} budgetId={data.budgetId} />
      {bufferNote && <span id={bufferNote.id} className="sr-only">{BUFFER_TEXT.mark}</span>}
      {empty && <EmptyCategories reason={empty} />}
    </section>
  );
}

function GroupRows({ id, name, label, totals, categories, open, onFold, ...rest }: Omit<RowProps, 'c' | 'child'> & {
  id: string; name: string; label?: ReactNode; totals: Figures; categories: BudgetCategory[]; open: boolean; onFold: () => void;
}) {
  return (
    <>
      <tr className="group" data-group={id}>
        <td><GroupTwist name={name} open={open} onToggle={onFold} />{label ?? name}</td>
        <FigureCells f={totals} view={rest.view} payCents={rest.payCents} />
        <td className="num">{formatMoney(totals.availableCents)}</td>
      </tr>
      {open && categories.map((c) => <Row key={c.id} c={c} {...rest} />)}
    </>
  );
}
