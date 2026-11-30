import { useEffect, useId, useRef, useState, type KeyboardEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import type { Transaction } from '../../api/types';
import { today } from '../../clock';
import { toIso } from '../../dates';
import { columnsOf, createBody, editBody, formFromTransaction, labelFor, readEntry, type EntryForm, type EntryOption } from '../../register/entry';
import { keys as queryKeys } from '../../queries';
import type { useRegisterActions } from './useRegisterActions';

/**
 * The row for adding a transaction, or editing one in place. Payees used before
 * are offered as you type, and choosing one fills in the category it last had
 * (brief 5.2). Enter saves, Escape cancels.
 */
export function EntryRow({ accountId, options, transaction, actions, onDone }: {
  accountId: string; options: EntryOption[]; transaction?: Transaction;
  actions: ReturnType<typeof useRegisterActions>; onDone: (saved?: Transaction) => void;
}) {
  const [f, setF] = useState<EntryForm>(() => transaction
    ? formFromTransaction(transaction, (c) => labelFor(options, c))
    : { date: toIso(today()), payee: '', category: '', memo: '', out: '', in: '' });
  const [confirmDelete, setConfirmDelete] = useState(false);
  // A refusal found before the round trip, shown in the row (and the field it is about marked) until the next save.
  const [problem, setProblem] = useState<{ text: string; field?: 'category' } | null>(null);
  const payeeRef = useRef<HTMLInputElement>(null);
  const amountRef = useRef<HTMLInputElement>(null);
  const saving = useRef(false);
  const id = useId();
  const isSplit = !!transaction?.splits.length;
  const isTransfer = f.category.startsWith('Transfer: ');
  const { data: payees = [] } = useQuery({
    queryKey: queryKeys.payees(actions.api.budgetId, f.payee.trim().toLowerCase()), queryFn: () => actions.api.searchPayees(f.payee.trim()), placeholderData: (p) => p, enabled: !isTransfer,
  });
  const set = (k: keyof EntryForm) => (v: string) => setF((prev) => ({ ...prev, [k]: v }));

  // The payee comes first: the date already says today, and a date box swallows typing and Tab.
  useEffect(() => { payeeRef.current?.focus(); }, []);

  function choosePayee(value: string) {
    set('payee')(value);
    const match = payees.find((p) => p.name.toLowerCase() === value.trim().toLowerCase());
    const remembered = match?.lastCategoryId ? labelFor(options, { kind: 'category', id: match.lastCategoryId }) : '';
    if (remembered && !f.category && !isSplit) { set('category')(remembered); amountRef.current?.focus(); }
  }

  async function save() {
    if (saving.current) return;
    // Everything needs a category, except the rows the server lets stand without one: a starting balance, and a split (its lines carry them).
    const requireCategory = !isSplit && !transaction?.isStartingBalance;
    const entry = readEntry(isSplit ? { ...f, category: '' } : f, options, !transaction, transaction ? columnsOf(transaction) : null, requireCategory);
    if ('error' in entry) return setProblem({ text: entry.error, field: entry.field });
    setProblem(null);
    saving.current = true;
    const saved = transaction
      ? await actions.run(() => actions.api.updateTransaction(transaction.id, editBody(transaction, entry)), () => 'Saved')
      : await actions.run(() => actions.api.createTransaction(createBody(accountId, entry)), () => 'Saved');
    saving.current = false;
    if (saved) onDone(saved);
  }

  async function remove() {
    if (!transaction) return;
    const done = await actions.run(() => actions.api.deleteTransaction(transaction.id).then(() => true), () => 'Deleted');
    if (done) onDone();
  }

  const keys = (e: KeyboardEvent) => {
    e.stopPropagation();
    if (e.key === 'Enter' && !(e.target instanceof HTMLButtonElement)) { e.preventDefault(); void save(); }
    else if (e.key === 'Escape') { e.preventDefault(); onDone(); }
  };
  const label = transaction ? `${transaction.payeeName ?? 'transaction'}, ` : 'new transaction, ';

  return (
    <tr className="editing cur" onKeyDown={keys}>
      <td></td>
      <td><input type="date" min="1900-01-01" max="2999-12-31" aria-label={`Date, ${label}`} value={f.date} onChange={(e) => set('date')(e.target.value)} /></td>
      <td>
        {isTransfer ? <small>No payee on a transfer</small> : (
          <>
            <input ref={payeeRef} type="text" list={`${id}-payees`} autoComplete="off" placeholder="Payee, start typing" aria-label={`Payee, ${label}`}
              value={f.payee} onChange={(e) => choosePayee(e.target.value)} />
            <datalist id={`${id}-payees`}>{payees.map((p) => <option key={p.id} value={p.name} />)}</datalist>
          </>
        )}
      </td>
      <td>
        {isSplit ? <small>Split: lines unchanged</small> : (
          <>
            <input type="text" list={`${id}-cats`} autoComplete="off" placeholder="Category or transfer" aria-label={`Category, ${label}`}
              value={f.category} onChange={(e) => set('category')(e.target.value)}
              aria-invalid={problem?.field === 'category' ? true : undefined} aria-describedby={problem ? `${id}-problem` : undefined} />
            <datalist id={`${id}-cats`}>{options.map((o) => <option key={o.label} value={o.label} />)}</datalist>
          </>
        )}
      </td>
      <td className="hide-s"><input type="text" placeholder="Note" aria-label={`Note, ${label}`} value={f.memo} onChange={(e) => set('memo')(e.target.value)} /></td>
      <td><input ref={amountRef} type="text" placeholder="0.00" aria-label={`Amount out, ${label}`} inputMode="decimal" value={f.out} onChange={(e) => set('out')(e.target.value)} /></td>
      <td><input type="text" placeholder="0.00" aria-label={`Amount in, ${label}`} inputMode="decimal" value={f.in} onChange={(e) => set('in')(e.target.value)} /></td>
      <td colSpan={2}>
        <div className="rowacts">
          {problem && <span id={`${id}-problem`} className="neg" role="alert">{problem.text}</span>}
          <button type="button" className="btn" onClick={() => void save()}>Save</button>
          <button type="button" className="btn ghost" onClick={() => onDone()}>Cancel</button>
          {transaction && !confirmDelete && <button type="button" className="btn ghost" onClick={() => setConfirmDelete(true)}>Delete</button>}
          {transaction && confirmDelete && (
            <>
              <span role="alert">Delete it{transaction.transferAccountId ? ' and the other side of the transfer' : ''}?</span>
              <button type="button" className="btn" onClick={() => void remove()}>Yes, delete</button>
            </>
          )}
        </div>
      </td>
    </tr>
  );
}
