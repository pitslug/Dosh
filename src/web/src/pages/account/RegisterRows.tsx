import { useId, type MouseEvent } from 'react';
import type { Account, Transaction } from '../../api/types';
import { STATE_TEXT, UNDO_TEXT } from '../../labels';
import { isMac, modKeyName } from '../../register/undo';
import { formatMoney } from '../../money';
import { numericDate } from '../../dates';
import { categoryText, fieldAtColumn, payeeText, type CategoryNameOf, type EntryField } from '../../register/logic';
import { PadlockIcon } from '../../ui/icons';
import type { CategoryOption } from './categoryOptions';

/** A money cell. A figure wider than its column is cut short with an ellipsis, so the whole figure is its title. */
const moneyCell = (text: string, className = 'num') => <td className={className} title={text || undefined}>{text}</td>;
const outCell = (cents: number) => moneyCell(cents < 0 ? formatMoney(-cents) : '');
const inCell = (cents: number) => moneyCell(cents > 0 ? formatMoney(cents) : '');
/** A text cell. An idle row is one line, so text wider than its column ends in an ellipsis and keeps the whole text as its title. */
const titled = (text: string) => text || undefined;

/** The edit row's box under the clicked cell, or null for a cell with none (owner, 1 December 2026). */
const clickedField = (e: MouseEvent): EntryField | null => {
  const cell = (e.target as Element).closest('td');
  return cell ? fieldAtColumn(cell.cellIndex) : null;
};

/**
 * What a row waiting for approval still needs, said as the description of its state control (and on hover), never in
 * the Note column: Note shows the row's own memo only (owner, 1 December 2026). The bold row, the state circle, the
 * legend and the banner above the table say the rest.
 */
const approvalHint = (t: Transaction) => (t.needsCategory ? 'From the bank. Choose a category, then tick to approve.' : 'From the bank. Tick to approve.');

/**
 * A click on the row (or one of a split's lines) goes to onRowClick, which selects it or, on the current row, opens it
 * with the box under the clicked cell ready to type in (owner, 1 December 2026). The row's own controls stop the
 * click: the box and tick make the row current through onRow and never open it. There is no double-click handler; a
 * double click is those two clicks.
 */
export function TransactionRow({ t, current, picked, accountName, accountGroup, categories, nameOf, onRow, onRowClick, onPick, onTick, onCategory, onEdit, onMenu }: {
  t: Transaction; current: boolean; picked: boolean; accountName: (id: string) => string | undefined; accountGroup: (id: string) => Account['group'] | undefined;
  categories: CategoryOption[]; nameOf: CategoryNameOf; onRow: () => void; onRowClick: (field: EntryField | null) => void; onPick: (shift: boolean) => void; onTick: () => void; onCategory: (value: string, label: string) => void;
  onEdit: () => void; onMenu: (e: MouseEvent) => void;
}) {
  const payee = payeeText(t, accountName, accountGroup);
  const state = STATE_TEXT[t.state];
  const stClass = { uncleared: 'u', cleared: 'c', reconciled: 'r' }[t.state];
  const note = t.memo;
  const category = t.needsCategory ? '' : categoryText(t, nameOf);
  const hintId = useId();
  const hint = t.needsApproval ? approvalHint(t) : null;
  const click = (e: MouseEvent) => onRowClick(clickedField(e));
  return (
    <>
      <tr className={[t.needsApproval && 'fresh', picked && 'picked', current && 'cur'].filter(Boolean).join(' ')} onClick={click} onContextMenu={onMenu}>
        <td>
          <input type="checkbox" checked={picked} aria-label={`Select ${payee}, ${formatMoney(t.amountCents)}`}
            onClick={(e: MouseEvent<HTMLInputElement>) => { e.stopPropagation(); onRow(); onPick(e.shiftKey); }} onChange={() => undefined} />
        </td>
        <td>{numericDate(t.date)}</td>
        <td title={titled(payee)}>
          {/* For the keyboard and assistive technology: out of sight and taking no space until it has keyboard focus. Before
              the payee, so a one-line cell that cuts a long payee short never cuts it off while it is focused. */}
          <button type="button" className="rowedit" aria-label={`Edit ${payee}, ${formatMoney(t.amountCents)}`}
            onClick={(e) => { e.stopPropagation(); onRow(); onEdit(); }}>Edit</button>
          {payee}
        </td>
        <td title={titled(category)}>
          {t.needsCategory ? (
            <select className="catpick" aria-label={`Category for ${payee}`} value="" onClick={(e) => e.stopPropagation()}
              onChange={(e) => { const o = categories.find((c) => c.value === e.target.value); if (o) onCategory(o.value, o.label); }}>
              <option value="">Choose a category</option>
              {categories.map((c) => <option key={c.value} value={c.value}>{c.label}</option>)}
            </select>
          ) : category}
        </td>
        <td className="hide-s" title={titled(note)}>{note}</td>
        {outCell(t.amountCents)}{inCell(t.amountCents)}
        {moneyCell(formatMoney(t.runningBalanceCents), 'num hide-s')}
        <td>
          <button type="button" className={'st ' + stClass} title={hint ? `${state}. ${hint}` : state} aria-label={`${state}. ${payee}`}
            aria-describedby={hint ? hintId : undefined} onClick={(e) => { e.stopPropagation(); onRow(); onTick(); }}>
            {t.state === 'reconciled' ? <PadlockIcon /> : '✓'}
          </button>
          {hint && <span id={hintId} hidden>{hint}</span>}
        </td>
      </tr>
      {/* A split's lines always show beneath it. They have no box or tick: selecting, ticking and editing act on the parent. */}
      {t.splits.map((s) => {
        const name = (s.categoryId ? nameOf(s.categoryId) : undefined) ?? s.categoryName ?? 'No category';
        return (
        <tr key={s.id} className="split" onClick={click} onContextMenu={onMenu}>
          <td></td><td></td><td title={name}>{name}</td><td></td><td className="hide-s" title={titled(s.memo)}>{s.memo}</td>
          {outCell(s.amountCents)}
          {inCell(s.amountCents)}
          <td className="hide-s"></td><td></td>
        </tr>
        );
      })}
    </>
  );
}

/** Asked before editing a reconciled row: reconciliation is a lock (brief 5.3). */
export function UnlockRow({ onUnlock, onKeep, showNote }: { onUnlock: () => void; onKeep: () => void; showNote: boolean }) {
  // Spans every column after the first, as the header has them: with notes hidden there is one fewer (`no-note`).
  return (
    <tr className="unlock">
      <td></td>
      <td colSpan={showNote ? 8 : 7}>
        <span role="alert">This transaction is reconciled with the bank. Unlock it to change it? It goes back to cleared, and the account will need reconciling again.</span>
        {' '}
        <button type="button" className="btn ghost" autoFocus onClick={onUnlock}>Unlock and edit</button>
        {' '}
        <button type="button" className="btn ghost" onClick={onKeep}>Keep it locked</button>
      </td>
    </tr>
  );
}

export function KeysLegend() {
  return (
    <>
      <div className="keys">
        <span><span className="st u"></span>{STATE_TEXT.uncleared}</span>
        <span><span className="st c">✓</span>{STATE_TEXT.cleared}</span>
        <span><span className="st r"><PadlockIcon /></span>{STATE_TEXT.reconciled}</span>
        <span>Every transaction needs a category. Bold rows came from the bank: tick one, or edit it and save, to approve it, which clears it.</span>
      </div>
      <div className="keys">
        <span><kbd>↑</kbd> <kbd>↓</kbd> move</span><span><kbd>Space</kbd> select</span><span><kbd>C</kbd> tick or untick</span>
        <span><kbd>A</kbd> approve</span><span><kbd>E</kbd> edit</span><span><kbd>N</kbd> new transaction, payees are remembered</span><span><kbd>R</kbd> reconcile</span>
        <span><kbd>{modKeyName(isMac())}</kbd> <kbd>Z</kbd> {UNDO_TEXT.keyLegend}</span>
        <span><kbd>/</kbd> search</span><span><kbd>Esc</kbd> cancel</span>
        <span>Shift-click a box to select a range.</span>
        <span>Click a row to select it; click it again to edit.</span>
      </div>
    </>
  );
}
