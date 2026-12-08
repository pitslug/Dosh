import { useId, type KeyboardEvent, type MouseEvent, type ReactNode } from 'react';
import type { Account, TransactionBase } from '../../api/types';
import type { RegisterLayout } from '../../register/columns';
import { STATE_TEXT, UNDO_TEXT } from '../../labels';
import { isMac, modKeyName } from '../../register/undo';
import { formatMoney } from '../../money';
import { numericDate } from '../../dates';
import { categoryText, fieldAtColumn, lineFieldAtColumn, payeeText, type CategoryNameOf, type EntryFocus } from '../../register/logic';
import { LinkIcon, PadlockIcon } from '../../ui/icons';
import type { CategoryOption } from './categoryOptions';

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
export function TransactionRow({ t, current, picked, accountName, accountGroup, categories, nameOf, onRow, onRowClick, onPick, onTick, onCategory, onEdit, onMenu, onMatch, layout = 'account', inert = false }: {
  t: TransactionBase & { runningBalanceCents?: number; accountName?: string }; layout?: RegisterLayout;
  /** Borrowed from the last read while a new one loads: its tick, box and category pick do nothing (`aria-disabled`). */
  inert?: boolean; current: boolean; picked: boolean; accountName: (id: string) => string | undefined; accountGroup: (id: string) => Account['group'] | undefined;
  categories: CategoryOption[]; nameOf: CategoryNameOf; onRow: () => void; onRowClick: (field: EntryFocus | null) => void; onPick: (shift: boolean) => void; onTick: () => void; onCategory: (value: string, label: string) => void;
  onEdit: () => void; onMenu: (e: MouseEvent) => void;
  /** The link icon of a proposed match (SPEC 4.19) was pressed: offer Unmatch beneath it. */
  onMatch: (e: MouseEvent<HTMLButtonElement>) => void;
}) {
  const payee = payeeText(t, accountName, accountGroup);
  const state = STATE_TEXT[t.state];
  const stClass = { uncleared: 'u', cleared: 'c', reconciled: 'r' }[t.state];
  const note = t.memo;
  const category = t.needsCategory ? '' : categoryText(t, nameOf);
  const hintId = useId();
  const hint = t.needsApproval ? approvalHint(t) : null;
  // A loan payment takes only the loan's payment category (review A2): the pick offers that one answer, "Use {name}", the
  // server's own (`transferCategory.paymentCategoryId`), even when the category is hidden on a closed loan, where it reads
  // "Use {name} (hidden)" from the server's `paymentCategoryHidden` (owner, 4 December 2026).
  const paymentId = t.transferCategory?.fixed ? t.transferCategory.paymentCategoryId : null;
  const loanPayment = paymentId ? { value: paymentId, label: t.transferCategory?.paymentCategoryName ?? nameOf(paymentId) ?? '' } : null;
  const pickable = loanPayment ? [loanPayment] : categories;
  const click = (e: MouseEvent) => onRowClick(clickedField(e, layout));
  const all = layout === 'all';
  const account = t.accountName ?? accountName(t.accountId) ?? '';
  return (
    <>
      <tr className={[t.needsApproval && 'fresh', picked && 'picked', current && 'cur'].filter(Boolean).join(' ')} onClick={click} onContextMenu={onMenu}>
        <td>
          <input type="checkbox" checked={picked} aria-label={`Select ${payee}, ${formatMoney(t.amountCents)}`}
            aria-disabled={inert || undefined} onFocus={() => { if (!inert) onRow(); }}
            onClick={(e: MouseEvent<HTMLInputElement>) => { e.stopPropagation(); if (inert) { e.preventDefault(); return; } onRow(); onPick(e.shiftKey); }} onChange={() => undefined} />
        </td>
        <td className="mk">
          {/* A proposed match (SPEC 4.19; mockups/register.html): a link icon in its own column; a click offers Unmatch. */}
          {t.proposedMatch && (
            <button type="button" className="matched" aria-label="Matched with a bank transaction" title="Matched with a bank transaction"
              aria-disabled={inert || undefined} onClick={(e) => { e.stopPropagation(); onRow(); if (!inert) onMatch(e); }}><LinkIcon /></button>
          )}
        </td>
        <td>{numericDate(t.date)}</td>
        {all && <td title={titled(account)}>{account}</td>}
        <td title={titled(payee)}>
          {/* For the keyboard and assistive technology: out of sight and taking no space until it has keyboard focus. Before
              the payee, so a one-line cell that cuts a long payee short never cuts it off while it is focused. */}
          <button type="button" className="rowedit" aria-label={`Edit ${payee}, ${formatMoney(t.amountCents)}`}
            onClick={(e) => { e.stopPropagation(); onRow(); onEdit(); }}>Edit</button>
          {payee}
        </td>
        <td title={titled(category)}>
          {t.needsCategory ? (
            <select className="catpick" aria-label={`Category for ${payee}`} value="" onClick={(e) => e.stopPropagation()} aria-disabled={inert || undefined}
              onChange={(e) => { if (inert) return; const o = pickable.find((c) => c.value === e.target.value); if (o) onCategory(o.value, o.label); }}>
              <option value="">Choose a category</option>
              {pickable.map((c) => <option key={c.value} value={c.value}>{c.value === loanPayment?.value ? `Use ${c.label}${t.transferCategory?.paymentCategoryHidden ? ' (hidden)' : ''}` : c.label}</option>)}
            </select>
          ) : category}
        </td>
        <td className="hide-s" title={titled(note)}>{note}</td>
        {outCell(t.amountCents)}{inCell(t.amountCents)}
        {!all && moneyCell(formatMoney(t.runningBalanceCents ?? 0), 'num hide-s')}
        <td>
          <button type="button" className={'st ' + stClass} title={hint ? `${state}. ${hint}` : state} aria-label={`${state}. ${payee}`}
            aria-describedby={hint ? hintId : undefined} aria-disabled={inert || undefined} onClick={(e) => { e.stopPropagation(); onRow(); if (!inert) onTick(); }}>
            {t.state === 'reconciled' ? <PadlockIcon /> : '✓'}
          </button>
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
const heldKey = (e: KeyboardEvent<HTMLButtonElement>) => { if (e.repeat && (e.key === 'Enter' || e.key === ' ')) e.preventDefault(); };

/**
 * Asked before editing a reconciled row: reconciliation is a lock (brief 5.3). Where its category may change (`onCategory`,
 * `categoryOnly`; owner, 4 December 2026) it offers Change category first, which opens the edit row on the category alone and
 * keeps the row reconciled; Unlock and edit unlocks it; Keep it locked closes the prompt. The focus starts on the first
 * choice. A click that is the second of a double click presses nothing, and a held key nothing either.
 */
export function UnlockRow({ onUnlock, onKeep, onCategory, showNote }: { onUnlock: () => void; onKeep: () => void; onCategory?: () => void; showNote: boolean }) {
  // Spans every column after the first, as the header has them: with notes hidden there is one fewer (`no-note`).
  const once = (go: () => void) => (e: MouseEvent) => { if (e.detail > 1) return; go(); };
  return (
    <tr className="unlock">
      <td colSpan={2}></td>
      <td colSpan={showNote ? 8 : 7}>
        <span role="alert">{onCategory
          ? 'This transaction is reconciled with the bank. Its category can change and it stays reconciled. To change anything else, unlock it: it goes back to cleared, and the account will need reconciling again.'
          : 'This transaction is reconciled with the bank. Unlock it to change it? It goes back to cleared, and the account will need reconciling again.'}</span>
        {' '}
        {onCategory && <><button type="button" className="btn ghost" autoFocus onKeyDown={heldKey} onClick={once(onCategory)}>Change category</button>{' '}</>}
        <button type="button" className="btn ghost" autoFocus={!onCategory} onKeyDown={heldKey} onClick={once(onUnlock)}>Unlock and edit</button>
        {' '}
        <button type="button" className="btn ghost" onClick={onKeep}>Keep it locked</button>
      </td>
    </tr>
  );
}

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
 * open (`editing`), the edit row's, never both. Both sets share one grid cell (`.keys.tips`).
 */
export function KeysLegend({ editing = false, layout = 'account' }: { editing?: boolean; layout?: RegisterLayout }) {
  const mod = modKeyName(isMac());
  const all = layout === 'all';
  // All accounts has no reconcile; G changes the category instead (mockups/all-accounts.html).
  const register: [ReactNode, string][] = [
    [caps('↑', '↓'), 'move'], [caps('Space'), 'select'], [caps('E'), 'edit'], [caps('N'), 'new'], [caps('A'), 'approve'], [caps('C'), 'clear'],
    [caps('D'), 'duplicate'], [caps('Del'), 'delete'], all ? [caps('G'), 'category'] : [caps('R'), 'reconcile'], [caps(mod, 'Z'), UNDO_TEXT.keyLegend], [caps('/'), 'search'], ['Right-click', 'menu'],
  ];
  const row: [ReactNode, string][] = [
    [<>{caps('Enter')} {caps('Tab')}</>, 'next'], [caps('Shift', 'Tab'), 'back'], [caps('Enter'), 'on an amount saves (in a split, on the last line)'], [caps(mod, 'Enter'), 'save'],
    [caps('Esc'), 'cancel'], [caps('+', '−'), 'day'],
  ];
  return (
    <>
      <div className="keys">
        <span><span className="st u"></span>{STATE_TEXT.uncleared}</span>
        <span><span className="st c">✓</span>{STATE_TEXT.cleared}</span>
        <span><span className="st r"><PadlockIcon /></span>{STATE_TEXT.reconciled}{all ? ': only its category can change here' : ''}</span>
        <span>Bold rows came from the bank: tick or save one to approve it.</span>
      </div>
      <div className="keys tips">
        <TipSet tips={register} on={!editing} label="Register keys" />
        <TipSet tips={row} on={editing} label="Keys in the row being edited" />
      </div>
    </>
  );
}
