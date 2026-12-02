import { forwardRef, useState, type ForwardedRef, type ReactElement, type Ref } from 'react';
import type { CategoryGroup, TransactionBase } from '../../api/types';
import { formatMoney } from '../../money';
import { findOption, lineOptions, type EntryOption } from '../../register/entry';
import { categorySections } from '../../register/lists';
import { CloseIcon, PadlockIcon } from '../../ui/icons';
import type { CategoryOption } from './categoryOptions';
import { EntryCombo } from './EntryCombo';
import type { useRegisterActions } from './useRegisterActions';

type Mode = 'idle' | 'category';

/** Actions for the selected transactions, whatever their state (brief 5.2). Delete asks in the bar above the list (`DeleteBar`). */
export function SelectionBar<T extends TransactionBase>({ picked, onClear, onDelete, actions, categories, inert = false }: {
  picked: T[]; onClear: () => void; onDelete: (list: T[]) => void; actions: ReturnType<typeof useRegisterActions>; categories: CategoryOption[];
  /** The rows on screen are borrowed while a new read loads: its actions do nothing until they land (`aria-disabled`). */
  inert?: boolean;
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
          <button type="button" className="btn ghost" aria-disabled={inert || undefined} onClick={() => { if (!inert) void actions.bulk(ids, 'clear'); }}>Mark cleared</button>
          <button type="button" className="btn ghost" aria-disabled={inert || undefined} onClick={() => { if (!inert) void actions.bulk(ids, 'unclear'); }}>Mark not cleared</button>
          <button type="button" className="btn ghost" onClick={() => setMode('category')}>Change category</button>
          <button type="button" className="btn ghost" aria-disabled={inert || undefined} onClick={() => { if (!inert) onDelete(picked); }}>Delete</button>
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
            aria-disabled={inert || undefined} onClick={() => { if (!inert) void actions.bulk(ids, 'setCategory', categoryId).then(done); }}>Apply</button>
          <button type="button" className="btn ghost" onClick={() => setMode('idle')}>Cancel</button>
        </>
      )}
    </div>
  );
}

/**
 * All accounts' selection bar (mockups/all-accounts.html), one line: how many are ticked and what they add up to, a clear
 * button, the Category box (the register's list: choosing an answer sets it on every ticked row in one bulk call, reconciled
 * rows included, since only their category changes; the server leaves alone what takes none), Approve, Mark cleared, Mark
 * not cleared and Delete, and a note of how many are reconciled. Income is not offered: bulk setCategory takes a category.
 */
export const ManySelectionBar = forwardRef(function ManySelectionBar<T extends TransactionBase>({ picked, onClear, onDelete, actions, groups, options, inert = false }: {
  picked: T[]; onClear: () => void; onDelete: (list: T[]) => void; actions: ReturnType<typeof useRegisterActions>;
  groups: CategoryGroup[]; options: EntryOption[]; inert?: boolean;
}, ref: ForwardedRef<HTMLInputElement>) {
  const [text, setText] = useState('');
  if (!picked.length) return null;
  const net = picked.reduce((s, t) => s + t.amountCents, 0);
  const rec = picked.filter((t) => t.state === 'reconciled').length;
  const waiting = picked.some((t) => t.needsApproval);
  const leave = rec ? `Leaves the ${rec} reconciled alone` : undefined;
  const categories = lineOptions(options);
  async function choose(label: string) {
    if (inert) return;
    setText(label);
    const o = findOption(categories, label);
    if (o?.choice.kind !== 'category') return;
    await actions.bulk(picked.map((t) => t.id), 'setCategory', o.choice.id);
    setText('');
  }
  return (
    <div className="selbar many" role="toolbar" aria-label="Actions for selected transactions">
      <b>{picked.length} selected</b>
      <button type="button" className="btn ghost ic xsel" aria-label="Clear selection" title="Clear selection (Esc)" onClick={onClear}><CloseIcon /></button>
      <span>adds up to {formatMoney(net)}</span>
      <span className="bcat">
        <EntryCombo ref={ref} placeholder="Change category to…" aria-label="Change the category of the selected transactions" listLabel="Categories" minWidth={300}
          value={text} onType={setText} onChoose={(label) => void choose(label)} sections={(q) => categorySections({ groups, options: categories, q, line: true })} />
      </span>
      <button type="button" className="btn ghost" aria-disabled={waiting && !inert ? undefined : true} title={waiting ? undefined : 'Nothing selected needs approving'}
        onClick={() => { if (inert) return; if (waiting) actions.approve(picked); else actions.toast('Nothing selected needs approving'); }}>Approve</button>
      <button type="button" className="btn ghost" title={leave} aria-disabled={inert || undefined} onClick={() => { if (!inert) void actions.bulk(picked.map((t) => t.id), 'clear'); }}>Mark cleared</button>
      <button type="button" className="btn ghost" title={leave} aria-disabled={inert || undefined} onClick={() => { if (!inert) void actions.bulk(picked.map((t) => t.id), 'unclear'); }}>Mark not cleared</button>
      <button type="button" className="btn ghost" title={leave} aria-disabled={inert || undefined} onClick={() => { if (!inert) onDelete(picked); }}>Delete</button>
      {rec > 0 && <span className="recnote" title="A reconciled row's category can change; nothing else on it does"><PadlockIcon /><span>{rec} reconciled: category only</span></span>}
    </div>
  );
}) as <T extends TransactionBase>(props: {
  picked: T[]; onClear: () => void; onDelete: (list: T[]) => void; actions: ReturnType<typeof useRegisterActions>;
  groups: CategoryGroup[]; options: EntryOption[]; inert?: boolean; ref?: Ref<HTMLInputElement>;
}) => ReactElement | null;

/**
 * What Delete asks (owner review, 2 December 2026), naming what it will delete: one row by its Payee column's words (or
 * "this transaction") and its amount as the row shows it, "Delete Woolworths, $45.20?", a transfer or payment adding
 * " and the other side of the transfer"; several by count, "Delete these 3 transactions?", adding ", and the other side
 * of 2 transfers" when some are transfers.
 */
function deleteQuestion<T extends TransactionBase>(list: T[], payeeOf: (t: T) => string): string {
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
export function DeleteBar<T extends TransactionBase>({ list, skipped, payeeOf, onYes, onKeep }: {
  list: T[]; skipped: number; payeeOf: (t: T) => string; onYes: () => void; onKeep: () => void;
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
