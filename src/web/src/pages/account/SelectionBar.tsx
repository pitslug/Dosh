import { forwardRef, useEffect, useState, type ForwardedRef, type MouseEvent, type ReactElement, type Ref } from 'react';
import type { AllocationMoves, CategoryGroup, TransactionBase } from '../../api/types';
import { MOVE_ALLOCATIONS_TEXT } from '../../labels';
import { formatMoney } from '../../money';
import { findOption, type EntryOption } from '../../register/entry';
import { movesWords } from '../../register/allocationMoves';
import { categorySections } from '../../register/lists';
import { isWholeTransfer } from '../../register/logic';
import { CloseIcon, PadlockIcon } from '../../ui/icons';
import type { CategoryOption } from './categoryOptions';
import { EntryCombo } from './EntryCombo';
import { UNALLOCATED_OPTION, type useRegisterActions } from './useRegisterActions';
import { KEPT } from './useRegisterList';

type Mode = 'idle' | 'category';

/**
 * Actions for the selected transactions, whatever their state (brief 5.2). Delete asks in the bar above the list (`DeleteBar`),
 * and so does Change category when a ticked row it reaches is reconciled (`onSetCategory`, `useRegisterList`'s
 * `changeCategoryOf`; owner, 4 December 2026).
 */
export function SelectionBar<T extends TransactionBase>({ picked, onClear, onDelete, onSetCategory, actions, categories, inert = false, hidden = false }: {
  picked: T[]; onClear: () => void; onDelete: (list: T[]) => void; actions: ReturnType<typeof useRegisterActions>; categories: CategoryOption[];
  /** Change category on the ticked rows: sends at once, or asks first; resolves truthy once a change was sent and accepted. */
  onSetCategory: (list: T[], categoryId: string, label: string) => Promise<unknown>;
  /** The rows on screen are borrowed while a new read loads: its actions do nothing until they land (`aria-disabled`). */
  inert?: boolean;
  /** Out of sight while a question about its change of category is asked, so what was chosen survives Keep. */
  hidden?: boolean;
}) {
  const [mode, setMode] = useState<Mode>('idle');
  const [categoryId, setCategoryId] = useState('');
  // A selection emptied (cleared, or a new search or filter) starts the next one on the bar's buttons.
  const none = !picked.length;
  useEffect(() => { if (none) setMode('idle'); }, [none]);
  if (none) return null;
  const ids = picked.map((t) => t.id);
  const net = picked.reduce((s, t) => s + t.amountCents, 0);
  // Back to its buttons once a change was sent and accepted; after Keep the chosen category stays.
  const done = (r: unknown) => { if (r && r !== KEPT) setMode('idle'); };

  return (
    <div className="selbar" role="toolbar" aria-label="Actions for selected transactions" hidden={hidden || undefined}>
      <b>{picked.length} selected</b><span>adds up to {formatMoney(net)}</span>
      {mode === 'idle' && (
        <>
          <button type="button" className="btn ghost" aria-disabled={inert || undefined} onClick={() => { if (!inert) void actions.bulk(ids, 'clear', undefined, picked); }}>Mark cleared</button>
          <button type="button" className="btn ghost" aria-disabled={inert || undefined} onClick={() => { if (!inert) void actions.bulk(ids, 'unclear', undefined, picked); }}>Mark not cleared</button>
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
            {categories.map((c) => <option key={c.value} value={c.value}>{c.label}</option>)}
          </select>
          <button type="button" className="btn" disabled={!categoryId}
            aria-disabled={inert || undefined} onClick={() => {
              if (inert) return;
              const label = categories.find((c) => c.value === categoryId)?.label ?? '';
              void onSetCategory(picked, categoryId, label).then(done);
            }}>Apply</button>
          <button type="button" className="btn ghost" onClick={() => setMode('idle')}>Cancel</button>
        </>
      )}
    </div>
  );
}

/**
 * All accounts' selection bar (mockups/all-accounts.html), one line: how many are ticked and what they add up to, a clear
 * button, the Category box (the register's list: choosing an answer sets it on every ticked row in one bulk call, reconciled
 * rows included, since only their category changes, after asking when any is reconciled (`onSetCategory`; owner, 4 December
 * 2026); the server leaves alone what takes none), Approve, Mark cleared, Mark
 * not cleared and Delete, and a note of how many are reconciled. The Category box offers Unallocated (income) as the row's own
 * does, and categories; never Split (owner, 4 December 2026). The server leaves alone, and counts, rows that take no income.
 *
 * `matching` (owner, 3 December 2026; SPEC 4.4): when every loaded row is ticked and the server counts more, the bar offers
 * them all ("Select all N that match"). With everything matching selected it says so, offers the way back to the loaded
 * rows, and only its Category box acts, through `onChooseMatching` (the page asks first); the other actions work on ticked
 * rows only and are `aria-disabled`. Every count is the server's.
 */
export const ManySelectionBar = forwardRef(function ManySelectionBar<T extends TransactionBase>({ picked, onClear, onDelete, onSetCategory, onChecked, actions, groups, options, inert = false, matching, hidden = false }: {
  picked: T[]; onClear: () => void; onDelete: (list: T[]) => void; onSetCategory: (list: T[], categoryId: string, label: string) => Promise<unknown>;
  /** Checked (SPEC 4.42): offered only under the filter of what the AI assistant changed; takes the ticked rows' marks off. */
  onChecked?: (list: T[]) => void;
  actions: ReturnType<typeof useRegisterActions>; groups: CategoryGroup[]; options: EntryOption[]; inert?: boolean; matching?: MatchingSelection;
  /** Out of sight while a question about its change of category is asked, so the chosen category survives Keep. */
  hidden?: boolean;
}, ref: ForwardedRef<HTMLInputElement>) {
  const [text, setText] = useState('');
  if (!picked.length) return null;
  const all = matching?.on ? matching : undefined;
  const net = picked.reduce((s, t) => s + t.amountCents, 0);
  const rec = picked.filter((t) => t.state === 'reconciled').length;
  const waiting = picked.some((t) => t.needsApproval);
  const leave = rec ? `Leaves the ${rec} reconciled alone` : undefined;
  // Categories and Unallocated (income), as the row's Category box offers them; never Split.
  const categories = options.filter((o) => o.choice.kind === 'category' || o.choice.kind === 'income');
  async function choose(label: string) {
    if (inert) return;
    setText(label);
    const o = findOption(categories, label);
    const value = o?.choice.kind === 'category' ? o.choice.id : o?.choice.kind === 'income' ? UNALLOCATED_OPTION : null;
    if (value === null) return;
    if (all) { all.onChooseMatching(value, label); setText(''); return; }
    // Asks first, in the bar above the list, when a ticked row it reaches is reconciled (owner, 4 December 2026).
    if (await onSetCategory(picked, value, label) !== KEPT) setText('');
  }
  // With everything matching selected, the actions below work on ticked rows only.
  const held = all ? HELD_MANY : undefined;
  return (
    <div className="selbar many" role="toolbar" aria-label="Actions for selected transactions" hidden={hidden || undefined}>
      {all
        ? <b title="Every transaction the filters match, loaded or not">All {all.total.toLocaleString('en-AU')} matching selected</b>
        : <b>{picked.length} selected</b>}
      <button type="button" className="btn ghost ic xsel" aria-label="Clear selection" title="Clear selection (Esc)" onClick={onClear}><CloseIcon /></button>
      {all
        ? <button type="button" className="btn ghost" onClick={all.onLoadedOnly}>Select only the {picked.length.toLocaleString('en-AU')} loaded</button>
        : <span>adds up to {formatMoney(net)}</span>}
      {matching && !matching.on && matching.offer && (
        <button type="button" className="btn ghost" aria-disabled={inert || undefined}
          onClick={() => { if (!inert) matching.onSelectAll(); }}>Select all {matching.total.toLocaleString('en-AU')} that match</button>
      )}
      <span className="bcat">
        <EntryCombo ref={ref} placeholder="Change category to…" aria-label="Change the category of the selected transactions" listLabel="Categories" minWidth={300}
          value={text} onType={setText} onChoose={(label) => void choose(label)} sections={(q) => categorySections({ groups, options: categories, q })} />
      </span>
      {onChecked && (
        <button type="button" className="btn ghost" title={held ?? 'These are right: take the AI mark off'} aria-disabled={inert || !!held || undefined}
          onClick={() => { if (!inert && !held) onChecked(picked); }}>Checked</button>
      )}
      <button type="button" className="btn ghost" aria-disabled={waiting && !inert && !held ? undefined : true} title={held ?? (waiting ? undefined : 'Nothing to approve')}
        onClick={() => { if (inert || held) return; if (waiting) actions.approve(picked); else actions.toast('Nothing to approve'); }}>Approve</button>
      <button type="button" className="btn ghost" title={held ?? leave} aria-disabled={inert || !!held || undefined} onClick={() => { if (!inert && !held) void actions.bulk(picked.map((t) => t.id), 'clear', undefined, picked); }}>Mark cleared</button>
      <button type="button" className="btn ghost" title={held ?? leave} aria-disabled={inert || !!held || undefined} onClick={() => { if (!inert && !held) void actions.bulk(picked.map((t) => t.id), 'unclear', undefined, picked); }}>Mark not cleared</button>
      <button type="button" className="btn ghost" title={held ?? leave} aria-disabled={inert || !!held || undefined} onClick={() => { if (!inert && !held) onDelete(picked); }}>Delete</button>
      {rec > 0 && !all && <span className="recnote" title="A reconciled row's category can change; nothing else on it does"><PadlockIcon /><span>{rec} reconciled: category only</span></span>}
    </div>
  );
}) as <T extends TransactionBase>(props: {
  picked: T[]; onClear: () => void; onDelete: (list: T[]) => void; onSetCategory: (list: T[], categoryId: string, label: string) => Promise<unknown>;
  onChecked?: (list: T[]) => void; actions: ReturnType<typeof useRegisterActions>;
  groups: CategoryGroup[]; options: EntryOption[]; inert?: boolean; matching?: MatchingSelection; hidden?: boolean; ref?: Ref<HTMLInputElement>;
}) => ReactElement | null;

/** Why an action other than Change category does nothing while everything matching is selected. */
export const HELD_MANY = 'Works on ticked rows only';

/**
 * All accounts' "everything matching" (SPEC 4.4). `total`: the server's count. `offer`: every loaded row is ticked and the
 * server counts more. `on`: everything matching is selected.
 */
export interface MatchingSelection {
  total: number; offer: boolean; on: boolean;
  onSelectAll: () => void; onLoadedOnly: () => void; onChooseMatching: (categoryId: string, label: string) => void;
}

/** Yes on a question asked after a warning: a click that is the second of a double click answers nothing. */
const onlyFirstClick = (go: () => void) => (e: MouseEvent) => { if (e.detail > 1) return; go(); };

/**
 * What changing the category of everything matching asks, once, in the bar above the list (the page's confirm, as Delete
 * asks). Its words say only what is known before the press: the server's count of rows matching, and that transfers, splits
 * and starting balances keep theirs (the answer counts them), and for Unallocated (`income`) that only cash rows take income.
 * Reconciled rows are not counted: their category changes like any other (owner, 8 December 2026). Its keys are the register's,
 * as Delete's are (`useRegisterList`'s `asking`).
 */
export function ChangeMatchingBar({ count, label, income = false, onYes, onKeep }: {
  count: number; label: string; income?: boolean; onYes: () => void; onKeep: () => void;
}) {
  return (
    <div className="selbar" role="alertdialog" aria-labelledby="change-matching-question">
      <b id="change-matching-question">Change up to {count.toLocaleString('en-AU')} transaction{count === 1 ? '' : 's'} to {label}?</b>
      <span>Skips transfers, splits and starting balances.</span>
      {income && <span>{ONLY_CASH_TAKES_INCOME}</span>}
      <button type="button" className="btn" autoFocus onClick={onlyFirstClick(onYes)}>Yes, change</button>
      <button type="button" className="btn ghost" onClick={onKeep}>Cancel</button>
    </div>
  );
}

/** What a change to Unallocated says of the rows it leaves alone (SPEC 4.4: income only on a cash account). */
export const ONLY_CASH_TAKES_INCOME = 'Skips rows not on a cash account.';

/**
 * A question about unlocking a reconciled row, in the bar above the list (owner, 8 December 2026; SPEC 4.4): "Unlock and save?"
 * (Save changed a field the reconcile locks, refused with `reconciled_locked`), "Unlock and delete?" or "Unlock and mark not
 * cleared?", with the server's words. Its yes does the action with the unlock in one write; Cancel sends nothing (Unlock and
 * save's keeps the edit row open with what was typed). The focus starts on the yes; its keys are Delete's (`useRegisterList`).
 */
export function UnlockBar({ title, yes, words, onYes, onKeep }: { title: string; yes: string; words: string; onYes: () => void; onKeep: () => void }) {
  return (
    <div className="selbar" role="alertdialog" aria-labelledby="unlock-question" aria-describedby="unlock-words">
      <b id="unlock-question">{title}</b>
      <span id="unlock-words">{words}</span>
      <button type="button" className="btn" autoFocus onClick={onlyFirstClick(onYes)}>{yes}</button>
      <button type="button" className="btn ghost" onClick={onKeep}>Cancel</button>
    </div>
  );
}

/**
 * "Move past allocations too?" in the bar above the list (owner, 5 December 2026; SPEC 4.4), after any reconciled question: Yes
 * sends the change with the moves, No sends the change alone, Cancel sends nothing. Delete's keys (`useRegisterList`): Enter is
 * Yes, Escape is Cancel. The focus starts on Yes.
 */
export function MoveAllocationsBar({ moves, onYes, onNo, onCancel }: { moves: AllocationMoves; onYes: () => void; onNo: () => void; onCancel: () => void }) {
  return (
    <div className="selbar" role="alertdialog" aria-labelledby="move-allocations-question" aria-describedby="move-allocations-figures">
      <b id="move-allocations-question">{MOVE_ALLOCATIONS_TEXT.question}</b>
      <span id="move-allocations-figures">{movesWords(moves)}</span>
      {moves.leftOut.map((l) => <span key={l.month}>{l.words}</span>)}
      {/* A month left out keeps its allocations, so its figures change: the promise then covers only the months moved. */}
      <span>{moves.leftOut.length ? MOVE_ALLOCATIONS_TEXT.keepsMoved : MOVE_ALLOCATIONS_TEXT.keeps}</span>
      <button type="button" className="btn" autoFocus onClick={onlyFirstClick(onYes)}>{MOVE_ALLOCATIONS_TEXT.yes}</button>
      <button type="button" className="btn ghost" onClick={onlyFirstClick(onNo)}>{MOVE_ALLOCATIONS_TEXT.no}</button>
      <button type="button" className="btn ghost" onClick={onCancel}>{MOVE_ALLOCATIONS_TEXT.cancel}</button>
    </div>
  );
}

/**
 * What Delete asks (owner review, 2 December 2026), naming what it will delete: one row by its Payee column's words (or
 * "this transaction") and its amount as the row shows it, "Delete Woolworths, $45.20?", a transfer or payment adding
 * " and the other side of the transfer"; several by count, "Delete these 3 transactions?", adding ", and the other side
 * of 2 transfers" when some are transfers.
 */
function deleteQuestion<T extends TransactionBase>(list: T[], payeeOf: (t: T) => string): string {
  const one = list.length === 1 ? list[0] : undefined;
  // A lone leg has no other side to delete (owner, 5 December 2026).
  if (one) return `Delete ${payeeOf(one) || 'this transaction'}, ${formatMoney(Math.abs(one.amountCents))}${isWholeTransfer(one) ? ' and the other side of the transfer' : ''}?`;
  const transfers = list.filter(isWholeTransfer).length;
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
      <button type="button" className="btn ghost" onClick={onKeep}>Cancel</button>
    </div>
  );
}
