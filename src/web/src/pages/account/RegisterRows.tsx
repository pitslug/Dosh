import type { MouseEvent } from 'react';
import type { Transaction } from '../../api/types';
import { STATE_TEXT, UNDO_TEXT } from '../../labels';
import { isMac, modKeyName } from '../../register/undo';
import { formatMoney } from '../../money';
import { shortDate } from '../../dates';
import { categoryText, payeeText, type ProjectedRow } from '../../register/logic';
import { PadlockIcon } from '../../ui/icons';
import type { CategoryOption } from './categoryOptions';

const outCell = (cents: number) => <td className="num">{cents < 0 ? formatMoney(-cents) : ''}</td>;
const inCell = (cents: number) => <td className="num">{cents > 0 ? formatMoney(cents) : ''}</td>;

export function ExpectedRowView({ e, current, categoryName, onFocusRow }: {
  e: ProjectedRow; current: boolean; categoryName: string; onFocusRow: () => void;
}) {
  return (
    <tr className={'expected' + (current ? ' cur' : '')} onClick={onFocusRow}>
      <td></td><td>{shortDate(e.date)}</td><td>{e.name}</td><td>{categoryName}</td>
      <td className="hide-s">{e.kind === 'pay' ? 'Expected pay' : 'Expected from bill'}</td>
      {outCell(e.amountCents)}{inCell(e.amountCents)}
      <td className="num hide-s">{formatMoney(e.runningCents)}</td><td></td>
    </tr>
  );
}

/** "Matches the Phone bill of 14 Dec", and whether the amount differs from the bill's. */
function linkText(t: Transaction, itemName: (id: string) => string | undefined): string {
  if (!t.scheduledItemId || !t.scheduledDate) return '';
  const name = itemName(t.scheduledItemId) ?? 'a bill or pay';
  const differs = t.expectedAmountCents !== null && t.expectedAmountCents !== t.amountCents;
  return `Matches ${name} of ${shortDate(t.scheduledDate)}` + (differs && t.expectedAmountCents !== null ? `, expected ${formatMoney(t.expectedAmountCents)}` : '');
}

export function TransactionRow({ t, current, picked, accountName, itemName, categories, onRow, onPick, onTick, onCategory, onEdit }: {
  t: Transaction; current: boolean; picked: boolean; accountName: (id: string) => string | undefined; itemName: (id: string) => string | undefined;
  categories: CategoryOption[]; onRow: () => void; onPick: (shift: boolean) => void; onTick: () => void; onCategory: (value: string, label: string) => void;
  onEdit: () => void;
}) {
  const payee = payeeText(t, accountName);
  const state = STATE_TEXT[t.state];
  const stClass = { uncleared: 'u', cleared: 'c', reconciled: 'r' }[t.state];
  const link = linkText(t, itemName);
  const note = [t.memo, link].filter(Boolean).join('. ');
  return (
    <>
      <tr className={[t.needsApproval && 'fresh', picked && 'picked', current && 'cur'].filter(Boolean).join(' ')} onClick={onRow} onDoubleClick={onEdit}>
        <td>
          <input type="checkbox" checked={picked} aria-label={`Select ${payee}, ${formatMoney(t.amountCents)}`}
            onClick={(e: MouseEvent<HTMLInputElement>) => { e.stopPropagation(); onRow(); onPick(e.shiftKey); }} onChange={() => undefined} />
        </td>
        <td>{shortDate(t.date)}</td>
        <td>
          {payee}
          <button type="button" className="rowedit" aria-label={`Edit ${payee}, ${formatMoney(t.amountCents)}`}
            onClick={(e) => { e.stopPropagation(); onRow(); onEdit(); }}>Edit</button>
        </td>
        <td>
          {t.needsCategory ? (
            <select className="catpick" aria-label={`Category for ${payee}`} value="" onClick={(e) => e.stopPropagation()}
              onChange={(e) => { const o = categories.find((c) => c.value === e.target.value); if (o) onCategory(o.value, o.label); }}>
              <option value="">Choose a category</option>
              {categories.map((c) => <option key={c.value} value={c.value}>{c.label}</option>)}
            </select>
          ) : categoryText(t)}
        </td>
        <td className="hide-s">
          {t.needsApproval && <small>{t.needsCategory ? 'From the bank. Choose a category, then tick to approve.' : 'From the bank. Tick to approve.'}</small>}
          {t.needsApproval && note ? ' ' : ''}{note}
        </td>
        {outCell(t.amountCents)}{inCell(t.amountCents)}
        <td className="num hide-s">{formatMoney(t.runningBalanceCents)}</td>
        <td>
          <button type="button" className={'st ' + stClass} title={state} aria-label={`${state}. ${payee}`}
            onClick={(e) => { e.stopPropagation(); onRow(); onTick(); }}>
            {t.state === 'reconciled' ? <PadlockIcon /> : '✓'}
          </button>
        </td>
      </tr>
      {/* A split's lines always show beneath it. They have no box or tick: selecting, ticking and editing act on the parent. */}
      {t.splits.map((s) => (
        <tr key={s.id} className="split" onClick={onRow} onDoubleClick={onEdit}>
          <td></td><td></td><td>{s.categoryName ?? 'No category'}</td><td></td><td className="hide-s">{s.memo}</td>
          <td className="num">{s.amountCents < 0 ? formatMoney(-s.amountCents) : ''}</td>
          <td className="num">{s.amountCents > 0 ? formatMoney(s.amountCents) : ''}</td>
          <td className="hide-s"></td><td></td>
        </tr>
      ))}
    </>
  );
}

/** Asked before editing a reconciled row: reconciliation is a lock (brief 5.3). */
export function UnlockRow({ onUnlock, onKeep }: { onUnlock: () => void; onKeep: () => void }) {
  return (
    <tr className="unlock">
      <td></td>
      <td colSpan={8}>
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
        <span>Every transaction needs a category. Bold rows came from the bank: tick one to approve it, which clears it.</span>
      </div>
      <div className="keys">
        <span><kbd>↑</kbd> <kbd>↓</kbd> move</span><span><kbd>Space</kbd> select</span><span><kbd>C</kbd> tick or untick</span>
        <span><kbd>A</kbd> approve</span><span><kbd>E</kbd> edit</span><span><kbd>N</kbd> new transaction, payees are remembered</span><span><kbd>R</kbd> reconcile</span>
        <span><kbd>{modKeyName(isMac())}</kbd> <kbd>Z</kbd> {UNDO_TEXT.keyLegend}</span>
        <span><kbd>/</kbd> search</span><span><kbd>Esc</kbd> cancel</span>
        <span>Shift-click a box to select a range. Grey italic rows are expected from bills and pay; their running total is a projection.</span>
      </div>
    </>
  );
}
