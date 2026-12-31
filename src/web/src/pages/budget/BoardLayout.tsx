import { Fragment, type KeyboardEvent, type MouseEvent } from 'react';
import type { BudgetCategory, BudgetMonth } from '../../api/types';
import { comingEvents, meterPercent } from '../../budget/layouts';
import type { EmptyReason } from '../../budget/logic';
import { cadenceText, dueText, type TextContext } from '../../budget/text';
import { dayText } from '../../dates';
import { COMING_UP_TITLE, COVERED_MARK, L } from '../../labels';
import { formatMoney } from '../../money';
import type { RowMenuHooks } from './BudgetRowMenu';
import { EmptyCategories } from './EmptyCategories';
import { GroupTwist, type GroupFolding } from './GroupTwist';
import { pillClass } from '../../budget/logic';
import { holdRepeat } from '../../ui/heldKeys';
import type { OnPress } from './rowPress';

/** The strip of pays and needs falling due in the next three weeks, above the Board's tiles: the server's list as sent. */
export function ComingUp({ data }: { data: BudgetMonth }) {
  const events = comingEvents(data.comingUp);
  if (!events.length) return null;
  return (
    <div className="coming" role="group" aria-label={COMING_UP_TITLE}>
      {events.map((e) => (
        <div key={e.key} className={e.kind}>
          <small>{dayText(e.date)}</small><b>{e.title}</b>{e.amountCents > 0 ? '+' : ''}{formatMoney(e.amountCents, true)}
          {e.covered && <span className="covered">{COVERED_MARK}</span>}
        </div>
      ))}
    </div>
  );
}

function Tile({ c, ctx, selected, onPress, rowMenu }: {
  c: BudgetCategory; ctx: TextContext; selected: boolean; onPress: OnPress; rowMenu: RowMenuHooks;
}) {
  const menu = rowMenu.props(c);
  // While Rename's box is in it, the tile is not a button: a box cannot sit inside one.
  const Tag = rowMenu.renaming(c) ? 'div' : 'button';
  // A button's own Enter and Space are its click; a held one would choose and clear the tile over and over.
  const onKeyDown = (e: KeyboardEvent<HTMLElement>) => {
    if (e.target === e.currentTarget && e.key === 'Escape' && selected) { e.preventDefault(); if (!e.repeat) onPress(c.id); return; }
    if (Tag === 'button') holdRepeat(e);
    if (!e.defaultPrevented) menu.onKeyDown(e);
  };
  const f = c.figures;
  const due = dueText(c);
  // The meter and the line are month figures, so the two always agree. The Board always shows Now: Plan belongs to the
  // List alone (owner, 21 December 2026).
  const line = `${formatMoney(f.allocatedCents, true)} of ${formatMoney(f.monthNeededCents, true)} ${L.needed.toLowerCase()}`;
  return (
    <Tag type={Tag === 'button' ? 'button' : undefined} className={'tile ' + pillClass(c) + (c.items.length ? ' wide' : '') + (selected ? ' sel' : '')}
      aria-current={selected ? 'true' : undefined} {...menu} onClick={(e: MouseEvent<HTMLElement>) => onPress(c.id, e.detail > 1)} onKeyDown={onKeyDown}>
      <span>{rowMenu.name(c)}</span>
      <span className="big">{formatMoney(f.availableCents, true)}</span>
      {/* Spans, not a list: a button may hold phrasing content only. */}
      {c.items.length > 0 && (
        <span className="kids">
          {c.items.map((k) => <span key={k.id} className="kid"><span>{k.name}</span><span>{formatMoney(k.figures.availableCents, true)}</span></span>)}
        </span>
      )}
      <small>{line}</small>
      <small>{due || cadenceText(c, ctx)}</small>
      <span className="meter" aria-hidden="true"><i style={{ width: `${meterPercent(f)}%` }} /></span>
    </Tag>
  );
}

/** The Board layout: each group's categories as tiles (brief 9.2). Also the phone layout. `data.groups` is `visibleGroups`: hidden categories out (owner, 4 December 2026). */
export function BoardLayout({ data, empty, ctx, selectedId, onPress, shutGroups, onToggleGroup, rowMenu }: GroupFolding & {
  data: BudgetMonth; empty: EmptyReason | null; ctx: TextContext; selectedId: string | null; onPress: OnPress;
  rowMenu: RowMenuHooks;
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
                {g.categories.map((c) => <Tile key={c.id} c={c} ctx={ctx} selected={selectedId === c.id} onPress={onPress} rowMenu={rowMenu} />)}
              </div>
            )}
          </Fragment>
        );
      })}
      {empty && <EmptyCategories reason={empty} />}
    </section>
  );
}
