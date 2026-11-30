import { Fragment } from 'react';
import type { BudgetCategory, BudgetMonth } from '../../api/types';
import { comingUp, meterPercent } from '../../budget/layouts';
import { cadenceText, dueText, type TextContext } from '../../budget/text';
import { dayText } from '../../dates';
import { L } from '../../labels';
import { formatMoney } from '../../money';
import { GroupTwist, type GroupFolding } from './GroupTwist';
import { PILL } from './ListLayout';
import type { BudgetView } from './useBudgetView';

/** The strip of pays and bills in the next three weeks, above the Board's tiles. Dates are the server's. */
export function ComingUp({ data, today }: { data: BudgetMonth; today: Date }) {
  const events = comingUp(data.groups, data.pays, today);
  if (!events.length) return null;
  return (
    <div className="coming" role="group" aria-label="Coming up in the next three weeks">
      {events.map((e) => (
        <div key={e.key} className={e.kind}>
          <small>{dayText(e.date)}</small><b>{e.title}</b>{e.amountCents > 0 ? '+' : ''}{formatMoney(e.amountCents, true)}
        </div>
      ))}
    </div>
  );
}

function Tile({ c, view, ctx, selected, onSelect }: { c: BudgetCategory; view: BudgetView; ctx: TextContext; selected: boolean; onSelect: (id: string) => void }) {
  const f = c.figures;
  const due = dueText(c);
  // The meter and the Now line are month figures, so the two always agree whatever the scale.
  const line = view.mode === 'now'
    ? `${formatMoney(f.allocatedCents, true)} of ${formatMoney(f.monthNeededCents, true)} ${L.needed.toLowerCase()}`
    : `Averages ${formatMoney(f.planCents, true)} a ${view.scale}`;
  return (
    <button type="button" className={'tile ' + PILL[f.status] + (c.items.length ? ' wide' : '') + (selected ? ' sel' : '')}
      aria-current={selected ? 'true' : undefined} onClick={() => onSelect(c.id)}>
      <span>{c.name}</span>
      <span className="big">{formatMoney(f.availableCents, true)}</span>
      {c.items.length > 0 && (
        <ul>
          {c.items.map((k) => <li key={k.id}><span>{k.name}</span><span>{formatMoney(k.figures.availableCents, true)}</span></li>)}
        </ul>
      )}
      <small>{line}</small>
      <small>{due || cadenceText(c, ctx)}</small>
      <span className="meter" aria-hidden="true"><i style={{ width: `${meterPercent(f)}%` }} /></span>
    </button>
  );
}

/** The Board layout: each group's categories as tiles (brief 9.2). Also the phone layout. `data.groups` has hidden categories taken out. */
export function BoardLayout({ data, view, ctx, selectedId, onSelect, onManage, shutGroups, onToggleGroup }: GroupFolding & {
  data: BudgetMonth; view: BudgetView; ctx: TextContext; selectedId: string | null; onSelect: (id: string) => void; onManage: () => void;
}) {
  const groups = data.groups.filter((g) => g.categories.length > 0);
  return (
    <section className="board" aria-label={L.categories}>
      {groups.map((g) => {
        const open = !shutGroups.has(g.id);
        // Headings and tile grids are direct children of the board, as in the mock-up (its CSS keys off h2:first-child).
        // A collapsed group keeps its heading and total; its tiles are hidden.
        return (
          <Fragment key={g.id}>
            {/* Named by the group's name and total only: the fold button has its own name. */}
            <h2 aria-labelledby={`bg-${g.id}-name bg-${g.id}-total`}>
              <span className="gname"><GroupTwist name={g.name} open={open} onToggle={() => onToggleGroup(g.id)} /><span id={`bg-${g.id}-name`}>{g.name}</span></span>
              <span id={`bg-${g.id}-total`}>{formatMoney(g.totals.availableCents, true)} {L.available.toLowerCase()}</span>
            </h2>
            {open && (
              <div className="tiles" role="group" aria-label={g.name}>
                {g.categories.map((c) => <Tile key={c.id} c={c} view={view} ctx={ctx} selected={selectedId === c.id} onSelect={onSelect} />)}
              </div>
            )}
          </Fragment>
        );
      })}
      {!groups.length && <p className="emptynote">Nothing to budget yet. Add a group, such as Bills or Living, then the categories money goes to.</p>}
      <div className="btnrow">
        <button type="button" className="btn ghost" onClick={onManage}>{groups.length ? 'Edit categories' : 'Add groups and categories'}</button>
      </div>
    </section>
  );
}
