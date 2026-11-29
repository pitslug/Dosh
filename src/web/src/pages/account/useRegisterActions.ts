import { api, ApiError } from '../../api';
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

/** Changes to transactions, each followed by a refresh of balances, register and budget. */
export function useRegisterActions() {
  const toast = useToast();
  const invalidate = useInvalidateMoney();

  const run = async <T>(work: () => Promise<T>, message: (r: T) => string) => {
    try {
      const r = await work();
      await invalidate();
      toast(message(r));
      return r;
    } catch (e) {
      toast(e instanceof ApiError ? e.message : 'Could not save that. Try again.');
      return undefined;
    }
  };

  return {
    /** The row's tick: approve and clear, or untick. Not without a category, never on a reconciled row. */
    toggle(t: Transaction) {
      const check = tickCheck(t);
      if (check === 'reconciled') return toast('Reconciled. Unlock it first to change it.');
      if (check === 'needsCategory') return toast('Choose a category first. It cannot be approved without one.');
      const state = t.state === 'uncleared' ? 'cleared' : 'uncleared';
      void run(() => api.updateTransaction(t.id, { state }), () =>
        state === 'cleared' ? (t.needsApproval ? 'Approved and cleared' : 'Marked cleared') : 'Marked not cleared');
    },
    approve(list: Transaction[]) {
      const ids = list.filter((t) => t.needsApproval).map((t) => t.id);
      if (!ids.length) return toast('Nothing here needs approving');
      void run(() => api.bulkTransactions({ ids, action: 'clear' }), (r) =>
        (r.changed === 1 ? 'Approved and cleared' : `Approved and cleared ${r.changed}`) +
        (r.skippedNoCategory ? `, ${r.skippedNoCategory} still need a category` : ''));
    },
    bulk(ids: string[], action: BulkAction, categoryId?: string) {
      return run(() => api.bulkTransactions({ ids, action, ...(categoryId ? { categoryId } : {}) }), (r) => bulkMessage(action, r));
    },
    setCategory(t: Transaction, value: string, label: string) {
      const body = value === UNALLOCATED_OPTION ? { isIncome: true, categoryId: null } : { categoryId: value };
      void run(() => api.updateTransaction(t.id, body), () => `${t.payeeName ?? 'It'} is now ${label}`);
    },
    run,
  };
}
