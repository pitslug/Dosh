import { useId, type MouseEvent, type ReactNode } from 'react';
import type { Account, CategoryGroup, TransactionBase } from '../../api/types';
import type { RegisterLayout } from '../../register/columns';
import { L, LEGEND_TEXT, STATE_TEXT, UNDO_TEXT } from '../../labels';
import { isMac, modKeyName } from '../../register/undo';
import { formatMoney } from '../../money';
import { numericDate } from '../../dates';
import { assistantMarkWords, categoryText, fieldAtColumn, lineFieldAtColumn, payeeText, type CategoryNameOf, type EntryFocus } from '../../register/logic';
import { LinkIcon, PadlockIcon } from '../../ui/icons';
import type { EntryOption } from '../../register/entry';
import { RowCategoryPick } from './CategoryPick';

/** A money cell. A figure wider than its column is cut short with an ellipsis, so the whole figure is its title. */
const moneyCell = (text: string, className = 'num') => <td className={className} title={text || undefined}>{text}</td>;
const outCell = (cents: number) => moneyCell(cents < 0 ? formatMoney(-cents) : '');
const inCell = (cents: number) => moneyCell(cents > 0 ? formatMoney(cents) : '');
/** A text cell. An idle row is one line, so text wider than its column ends in an ellipsis and keeps the whole text as its title. */
const titled = (text: string) => text || undefined;

/** The edit row's box under the clicked cell, or null for a cell with none (owner, 1 December 2026). */
const clickedField = (e: MouseEvent, layout: RegisterLayout): EntryFocus | null => {
  const cell = (e.target as Element).closest('td');
  return cell ? fieldAtColumn(cell.cellIndex, layout) : null;
};
/** The same on a split's line (owner, 2 December 2026): that line's Category, Note, Out or In; its other cells have none. */
const clickedLineField = (e: MouseEvent, line: number, layout: RegisterLayout): EntryFocus | null => {
  const cell = (e.target as Element).closest('td');
  const field = cell ? lineFieldAtColumn(cell.cellIndex, layout) : null;
  return field ? { line, field } : null;
};

/**
 * What a row waiting for approval still needs, said as the description of its state control (and on hover), never in
 * the Note column: Note shows the row's own memo only (owner, 1 December 2026). The bold row, the state circle, the
 * legend and the banner above the table say the rest.
 */
const approvalHint = (t: TransactionBase) =>
  (t.needsCategory && !t.tickGivesCategory ? 'From the bank. Choose a category, then tick to approve.' : 'From the bank. Tick to approve.');

/**
 * A click on the row (or one of a split's lines) goes to onRowClick, which selects it or, on the current row, opens it
 * with the box under the clicked cell ready to type in (owner, 1 December 2026). The row's own controls stop the
 * click: the box and tick make the row current through onRow and never open it. Focusing the box (by Tab, or after a
 * question closes) makes its row current too, so every key the register acts on from a box acts on that box's row. There is no double-click handler; a
 * double click is those two clicks. On All accounts (`layout` 'all') an Account cell follows Date and there is no running total,
 * so the row keeps the header's nine columns.
 */
export function TransactionRow({ t, current, picked, accountName, accountGroup, groups, pickable, nameOf, onRow, onRowClick, onPick, onTick, onCategory, onEdit, onMenu, onMatch, layout = 'account', inert = false, mayEdit }: {
  t: TransactionBase & { runningBalanceCents?: number; accountName?: string }; layout?: RegisterLayout;
  /** False for someone who may not change the budget (SPEC 4.39): the row's facts with none of its controls, its state a picture. */
  mayEdit: boolean;
  /** Borrowed from the last read while a new one loads: its tick, box and category pick do nothing (`aria-disabled`). */
  inert?: boolean; current: boolean; picked: boolean; accountName: (id: string) => string | undefined; accountGroup: (id: string) => Account['group'] | undefined;
  /** What the box on a row with no category offers (`pickOptions`), in its groups. */
  groups: CategoryGroup[]; pickable: EntryOption[]; nameOf: CategoryNameOf; onRow: () => void; onRowClick: (field: EntryFocus | null) => void; onPick: (shift: boolean) => void; onTick: () => void; onCategory: (value: string, label: string) => void;
  onEdit: () => void; onMenu: (e: MouseEvent) => void;
  /** The link icon of a proposed match (SPEC 4.19) was pressed: offer Unmatch beneath it. */
  onMatch: (e: MouseEvent<HTMLButtonElement>) => void;
}) {
  const payee = payeeText(t, accountName, accountGroup);
  const shown = t.needsApproval ? 'toApprove' : t.state;
  const state = STATE_TEXT[shown];
  const stClass = { uncleared: 'u', toApprove: 'a', cleared: 'c', reconciled: 'r' }[shown];
  const symbol = shown === 'reconciled' ? <PadlockIcon /> : shown === 'toApprove' ? null : '✓';
  const note = t.memo;
  const category = t.needsCategory ? '' : categoryText(t, nameOf);
  const hintId = useId();
  const hint = t.needsApproval && mayEdit ? approvalHint(t) : null;
  // A loan payment takes only the loan's payment category (review A2): the pick offers that one answer, "Use {name}", the
  // server's own (`transferCategory.paymentCategoryId`), even when the category is hidden on a closed loan, where it reads
  // "Use {name} (hidden)" from the server's `paymentCategoryHidden` (owner, 4 December 2026).
  const paymentId = t.transferCategory?.fixed ? t.transferCategory.paymentCategoryId : null;
  const loanPayment = paymentId ? { value: paymentId, label: t.transferCategory?.paymentCategoryName ?? nameOf(paymentId) ?? '' } : null;
  const click = (e: MouseEvent) => onRowClick(clickedField(e, layout));
  const all = layout === 'all';
  const account = t.accountName ?? accountName(t.accountId) ?? '';
  return (
    <>
      <tr className={[t.needsApproval && 'fresh', picked && 'picked', current && 'cur'].filter(Boolean).join(' ')} onClick={click} onContextMenu={onMenu}>
        <td>
          {mayEdit && <input type="checkbox" checked={picked} aria-label={`Select ${payee}, ${formatMoney(t.amountCents)}`}
            aria-disabled={inert || undefined} onFocus={() => { if (!inert) onRow(); }}
            onClick={(e: MouseEvent<HTMLInputElement>) => { e.stopPropagation(); if (inert) { e.preventDefault(); return; } onRow(); onPick(e.shiftKey); }} onChange={() => undefined} />}
        </td>
        <td className="mk">
          {/* A proposed match (SPEC 4.19; mockups/register.html): a link icon in its own column; a click offers Unmatch. */}
          {t.proposedMatch && mayEdit && (
            <button type="button" className="matched" aria-label="Matched with a bank transaction" title="Matched with a bank transaction"
              aria-disabled={inert || undefined} onClick={(e) => { e.stopPropagation(); onRow(); if (!inert) onMatch(e); }}><LinkIcon /></button>
          )}
        </td>
        <td>{numericDate(t.date)}</td>
        {all && <td title={titled(account)}>{account}</td>}
        <td title={titled(payee)}>
          {/* For the keyboard and assistive technology: out of sight and taking no space until it has keyboard focus. Before
              the payee, so a one-line cell that cuts a long payee short never cuts it off while it is focused. */}
          {mayEdit && <button type="button" className="rowedit" aria-label={`Edit ${payee}, ${formatMoney(t.amountCents)}`}
            onClick={(e) => { e.stopPropagation(); onRow(); onEdit(); }}>Edit</button>}
          {payee}
        </td>
        {/* The "AI" may be cut off by the idle row's ellipsis: the cell's title carries its words too (SPEC 4.42). */}
        <td title={titled(category && t.assistantMark && !t.needsCategory ? `${category} (${assistantMarkWords(t.assistantMark)})` : category)}>
          {t.needsCategory && !mayEdit ? <span className="nocat">{L.uncategorised}</span> : t.needsCategory && !loanPayment ? (
            <RowCategoryPick aria-label={`Category for ${payee}`} groups={groups} options={pickable} inert={inert} onChoose={onCategory} />
          ) : t.needsCategory && loanPayment ? (
            <select className="catpick" aria-label={`Category for ${payee}`} value="" onClick={(e) => e.stopPropagation()} aria-disabled={inert || undefined}
              onChange={(e) => { if (!inert && e.target.value) onCategory(loanPayment.value, loanPayment.label); }}>
              <option value="">Choose a category</option>
              <option value={loanPayment.value}>{`Use ${loanPayment.label}${t.transferCategory?.paymentCategoryHidden ? ' (hidden)' : ''}`}</option>
            </select>
          ) : <>{category}{t.assistantMark && <>{' '}<span className="tag" title={assistantMarkWords(t.assistantMark)}>AI</span></>}</>}
        </td>
        <td className="hide-s" title={titled(note)}>{note}</td>
        {outCell(t.amountCents)}{inCell(t.amountCents)}
        {!all && moneyCell(formatMoney(t.runningBalanceCents ?? 0), 'num hide-s')}
        <td>
          {!mayEdit ? <span className={'st ' + stClass} role="img" title={state} aria-label={state}>{symbol}</span> : <button type="button" className={'st ' + stClass} title={hint ? `${state}. ${hint}` : state} aria-label={`${state}. ${payee}`}
            aria-describedby={hint ? hintId : undefined} aria-disabled={inert || undefined} onClick={(e) => {
              e.stopPropagation();
              // The second click of a double click (and any after) is the same press.
              if (e.detail > 1) return;
              onRow();
              if (!inert) onTick();
            }}>
            {symbol}
          </button>}
          {hint && <span id={hintId} hidden>{hint}</span>}
        </td>
      </tr>
      {/* A split's lines always show beneath it, each line's category in full in the Category column and its Payee cell
          empty (owner, 2 December 2026). They have no box or tick: selecting, ticking and editing act on the parent, and a
          click on the current split's line opens it on that line's box under the clicked cell. */}
      {t.splits.map((s, i) => {
        const name = (s.categoryId ? nameOf(s.categoryId) : undefined) ?? s.categoryName ?? 'No category';
        return (
        <tr key={s.id} className="split" onClick={(e) => onRowClick(clickedLineField(e, i, layout))} onContextMenu={onMenu}>
          <td></td><td className="mk"></td><td></td><td></td>{all && <td></td>}<td title={name}>{name}</td><td className="hide-s" title={titled(s.memo)}>{s.memo}</td>
          {outCell(s.amountCents)}
          {inCell(s.amountCents)}
          {!all && <td className="hide-s"></td>}<td></td>
        </tr>
        );
      })}
    </>
  );
}

/** A key still held from whatever opened the prompt (E or Enter on the row) must not press the button the focus lands on. */

/** Key caps: "Ctrl Z" as two keys. */
const caps = (...keys: string[]) => keys.map((k, i) => <kbd key={i}>{k}</kbd>);

/** One set of tips. The set not in use keeps its place, hidden, so the line never changes height (mockups/register.html). */
function TipSet({ tips, on, label }: { tips: [ReactNode, string][]; on: boolean; label: string }) {
  return (
    <div className={on ? 'tipset' : 'tipset off'} role={on ? 'note' : undefined} aria-label={on ? label : undefined} aria-hidden={on ? undefined : true}>
      {tips.map(([keys, words]) => <span key={words}>{keys} {words}</span>)}
    </div>
  );
}

/**
 * The legend and the keyboard tips (owner, 1 December 2026): one line of tips, the register's keys or, while a row is
 * open (`editing`), the edit row's, never both. Both sets share one grid cell (`.keys.tips`). Someone who may not change the budget has the
 * keys that move and search alone.
 */
export function KeysLegend({ editing = false, layout = 'account', mayEdit }: { editing?: boolean; layout?: RegisterLayout; mayEdit: boolean }) {
  const mod = modKeyName(isMac());
  const all = layout === 'all';
  // All accounts has no reconcile; G changes the category instead (mockups/all-accounts.html).
  const register: [ReactNode, string][] = [
    [caps('↑', '↓'), 'move'], [caps('Space'), 'select'], [caps('E'), 'edit'], [caps('N'), 'new'], [caps('A'), 'approve'], [caps('C'), 'clear'],
    [caps('D'), 'duplicate'], [caps('Del'), 'delete'], all ? [caps('G'), 'category'] : [caps('R'), 'reconcile'], [caps(mod, 'Z'), UNDO_TEXT.keyLegend], [caps('/'), 'search'], ['Right-click', 'menu'],
  ];
  const view: [ReactNode, string][] = [[caps('↑', '↓'), 'move'], [caps('/'), 'search']];
  const row: [ReactNode, string][] = [
    [<>{caps('Enter')} {caps('Tab')}</>, 'next'], [caps('Shift', 'Tab'), 'back'], [caps('Enter'), 'in Out or In (in a split, the last line): save'], [caps(mod, 'Enter'), 'save'],
    [caps('Esc'), 'cancel'], [caps('+', '−'), 'day'],
  ];
  return (
    <>
      <div className="keys">
        <span><span className="st u"></span>{LEGEND_TEXT.uncleared}</span>
        <span><span className="st a"></span>{LEGEND_TEXT.toApprove}</span>
        <span><span className="st c">✓</span>{LEGEND_TEXT.cleared}</span>
        <span><span className="st r"><PadlockIcon /></span>{LEGEND_TEXT.reconciled}</span>
      </div>
      <div className="keys tips">
        <TipSet tips={mayEdit ? register : view} on={!editing} label="Register keys" />
        {mayEdit && <TipSet tips={row} on={editing} label="Keys in the row being edited" />}
      </div>
    </>
  );
}
