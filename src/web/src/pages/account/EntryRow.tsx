import { useEffect, useId, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import type { Account, Transaction } from '../../api/types';
import { today } from '../../clock';
import { toIso } from '../../dates';
import {
  columnsOf, createBody, editBody, findOption, formFromTransaction, hiddenLineOptions, labelFor, leftToSplit, lineOptions, newLine, plainRowTakesNoCategory, readEntry,
  type EntryForm, type EntryOption,
} from '../../register/entry';
import { keys as queryKeys } from '../../queries';
import { UNDO_TEXT } from '../../labels';
import { SplitLines, type LineField } from './SplitLines';
import type { useRegisterActions } from './useRegisterActions';

/**
 * The row for adding a transaction, or editing one in place. Payees used before
 * are offered as you type, and choosing one fills in the category it last had
 * (brief 5.2), except on a split. Choosing Split in the Category box opens its
 * lines beneath the row (SplitLines). Enter saves, Escape cancels.
 */
export function EntryRow({ accountId, accountGroup, options: allOptions, transaction, actions, onDone }: {
  accountId: string; accountGroup: Account['group']; options: EntryOption[]; transaction?: Transaction;
  actions: ReturnType<typeof useRegisterActions>; onDone: (saved?: Transaction) => void;
}) {
  // A starting balance has only a date, an amount and a memo, so it is not offered Split.
  const options = useMemo(
    () => (transaction?.isStartingBalance ? allOptions.filter((o) => o.choice.kind !== 'split') : allOptions), [allOptions, transaction?.isStartingBalance]);
  // A stored split line on a hidden category opens showing it, as an extra answer for the lines only.
  const extras = useMemo(() => (transaction ? hiddenLineOptions(transaction, options) : []), [transaction, options]);
  const [f, setF] = useState<EntryForm>(() => transaction
    ? formFromTransaction(transaction, (c) => labelFor([...options, ...extras], c))
    : { date: toIso(today()), payee: '', category: '', memo: '', out: '', in: '', lines: [] });
  const [confirmDelete, setConfirmDelete] = useState(false);
  // A refusal, found before the round trip or given by the server, shown in the row (and the box it is about marked) until the row is edited.
  const [problem, setProblem] = useState<{ text: string; field?: 'category'; line?: number } | null>(null);
  // The line (by key) or Add line button to move the focus to once drawn.
  const [focusTo, setFocusTo] = useState<number | 'add' | null>(null);
  const payeeRef = useRef<HTMLInputElement>(null);
  const amountRef = useRef<HTMLInputElement>(null);
  const saving = useRef(false);
  // The last category the box held, which the first line takes when the row becomes a split.
  const lastCategory = useRef(transaction?.categoryId ? labelFor(options, { kind: 'category', id: transaction.categoryId }) : '');
  const id = useId();
  // What the box says is found among the answers, whose labels are unique: no category name can be read as Split or a transfer.
  const chosen = findOption(options, f.category)?.choice.kind;
  const isSplit = chosen === 'split';
  const isTransfer = chosen === 'transfer';
  const existing = transaction ? columnsOf(transaction) : null;
  const { data: payees = [] } = useQuery({
    queryKey: queryKeys.payees(actions.api.budgetId, f.payee.trim().toLowerCase()), queryFn: () => actions.api.searchPayees(f.payee.trim()), placeholderData: (p) => p, enabled: !isTransfer,
  });
  // Any edit to the row takes its refusal away.
  const edit = (change: (prev: EntryForm) => EntryForm) => { setProblem(null); setF(change); };
  const set = (k: 'date' | 'payee' | 'memo' | 'out' | 'in') => (v: string) => edit((prev) => ({ ...prev, [k]: v }));

  // The payee comes first: the date already says today, and a date box swallows typing and Tab.
  useEffect(() => { payeeRef.current?.focus(); }, []);

  useEffect(() => {
    if (focusTo === null) return;
    const target = focusTo === 'add' ? '[data-add-line]' : `[data-line="${focusTo}"]`;
    document.querySelector<HTMLElement>(target)?.focus();
    setFocusTo(null);
  }, [focusTo]);

  function setCategory(value: string) {
    const match = findOption(options, value);
    if (match?.choice.kind === 'category') lastCategory.current = match.label;
    // Becoming a split opens two lines, the first with the row's category. Lines hidden by a change back are kept and come back.
    edit((prev) => ({
      ...prev, category: value,
      lines: match?.choice.kind === 'split' && !prev.lines.length ? [newLine(lastCategory.current), newLine()] : prev.lines,
    }));
  }

  function choosePayee(value: string) {
    set('payee')(value);
    const match = payees.find((p) => p.name.toLowerCase() === value.trim().toLowerCase());
    const remembered = match?.lastCategoryId ? labelFor(options, { kind: 'category', id: match.lastCategoryId }) : '';
    if (remembered && !f.category.trim()) { setCategory(remembered); amountRef.current?.focus(); }
  }

  const setLine = (i: number, k: LineField, v: string) =>
    edit((prev) => ({ ...prev, lines: prev.lines.map((l, j) => (j === i ? { ...l, [k]: v } : l)) }));
  function addLine() {
    const line = newLine();
    edit((prev) => ({ ...prev, lines: [...prev.lines, line] }));
    setFocusTo(line.key);
  }
  function removeLine(i: number) {
    // The focus goes to the line that takes its place, or to Add line after the last.
    const next = f.lines[i + 1];
    edit((prev) => ({ ...prev, lines: prev.lines.filter((_, j) => j !== i) }));
    setFocusTo(next ? next.key : 'add');
  }

  async function save() {
    if (saving.current) return;
    // Everything needs a category, except what the server lets stand without one: a starting balance, and a plain row
    // on a loan. A transfer being edited keeps needing an answer: an empty box would otherwise turn it into a plain row.
    const entry = readEntry(f, options, !transaction, existing, !transaction?.isStartingBalance && !plainRowTakesNoCategory(accountGroup, transaction), extras);
    if ('error' in entry) return setProblem({ text: entry.error, field: entry.field, line: entry.line });
    setProblem(null);
    saving.current = true;
    const refused = (text: string) => setProblem({ text });
    const saved = transaction
      ? await actions.run(() => actions.api.updateTransaction(transaction.id, editBody(transaction, entry)), () => 'Saved', refused,
        actions.stepNamed((t) => UNDO_TEXT.changed(actions.about(t))))
      : await actions.run(() => actions.api.createTransaction(createBody(accountId, entry)), () => 'Saved', refused,
        actions.stepNamed((t) => UNDO_TEXT.added(actions.about(t))));
    saving.current = false;
    if (saved) onDone(saved);
  }

  async function remove() {
    if (!transaction) return;
    const done = await actions.run(() => actions.api.deleteTransaction(transaction.id), () => 'Deleted', undefined,
      actions.stepNamed(() => UNDO_TEXT.deleted(actions.about(transaction))));
    if (done) onDone();
  }

  const keys = (e: KeyboardEvent) => {
    e.stopPropagation();
    if (e.key === 'Enter' && !(e.target instanceof HTMLButtonElement)) { e.preventDefault(); void save(); }
    else if (e.key === 'Escape') { e.preventDefault(); onDone(); }
  };
  const label = transaction ? `${transaction.payeeName ?? 'transaction'}, ` : 'new transaction, ';

  const rowActions = (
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
  );

  return (
    <>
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
          <input type="text" list={`${id}-cats`} autoComplete="off" placeholder="Category or transfer" aria-label={`Category, ${label}`}
            value={f.category} onChange={(e) => setCategory(e.target.value)}
            aria-invalid={problem?.field === 'category' && problem.line === undefined ? true : undefined} aria-describedby={problem ? `${id}-problem` : undefined} />
          <datalist id={`${id}-cats`}>{options.map((o) => <option key={o.label} value={o.label} />)}</datalist>
        </td>
        <td className="hide-s"><input type="text" placeholder="Note" aria-label={`Note, ${label}`} value={f.memo} onChange={(e) => set('memo')(e.target.value)} /></td>
        <td><input ref={amountRef} type="text" placeholder="0.00" aria-label={`Amount out, ${label}`} inputMode="decimal" value={f.out} onChange={(e) => set('out')(e.target.value)} /></td>
        <td><input type="text" placeholder="0.00" aria-label={`Amount in, ${label}`} inputMode="decimal" value={f.in} onChange={(e) => set('in')(e.target.value)} /></td>
        <td colSpan={2}>{!isSplit && rowActions}</td>
      </tr>
      {isSplit && (
        <SplitLines lines={f.lines} lineOptions={[...lineOptions(options), ...extras]} listId={`${id}-linecats`} left={leftToSplit(f, existing)}
          invalidLine={problem?.line} problemId={`${id}-problem`}
          onLine={setLine} onAdd={addLine} onRemove={removeLine} onKeyDown={keys} actions={rowActions} />
      )}
    </>
  );
}
