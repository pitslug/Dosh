import { useReducer, useRef } from 'react';
import { api, ApiError, errorText } from '../../api';
import type { Account, AllocationMoves, Id, PaymentLearned, RuleMade } from '../../api/types';
import type { BulkAction, BulkFilter, BulkResult, BulkTarget, TransactionBase, TransactionState } from '../../api/types';
import { MOVE_ALLOCATIONS_TEXT, PAYEE_RULE_TEXT, PAYMENT_LEARNED, UNDO_TEXT } from '../../labels';
import { mergePair, tickCheck } from '../../register/logic';
import { aboutTransaction, registerUndoPage, type UndoPage } from '../../register/undo';
import { useInvalidateMoney } from '../../queries';
import { useUndoHistory, type StepOf } from '../../shell/UndoProvider';
import { useToast } from '../../ui/Toast';

export const UNALLOCATED_OPTION = '__unallocated__';

/** What a change of category sends (SPEC 4.4): a category by its id, or Unallocated (`UNALLOCATED_OPTION`) as income. */
export const bulkTarget = (value: string): BulkTarget => (value === UNALLOCATED_OPTION ? { isIncome: true } : { categoryId: value });
/** What one row's change of category sends: a category, or Unallocated as income. */
export const categoryBody = (value: string) => (value === UNALLOCATED_OPTION ? { isIncome: true, categoryId: null } : { categoryId: value });
/** The filter form of a change of category (SPEC 4.4): the filters, and the count and fingerprint of the read on screen. */
export const matchingBody = (filter: BulkFilter, shown: { count: number; fingerprint: string }, categoryId: string) =>
  ({ filter, expectedCount: shown.count, fingerprint: shown.fingerprint, action: 'setCategory' as const, ...bulkTarget(categoryId) });

/** What marking a row not cleared came to, from the answer: a bank row waits for approval again (SPEC 4.20). */
const unclearedWords = (words: string, r: { needsApproval: boolean }) => (r.needsApproval ? `${words}, so it waits for approval again` : words);

function bulkMessage(action: BulkAction, r: BulkResult, income = false): string {
  const verb = { clear: 'marked cleared', unclear: 'marked not cleared', setCategory: income ? 'marked as income' : 'given the category', delete: 'deleted' }[action];
  const plural = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`;
  // What setCategory left alone, in the server's counts (SPEC 4.4).
  const alone = [
    r.unchanged ? `${r.unchanged} already in it` : '',
    r.skippedTransfers ? plural(r.skippedTransfers, 'transfer', 'transfers') : '',
    r.skippedSplits ? plural(r.skippedSplits, 'split', 'splits') : '',
    r.skippedStartingBalances ? plural(r.skippedStartingBalances, 'starting balance', 'starting balances') : '',
    r.skippedNoIncome ? plural(r.skippedNoIncome, 'on an account that takes no income', 'on accounts that take no income') : '',
  ].filter(Boolean);
  return `${r.changed} ${verb}` +
    (r.skippedReconciled ? `, ${r.skippedReconciled} reconciled left alone` : '') +
    (r.skippedNoCategory ? `, ${r.skippedNoCategory} still need a category` : '') +
    (alone.length ? `; left alone: ${alone.join(', ')}` : '');
}

const BULK_STEP: Record<BulkAction, (n: number) => string> = {
  clear: UNDO_TEXT.bulkCleared, unclear: UNDO_TEXT.bulkNotCleared, setCategory: UNDO_TEXT.bulkCategory, delete: UNDO_TEXT.bulkDeleted,
};

/** A bulk clear's words when it left a past loan payment's allocations where they were (SPEC 4.4; owner to confirm). */
const stayed = (r: BulkResult) => (r.allocationsStayed ? (r.changed === 1 ? MOVE_ALLOCATIONS_TEXT.stayedOne : MOVE_ALLOCATIONS_TEXT.stayedMany) : '');
/**
 * What a write's answer says it applied of past months' allocations (SPEC 4.4), in words: "moved" only when its `months` is not
 * empty, then its left-out months' words. Only ever from the write's answer, never the preview or the person's choice.
 */
export const appliedWords = (applied: AllocationMoves | null | undefined, moved: string): string[] =>
  !applied ? [] : [applied.months.length ? moved : '', ...applied.leftOut.map((l) => l.words)];

/** The payee rule a write's answer says it made (SPEC 4.12), in words: the rule, then how many more waiting rows moved. */
export const ruleMadeWords = (made: RuleMade | null | undefined): string[] =>
  !made ? [] : [PAYEE_RULE_TEXT.made(made.text, made.payeeName), made.moved > 0 ? PAYEE_RULE_TEXT.moved(made.moved) : ''];

/** The payment a write's answer says it taught a payee (SPEC 4.24), in words. */
export const paymentLearnedWords = (learned: PaymentLearned | null | undefined): string[] => (learned ? [PAYMENT_LEARNED(learned.payeeName, learned.accountName)] : []);

/**
 * A toast's words with more sentences after them (the allocations moved or stayed, the months the server left out): the first
 * ends in a full stop when more follow; with nothing more it is left exactly as it was.
 */
export const withWords = (base: string, ...more: string[]) => {
  const extra = more.filter(Boolean);
  return extra.length ? [/[.!?]$/.test(base) ? base : `${base}.`, ...extra].join(' ') : base;
};

/** The step a write's answer names (SPEC 4.14), with words made from what was on screen. */
const stepNamed = <T extends { undoStepId: Id | null }>(label: (r: T) => string): StepOf<T> => (r) => ({ id: r.undoStepId, label: label(r) });

/** A tick on its way: what its row shows meanwhile, and the server's answer to it: whether it was accepted. */
interface TickOnItsWay { state: TransactionState; needsApproval: boolean; answered: Promise<boolean> }

/** Whether a row will plainly take a tick to `state`, so it may show it before the answer: never one that asks or needs a category. */
const takesTick = (t: TransactionBase, state: TransactionState) =>
  (state === 'cleared' ? t.state === 'uncleared' && tickCheck(t) === 'ok' : t.state === 'cleared');

/**
 * Changes to transactions, each followed by a refresh of balances, register and budget. `budgetId` is the budget of
 * the account on screen (its `budgetId`, from the server): every write and refresh goes there (SPEC 4.10). Every write
 * goes through the page's undo history (`target`: the account's register, or a page's own, such as All accounts'), which
 * disables Undo while it waits and keeps the step its answer names.
 */
export function useRegisterActions(
  budgetId: Id, target: Id | UndoPage, accountName: (id: Id) => string | undefined = () => undefined,
  accountGroup: (id: Id) => Account['group'] | undefined = () => undefined,
) {
  const toast = useToast();
  const invalidate = useInvalidateMoney();
  const history = useUndoHistory();
  const b = api.forBudget(budgetId);
  const page = typeof target === 'string' ? registerUndoPage(budgetId, target) : target;
  const about = (t: Pick<TransactionBase, 'accountId' | 'payeeName' | 'amountCents' | 'transferAccountId'>) => aboutTransaction(t, accountName, accountGroup);

  /**
   * Runs a write. A refusal is shown in its own words: in the toast, or through `onRefused` where the form shows it.
   * `stepOf` names the undo step its answer carries.
   */
  const run = async <T>(work: () => Promise<T>, message: (r: T) => string, onRefused?: (text: string, error: unknown) => void, stepOf: StepOf<T> = () => null) => {
    try {
      const r = await history.track(page, work, stepOf);
      // Every write waits for the refresh, which first cancels any register read begun before it, so nothing opens on
      // rows from before the write.
      await invalidate(budgetId);
      const words = message(r);
      if (words) toast(words);
      return r;
    } catch (e) {
      if (onRefused) onRefused(errorText(e), e);
      else toast(errorText(e));
      return undefined;
    }
  };

  /**
   * Ticks on their way, by row (SPEC 4.26): laid over the rows as they are drawn, never written to the query cache, so every
   * figure, count and the order still come from the server's answer. A row's entry goes when the write that made it has been
   * refused, or its refresh has landed; a later write's entry takes the place of an earlier one's.
   */
  const ticks = useRef(new Map<Id, TickOnItsWay>());
  const [, redraw] = useReducer((n: number) => n + 1, 0);
  /** A row as it is drawn: with the tick on its way, if it has one. */
  const shown = <T extends TransactionBase>(t: T): T => {
    const tick = ticks.current.get(t.id);
    return tick ? { ...t, state: tick.state, needsApproval: tick.needsApproval } : t;
  };
  /**
   * Runs the write `work` that ticks `list` to `state`, showing it at once. It is sent once any tick on its way on those rows has
   * been answered, so the last press always wins; with `onlyAfter` (a second press on one row, which undoes the first) it is not
   * sent at all if that one was refused. A write says nothing once every one of its rows has been ticked again: the later words
   * are the truth. One that got no answer may have been taken, so its rows are read again; the symbol goes back at once.
   */
  async function ticking<T>(list: TransactionBase[], state: TransactionState, work: () => Promise<T>, message: (r: T) => string, stepOf: StepOf<T>,
    { landed, onlyAfter }: { landed?: (r: T) => Pick<TickOnItsWay, 'state' | 'needsApproval'>; onlyAfter?: boolean } = {}) {
    const before = [...new Set(list.map((t) => ticks.current.get(t.id)?.answered))].filter((p) => p !== undefined);
    let answer: (accepted: boolean) => void = () => {};
    const mine: TickOnItsWay = { state, needsApproval: false, answered: new Promise((resolve) => { answer = resolve; }) };
    const ids = list.filter((t) => takesTick(shown(t), state)).map((t) => t.id);
    for (const id of ids) ticks.current.set(id, mine);
    redraw();
    try {
      if (before.length && (await Promise.all(before)).includes(false) && onlyAfter) return undefined;
      return await run(async () => {
        const r = await work();
        answer(true);
        if (landed) { Object.assign(mine, landed(r)); redraw(); }
        return r;
      }, (r) => (ids.length === list.length && ids.every((id) => ticks.current.get(id) !== mine) ? '' : message(r)), (text, e) => {
        toast(text);
        if (!(e instanceof ApiError)) void invalidate(budgetId);
      }, stepOf);
    } finally {
      // Refused, or never sent: what waits behind it goes on. (Already answered, this does nothing.)
      answer(false);
      for (const id of ids) if (ticks.current.get(id) === mine) ticks.current.delete(id);
      redraw();
    }
  }

  /** Marks one row cleared or not. A cleared row waiting for approval is approved. */
  function mark(t: TransactionBase, state: 'cleared' | 'uncleared', onlyAfter = false) {
    const { needsApproval } = shown(t);
    const step = state === 'uncleared' ? UNDO_TEXT.markedNotCleared : needsApproval ? UNDO_TEXT.approved : UNDO_TEXT.markedCleared;
    void ticking([t], state, () => b.updateTransaction(t.id, { state }), (r) =>
      withWords(state === 'cleared' ? (needsApproval ? 'Approved and cleared' : 'Marked cleared') : unclearedWords('Marked not cleared', r), r.allocationsStayed ? MOVE_ALLOCATIONS_TEXT.stayedOne : ''),
      stepNamed(() => step(about(t))), { onlyAfter, landed: (r) => ({ state: r.state, needsApproval: r.needsApproval }) });
  }

  return {
    shown,
    mark,
    /**
     * The row's tick and the C key: approve and clear, or untick. A reconciled row's tick asks to unlock it first, in the bar above the list
     * (`useRegisterList`'s `tick`), so it never comes here; if it did, the server's refusal is shown in its own words. The
     * approve-needs-a-category rule is the server's too.
     */
    toggle(t: TransactionBase) {
      // Against what the row shows: a second press while the first is on its way takes it back.
      mark(t, shown(t).state === 'uncleared' ? 'cleared' : 'uncleared', true);
    },
    /** Unlock and mark not cleared on a reconciled row (owner, 8 December 2026): the unlock and the change are one write and one step. */
    unlockAndUnclear(t: TransactionBase) {
      return run(() => b.updateTransaction(t.id, { unlock: true, state: 'uncleared' }), (r) => unclearedWords('Unlocked and marked not cleared', r), undefined,
        stepNamed(() => UNDO_TEXT.markedNotCleared(about(t))));
    },
    approve(list: TransactionBase[]) {
      // What the list read, or a tick just answered, says is waiting: a tick still on its way hides nothing from the person's press.
      const waiting = list.filter((t) => t.needsApproval || shown(t).needsApproval);
      const ids = waiting.map((t) => t.id);
      if (!ids.length) return toast('Nothing here needs approving');
      const one = waiting.length === 1 ? waiting[0] : undefined;
      void ticking(waiting, 'cleared', () => b.bulkTransactions({ ids, action: 'clear' }), (r) =>
        withWords((r.changed === 1 ? 'Approved and cleared' : `Approved and cleared ${r.changed}`) +
        (r.skippedNoCategory ? `, ${r.skippedNoCategory} still need a category` : ''), stayed(r)),
      stepNamed((r) => (one ? UNDO_TEXT.approved(about(one)) : UNDO_TEXT.bulkApproved(r.changed))));
    },
    /**
     * A bulk action on ticked rows. `rows` are the rows on screen the ids name: when a delete deleted just one of them (the
     * rest reconciled or gone), its step names that row as a single delete does, from the ids the server says it deleted; a
     * clear or unclear shows on them at once.
     */
    bulk(ids: string[], action: BulkAction, categoryId?: string, rows: TransactionBase[] = [], moveAllocations?: boolean) {
      // A change of category names a category, or Unallocated as income (SPEC 4.4); with the person's Yes, its allocations move too.
      const income = categoryId === UNALLOCATED_OPTION;
      const send = () => b.bulkTransactions({ ids, action, ...(categoryId ? bulkTarget(categoryId) : {}), ...(moveAllocations !== undefined && { moveAllocations }) });
      const message = (r: BulkResult) => withWords(bulkMessage(action, r, income), ...appliedWords(r.allocationMoves, MOVE_ALLOCATIONS_TEXT.movedMany), stayed(r));
      const stepOf = stepNamed((r: BulkResult) => {
        const only = action === 'delete' && r.deletedIds.length === 1 ? rows.find((t) => t.id === r.deletedIds[0]) : undefined;
        return only ? UNDO_TEXT.deleted(about(only)) : income ? UNDO_TEXT.bulkIncome(r.changed) : BULK_STEP[action](r.changed);
      });
      return action === 'clear' || action === 'unclear' ? ticking(rows, action === 'clear' ? 'cleared' : 'uncleared', send, message, stepOf) : run(send, message, undefined, stepOf);
    },
    /**
     * setCategory on every row the list's filter matches (SPEC 4.4), sent with the count and the fingerprint of the read the
     * person was shown. Any refusal (a changed list above all) shows the server's words and reads the list and its count again.
     */
    bulkMatching(filter: BulkFilter, shown: { count: number; fingerprint: string }, categoryId: string, moveAllocations?: boolean) {
      const income = categoryId === UNALLOCATED_OPTION;
      const body = { ...matchingBody(filter, shown, categoryId), ...(moveAllocations !== undefined && { moveAllocations }) };
      return run(() => b.bulkTransactions(body), (r) => withWords(bulkMessage('setCategory', r, income), ...appliedWords(r.allocationMoves, MOVE_ALLOCATIONS_TEXT.movedMany)),
        (text) => { toast(text); void invalidate(budgetId); }, stepNamed((r) => (income ? UNDO_TEXT.bulkIncome : UNDO_TEXT.bulkCategory)(r.changed)));
    },
    setCategory(t: TransactionBase, value: string, label: string, moveAllocations?: boolean) {
      void run(() => b.updateTransaction(t.id, { ...categoryBody(value), ...(moveAllocations !== undefined && { moveAllocations }) }),
        (r) => withWords(`${t.payeeName ?? 'It'} is now ${label}`, ...appliedWords(r.allocationMoves, MOVE_ALLOCATIONS_TEXT.movedOne)), undefined,
        stepNamed(() => (value === UNALLOCATED_OPTION ? UNDO_TEXT.markedIncome : UNDO_TEXT.gaveCategory)(about(t))));
    },
    /** Merge (SPEC 4.19): the typed row becomes the bank row's match. A refusal shows the server's words. */
    merge(list: TransactionBase[]) {
      const pair = mergePair(list);
      const typed = list.find((t) => t.id === pair.typedId);
      return run(() => b.mergeTransactions(pair), () => 'Merged. Approve it when it looks right.', undefined,
        stepNamed(() => UNDO_TEXT.merged(typed ? about(typed) : UNDO_TEXT.aTransaction)));
    },
    /** Unmatch (SPEC 4.19): the typed row as it was, the bank row back on its own. A refusal shows the server's words. */
    unmatch(t: TransactionBase) {
      return run(() => b.unmatchTransaction(t.id), () => 'Unmatched. The bank transaction is back on its own.', undefined,
        stepNamed(() => UNDO_TEXT.unmatched(about(t))));
    },
    run,
    /** Reads the budget's money again (balances, registers, the budget), as every write's refresh does. */
    refresh: () => invalidate(budgetId),
    /** Shows a message in the page's toast. */
    toast,
    /** Names a transaction for an undo step, as the page shows it. */
    about,
    /** An account's group by its id, from the page's accounts (undefined when not known). */
    groupOf: accountGroup,
    stepNamed,
    /** The account's budget's endpoints, for writes made from the register. */
    api: b,
  };
}
