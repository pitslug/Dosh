import { useState } from 'react';
import type { Transaction } from '../../api/types';
import { formatMoney } from '../../money';
import type { CategoryOption } from './categoryOptions';
import type { useRegisterActions } from './useRegisterActions';

type Mode = 'idle' | 'category';

/** Actions for the selected transactions, whatever their state (brief 5.2). Delete asks in the bar above the list (`DeleteBar`). */
export function SelectionBar({ picked, onClear, onDelete, actions, categories }: {
  picked: Transaction[]; onClear: () => void; onDelete: (list: Transaction[]) => void; actions: ReturnType<typeof useRegisterActions>; categories: CategoryOption[];
}) {
  const [mode, setMode] = useState<Mode>('idle');
  const [categoryId, setCategoryId] = useState('');
  if (!picked.length) return null;
  const ids = picked.map((t) => t.id);
  const net = picked.reduce((s, t) => s + t.amountCents, 0);
  const done = (r: unknown) => { if (r) setMode('idle'); };

  return (
    <div className="selbar" role="toolbar" aria-label="Actions for selected transactions">
      <b>{picked.length} selected</b><span>adds up to {formatMoney(net)}</span>
      {mode === 'idle' && (
        <>
          <button type="button" className="btn ghost" onClick={() => void actions.bulk(ids, 'clear')}>Mark cleared</button>
          <button type="button" className="btn ghost" onClick={() => void actions.bulk(ids, 'unclear')}>Mark not cleared</button>
          <button type="button" className="btn ghost" onClick={() => setMode('category')}>Change category</button>
          <button type="button" className="btn ghost" onClick={() => onDelete(picked)}>Delete</button>
          <button type="button" className="btn ghost" onClick={onClear}>Clear selection</button>
        </>
      )}
      {mode === 'category' && (
        <>
          <select className="catpick" aria-label="New category for the selected transactions" value={categoryId} autoFocus
            onChange={(e) => setCategoryId(e.target.value)}>
            <option value="">Choose a category</option>
            {categories.filter((c) => !c.unallocated).map((c) => <option key={c.value} value={c.value}>{c.label}</option>)}
          </select>
          <button type="button" className="btn" disabled={!categoryId}
            onClick={() => void actions.bulk(ids, 'setCategory', categoryId).then(done)}>Apply</button>
          <button type="button" className="btn ghost" onClick={() => setMode('idle')}>Cancel</button>
        </>
      )}
    </div>
  );
}

/**
 * What Delete asks (owner review, 2 December 2026), naming what it will delete: one row by its Payee column's words (or
 * "this transaction") and its amount as the row shows it, "Delete Woolworths, $45.20?", a transfer or payment adding
 * " and the other side of the transfer"; several by count, "Delete these 3 transactions?", adding ", and the other side
 * of 2 transfers" when some are transfers.
 */
function deleteQuestion(list: Transaction[], payeeOf: (t: Transaction) => string): string {
  const one = list.length === 1 ? list[0] : undefined;
  if (one) return `Delete ${payeeOf(one) || 'this transaction'}, ${formatMoney(Math.abs(one.amountCents))}${one.transferAccountId ? ' and the other side of the transfer' : ''}?`;
  const transfers = list.filter((t) => t.transferAccountId).length;
  return `Delete these ${list.length} transactions${transfers ? `, and the other side of ${transfers} transfer${transfers === 1 ? '' : 's'}` : ''}?`;
}

/**
 * Delete asks once, in the bar above the list, wherever it came from (the row menu, the Delete key, the selection bar), in
 * the words of `deleteQuestion`. Reconciled rows are left alone and counted. The focus starts on "Yes, delete", as in the
 * mock-up; while it asks only Enter, Escape and Tab act (the account page's keys).
 */
export function DeleteBar({ list, skipped, payeeOf, onYes, onKeep }: {
  list: Transaction[]; skipped: number; payeeOf: (t: Transaction) => string; onYes: () => void; onKeep: () => void;
}) {
  const question = deleteQuestion(list, payeeOf);
  return (
    <div className="selbar" role="alertdialog" aria-labelledby="delete-question">
      <b id="delete-question">{question}</b>
      {skipped > 0 && <span>{skipped} reconciled left alone</span>}
      <button type="button" className="btn" autoFocus onClick={onYes}>Yes, delete</button>
      <button type="button" className="btn ghost" onClick={onKeep}>Keep</button>
    </div>
  );
}
