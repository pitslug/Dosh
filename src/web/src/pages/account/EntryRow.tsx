import { useEffect, useId, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import type { Account, Payee, Transaction } from '../../api/types';
import { today } from '../../clock';
import { toIso } from '../../dates';
import {
  columnsOf, createBody, editBody, findOption, formFromTransaction, hiddenLineOptions, labelFor, leftToSplit, lineOptions, newLine, otherLegHoldsCategory, payeeOptions,
  payeeTextFor, plainRowTakesNoCategory, readEntry,
  type EntryForm, type EntryOption,
} from '../../register/entry';
import { keys as queryKeys } from '../../queries';
import { UNDO_TEXT } from '../../labels';
import { SplitLines, type LineField } from './SplitLines';
import type { useRegisterActions } from './useRegisterActions';

/**
 * The row for adding a transaction, or editing one in place. The Payee box offers a
 * transfer to each other account first, then payees used before as you type;
 * choosing a payee fills in the category it last had (brief 5.2), except on a split,
 * and a transfer never does. A transfer with no budget effect shows a note in place
 * of the Category box; one that carries an effect keeps the box (SPEC 2.4). Choosing
 * Split in the Category box opens its lines beneath the row (SplitLines). Enter
 * saves, Escape cancels.
 */
export function EntryRow({ accountId, accountGroup, accounts, options: allOptions, transaction, actions, onDone }: {
  accountId: string; accountGroup: Account['group']; accounts: Account[]; options: EntryOption[]; transaction?: Transaction;
  actions: ReturnType<typeof useRegisterActions>; onDone: (saved?: Transaction) => void;
}) {
  // A starting balance has only a date, an amount and a memo, so it is not offered Split or a transfer.
  const options = useMemo(
    () => (transaction?.isStartingBalance ? allOptions.filter((o) => o.choice.kind !== 'split') : allOptions), [allOptions, transaction?.isStartingBalance]);
  // A stored split line on a hidden category opens showing it, as an extra answer for the lines only.
  const extras = useMemo(() => (transaction ? hiddenLineOptions(transaction, options) : []), [transaction, options]);
  // Every saved payee the box has been given while the row is open, the row's own first, so an answer stays an answer
  // after the search moves on (a "Name (payee)" label searches for nothing).
  const [known, setKnown] = useState<Payee[]>(() =>
    transaction?.payeeName && transaction.payeeId ? [{ id: transaction.payeeId, name: transaction.payeeName, lastCategoryId: null }] : []);
  const payeeOpts = useMemo(() => payeeOptions(accounts, accountId, known, { include: transaction?.transferAccountId, offerTransfers: !transaction?.isStartingBalance }),
    [accounts, accountId, known, transaction?.transferAccountId, transaction?.isStartingBalance]);
  const [f, setF] = useState<EntryForm>(() => transaction
    ? formFromTransaction(transaction, (c) => labelFor([...options, ...extras], c), payeeTextFor(payeeOpts, transaction))
    : { date: toIso(today()), payee: '', category: '', memo: '', out: '', in: '', lines: [] });
  const [confirmDelete, setConfirmDelete] = useState(false);
  // A refusal, found before the round trip or given by the server, shown in the row (and the box it is about marked) until the row is edited.
  const [problem, setProblem] = useState<{ text: string; field?: 'category' | 'payee'; line?: number } | null>(null);
  // The line (by key) or Add line button to move the focus to once drawn.
  const [focusTo, setFocusTo] = useState<number | 'add' | null>(null);
  const payeeRef = useRef<HTMLInputElement>(null);
  const amountRef = useRef<HTMLInputElement>(null);
  const saving = useRef(false);
  // The last category the box held, which the first line takes when the row becomes a split.
  const lastCategory = useRef(transaction?.categoryId ? labelFor(options, { kind: 'category', id: transaction.categoryId }) : '');
  // The category a remembered payee filled in, while the person has not touched the box since; null otherwise.
  const autoFilled = useRef<string | null>(null);
  const id = useId();
  // What each box says is found among its answers, whose labels are unique: no payee name can be read as a transfer
  // and no category name as Split.
  const transfer = findOption(payeeOpts, f.payee)?.transfer;
  const categoryShown = !transfer || transfer.carriesEffect;
  const isSplit = !transfer && findOption(options, f.category)?.choice.kind === 'split';
  // A transfer is never a split, so its Category box does not offer Split.
  const categoryOpts = useMemo(() => (transfer ? options.filter((o) => o.choice.kind !== 'split') : options), [transfer, options]);
  const existing = transaction ? columnsOf(transaction) : null;
  const here = accounts.find((a) => a.id === accountId)?.group;
  const before = transaction?.transferAccountId ? accounts.find((a) => a.id === transaction.transferAccountId)?.group : undefined;
  // Only while the server says the row has its category: a transfer brought in with none is flagged (needsCategory),
  // and an empty box must not look answered or be saved as "keep it".
  const heldByOtherLeg = !!transaction?.transferAccountId && !transaction.needsCategory && otherLegHoldsCategory(here, before);
  // On the loan or tracking side of a stored transfer the cash leg holds the category, so an empty box keeps it.
  const categoryPlaceholder = heldByOtherLeg && transfer?.carriesEffect ? 'Kept from the other side' : 'Category';
  const { data: payees } = useQuery({
    queryKey: queryKeys.payees(actions.api.budgetId, f.payee.trim().toLowerCase()), queryFn: () => actions.api.searchPayees(f.payee.trim()), placeholderData: (p) => p, enabled: !transfer,
  });
  useEffect(() => {
    if (!payees?.length) return;
    setKnown((prev) => {
      const ids = new Set(prev.map((p) => p.id));
      const fresh = payees.filter((p) => !ids.has(p.id));
      // The row's own payee was seeded without its remembered category; the search's copy replaces it.
      const updated = prev.map((p) => payees.find((q) => q.id === p.id) ?? p);
      return fresh.length || updated.some((p, i) => p !== prev[i]) ? [...updated, ...fresh] : prev;
    });
  }, [payees]);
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
    // Only a saved payee remembers a category; a transfer's answer has none, and a category filled in from a payee
    // and not touched since is taken away again, so a transfer is never filed under the payee's category unseen.
    const match = findOption(payeeOpts, value);
    if (match?.transfer && autoFilled.current !== null && f.category === autoFilled.current) { autoFilled.current = null; setCategory(''); return; }
    const remembered = match?.payee?.lastCategoryId;
    const label = remembered ? labelFor(options, { kind: 'category', id: remembered }) : '';
    if (label && !f.category.trim()) { setCategory(label); autoFilled.current = label; amountRef.current?.focus(); }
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
    // on a loan. A transfer chosen in Payee follows its own rule (readEntry). A stored transfer keeps needing a payee,
    // so an emptied Payee box never turns it into a plain row.
    const entry = readEntry(f, options, !transaction || !!transaction.transferAccountId, existing,
      !transaction?.isStartingBalance && !plainRowTakesNoCategory(accountGroup), extras,
      { payees: payeeOpts, otherLegHoldsCategory: heldByOtherLeg, payeeMustExist: !!transaction?.transferAccountId });
    if ('error' in entry) return setProblem({ text: entry.error, field: entry.field, line: entry.line });
    setProblem(null);
    saving.current = true;
    const refused = (text: string) => setProblem({ text });
    // Save on a row waiting for approval also asks the server to approve it if it then has a category (it decides).
    const waiting = !!transaction?.needsApproval;
    const approved = (t: Transaction) => waiting && !t.needsApproval;
    const saved = transaction
      ? await actions.run(() => actions.api.updateTransaction(transaction.id, { ...editBody(transaction, entry), ...(waiting && { approveIfReady: true }) }),
        (t) => (approved(t) ? 'Saved and approved' : 'Saved'), refused,
        actions.stepNamed((t) => (approved(t) ? UNDO_TEXT.changedAndApproved : UNDO_TEXT.changed)(actions.about(t))))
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
          <input ref={payeeRef} type="text" list={`${id}-payees`} autoComplete="off" placeholder="Payee or transfer" aria-label={`Payee, ${label}`}
            value={f.payee} onChange={(e) => choosePayee(e.target.value)}
            aria-invalid={problem?.field === 'payee' ? true : undefined} aria-describedby={problem ? `${id}-problem` : undefined} />
          <datalist id={`${id}-payees`}>{payeeOpts.map((o) => <option key={o.label} value={o.label} />)}</datalist>
        </td>
        <td>
          {!categoryShown ? <small>No category on a transfer</small> : (
            <>
              <input type="text" list={`${id}-cats`} autoComplete="off" placeholder={categoryPlaceholder} aria-label={`Category, ${label}`}
                value={f.category} onChange={(e) => { autoFilled.current = null; setCategory(e.target.value); }}
                aria-invalid={problem?.field === 'category' && problem.line === undefined ? true : undefined} aria-describedby={problem ? `${id}-problem` : undefined} />
              <datalist id={`${id}-cats`}>{categoryOpts.map((o) => <option key={o.label} value={o.label} />)}</datalist>
            </>
          )}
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
