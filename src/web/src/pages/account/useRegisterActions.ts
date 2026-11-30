import { api, errorText } from '../../api';
import type { Id } from '../../api/types';
import type { BulkAction, BulkResult, Transaction } from '../../api/types';
import { tickCheck } from '../../register/logic';
import { useInvalidateMoney } from '../../queries';
import { useToast } from '../../ui/Toast';

export const UNALLOCATED_OPTION = '__unallocated__';

function bulkMessage(action: BulkAction, r: BulkResult): string {
  const verb = { clear: 'marked cleared', unclear: 'marked not cleared', setCategory: 'given the category', delete: 'deleted' }[action];
  return `${r.changed} ${verb}` +
    (r.skippedReconciled ? `, ${r.skippedReconciled} reconciled left alone` : '') +
    (r.skippedNoCategory ? `, ${r.skippedNoCategory} still need a category` : '');
}

/**
 * Changes to transactions, each followed by a refresh of balances, register and budget. `budgetId` is the budget of
 * the account on screen (its `budgetId`, from the server): every write and refresh goes there (SPEC 4.10).
 */
export function useRegisterActions(budgetId: Id) {
  const toast = useToast();
  const invalidate = useInvalidateMoney();
  const b = api.forBudget(budgetId);

  /** Runs a write. A refusal is shown in its own words: in the toast, or through `onRefused` where the form shows it. */
  const run = async <T>(work: () => Promise<T>, message: (r: T) => string, onRefused?: (text: string) => void) => {
    try {
      const r = await work();
      await invalidate(budgetId);
      toast(message(r));
      return r;
    } catch (e) {
      (onRefused ?? toast)(errorText(e));
      return undefined;
    }
  };

  return {
    /**
     * The row's tick: approve and clear, or untick. A reconciled row needs an
     * unlock first. The approve-needs-a-category rule is the server's: the
     * request is sent and its refusal shown in its own words.
     */
    toggle(t: Transaction) {
      if (tickCheck(t) === 'reconciled') return toast('Reconciled. Edit it to unlock it first.');
      const state = t.state === 'uncleared' ? 'cleared' : 'uncleared';
      void run(() => b.updateTransaction(t.id, { state }), () =>
        state === 'cleared' ? (t.needsApproval ? 'Approved and cleared' : 'Marked cleared') : 'Marked not cleared');
    },
    approve(list: Transaction[]) {
      const ids = list.filter((t) => t.needsApproval).map((t) => t.id);
      if (!ids.length) return toast('Nothing here needs approving');
      void run(() => b.bulkTransactions({ ids, action: 'clear' }), (r) =>
        (r.changed === 1 ? 'Approved and cleared' : `Approved and cleared ${r.changed}`) +
        (r.skippedNoCategory ? `, ${r.skippedNoCategory} still need a category` : ''));
    },
    bulk(ids: string[], action: BulkAction, categoryId?: string) {
      return run(() => b.bulkTransactions({ ids, action, ...(categoryId ? { categoryId } : {}) }), (r) => bulkMessage(action, r));
    },
    setCategory(t: Transaction, value: string, label: string) {
      const body = value === UNALLOCATED_OPTION ? { isIncome: true, categoryId: null } : { categoryId: value };
      void run(() => b.updateTransaction(t.id, body), () => `${t.payeeName ?? 'It'} is now ${label}`);
    },
    run,
    /** The account's budget's endpoints, for writes made from the register. */
    api: b,
  };
}
