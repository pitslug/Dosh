import type { MouseEvent } from 'react';
import type { ScheduledItem, Transaction } from '../../api/types';
import { STATE_TEXT } from '../../labels';
import { formatMoney } from '../../money';
import { shortDate } from '../../dates';
import { categoryText, needsCategory, payeeText, type ProjectedRow } from '../../register/logic';
import { PadlockIcon } from '../../ui/icons';
import type { CategoryOption } from './categoryOptions';

const outCell = (cents: number) => <td className="num">{cents < 0 ? formatMoney(-cents) : ''}</td>;
const inCell = (cents: number) => <td className="num">{cents > 0 ? formatMoney(cents) : ''}</td>;

export function ExpectedRowView({ e, current, categoryName, item, onFocusRow }: {
  e: ProjectedRow; current: boolean; categoryName: string; item: ScheduledItem | undefined; onFocusRow: () => void;
}) {
  return (
    <tr className={'expected' + (current ? ' cur' : '')} onClick={onFocusRow}>
      <td></td><td>{shortDate(e.date)}</td><td>{e.name}</td><td>{categoryName}</td>
      <td className="hide-s">{item?.kind === 'pay' ? 'Expected pay' : 'Expected from bill'}</td>
      {outCell(e.amountCents)}{inCell(e.amountCents)}
      <td className="num hide-s">{formatMoney(e.runningCents)}</td><td></td>
    </tr>
  );
}

export function TransactionRow({ t, current, picked, accountName, categories, onRow, onPick, onTick, onCategory }: {
  t: Transaction; current: boolean; picked: boolean; accountName: (id: string) => string | undefined; categories: CategoryOption[];
  onRow: () => void; onPick: (shift: boolean) => void; onTick: () => void; onCategory: (value: string, label: string) => void;
}) {
  const payee = payeeText(t, accountName);
  const state = STATE_TEXT[t.state];
  const stClass = { uncleared: 'u', cleared: 'c', reconciled: 'r' }[t.state];
  const memo = t.memo ?? '';
  return (
    <>
      <tr className={[t.needsApproval && 'fresh', picked && 'picked', current && 'cur'].filter(Boolean).join(' ')} onClick={onRow}>
        <td>
          <input type="checkbox" checked={picked} aria-label={`Select ${payee}, ${formatMoney(t.amountCents)}`}
            onClick={(e: MouseEvent<HTMLInputElement>) => { e.stopPropagation(); onRow(); onPick(e.shiftKey); }} onChange={() => undefined} />
        </td>
        <td>{shortDate(t.date)}</td>
        <td>{payee}</td>
        <td>
          {needsCategory(t) ? (
            <select className="catpick" aria-label={`Category for ${payee}`} value="" onClick={(e) => e.stopPropagation()}
              onChange={(e) => { const o = categories.find((c) => c.value === e.target.value); if (o) onCategory(o.value, o.label); }}>
              <option value="">Choose a category</option>
              {categories.map((c) => <option key={c.value} value={c.value}>{c.label}</option>)}
            </select>
          ) : categoryText(t)}
        </td>
        <td className="hide-s">
          {t.needsApproval && <small>{needsCategory(t) ? 'From the bank, choose a category first' : 'From the bank, tick to approve'}</small>}
          {t.needsApproval && memo ? ' ' : ''}{memo}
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
      {t.splits.map((s) => (
        <tr key={s.id} className="split">
          <td></td><td></td><td>{s.categoryName}</td><td></td><td className="hide-s">{s.memo ?? ''}</td>
          <td className="num">{s.amountCents < 0 ? formatMoney(-s.amountCents) : ''}</td>
          <td className="num">{s.amountCents > 0 ? formatMoney(s.amountCents) : ''}</td>
          <td className="hide-s"></td><td></td>
        </tr>
      ))}
    </>
  );
}

export function KeysLegend() {
  return (
    <>
      <div className="keys">
        <span><span className="st u"></span>{STATE_TEXT.uncleared}</span>
        <span><span className="st c">✓</span>{STATE_TEXT.cleared}</span>
        <span><span className="st r"><PadlockIcon /></span>{STATE_TEXT.reconciled}</span>
        <span>Bold rows came from the bank. Tick one to approve it; that clears it.</span>
      </div>
      <div className="keys">
        <span><kbd>↑</kbd> <kbd>↓</kbd> move</span><span><kbd>Space</kbd> select</span><span><kbd>C</kbd> tick or untick</span>
        <span><kbd>A</kbd> approve</span><span><kbd>N</kbd> new transaction, payees are remembered</span><span><kbd>R</kbd> reconcile</span>
        <span><kbd>/</kbd> search</span><span><kbd>Esc</kbd> cancel</span>
        <span>Shift-click a box to select a range. Grey italic rows are expected from bills and pay; their running total is a projection.</span>
      </div>
    </>
  );
}
