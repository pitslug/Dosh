import { useState } from 'react';
import type { Transaction } from '../../api/types';
import { formatMoney } from '../../money';
import type { CategoryOption } from './categoryOptions';
import type { useRegisterActions } from './useRegisterActions';

type Mode = 'idle' | 'category' | 'delete';

/** Actions for the selected transactions, whatever their state (brief 5.2). */
export function SelectionBar({ picked, onClear, actions, categories }: {
  picked: Transaction[]; onClear: () => void; actions: ReturnType<typeof useRegisterActions>; categories: CategoryOption[];
}) {
  const [mode, setMode] = useState<Mode>('idle');
  const [categoryId, setCategoryId] = useState('');
  if (!picked.length) return null;
  const ids = picked.map((t) => t.id);
  const net = picked.reduce((s, t) => s + t.amountCents, 0);
  const done = (r: unknown) => { if (r) { setMode('idle'); if (mode === 'delete') onClear(); } };

  return (
    <div className="selbar" role="toolbar" aria-label="Actions for selected transactions">
      <b>{picked.length} selected</b><span>adds up to {formatMoney(net)}</span>
      {mode === 'idle' && (
        <>
          <button type="button" className="btn ghost" onClick={() => void actions.bulk(ids, 'clear')}>Mark cleared</button>
          <button type="button" className="btn ghost" onClick={() => void actions.bulk(ids, 'unclear')}>Mark not cleared</button>
          <button type="button" className="btn ghost" onClick={() => setMode('category')}>Change category</button>
          <button type="button" className="btn ghost" onClick={() => setMode('delete')}>Delete</button>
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
      {mode === 'delete' && (
        <>
          <span role="alert">Delete {picked.length === 1 ? 'this transaction' : `these ${picked.length} transactions`}? It cannot be undone yet.</span>
          <button type="button" className="btn" autoFocus onClick={() => void actions.bulk(ids, 'delete').then(done)}>Yes, delete</button>
          <button type="button" className="btn ghost" onClick={() => setMode('idle')}>Cancel</button>
        </>
      )}
    </div>
  );
}
