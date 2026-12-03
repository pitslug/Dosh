import { useEffect, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, ApiError, errorText } from '../../api';
import type { BudgetCategory, Id } from '../../api/types';
import type { WriteTarget } from '../../budget/target';
import { monthName } from '../../dates';
import { HIDE_TEXT, L, UNDO_TEXT } from '../../labels';
import { formatMoney } from '../../money';
import { keys, useInvalidateMoney } from '../../queries';
import { budgetUndoPage } from '../../register/undo';
import { useUndoHistory } from '../../shell/UndoProvider';
import { useToast } from '../../ui/Toast';

/**
 * The open move box: which category's figure opened it, and that control (focus goes back to it). The category itself
 * is read from the figures on screen each render, never held here, so its name, prefill and direction stay current.
 */
export interface MoveOpen { categoryId: Id; anchor: HTMLElement }

/** One side of a move as the box chose it: a category, or Unallocated (null). */
export interface MoveSide { id: Id | null; name: string }

export interface Mover {
  /** Where writes go: the month on screen, or null while another month loads (the figures are then not buttons). */
  target: WriteTarget | null;
  /** The open box, only while the write target is the one it was opened on. */
  open: MoveOpen | null;
  /** Whether money may be allocated to a category, judged from the budget as the server sent it, hidden rows included. */
  mayMove: (category: BudgetCategory) => boolean;
  /** Opens the box for a category; the same control again closes it. One box at a time. */
  toggle: (category: BudgetCategory, anchor: HTMLElement) => void;
  /** Closes the box; focus goes back to the figure unless `keepFocus` (a click elsewhere put it there). */
  close: (keepFocus?: boolean) => void;
  /** Sends the move; resolves to the words of a refusal, or null when it was saved and the box closed. */
  send: (from: MoveSide, to: MoveSide, amountCents: number) => Promise<string | null>;
  /** The same move with no box: nothing closes and nothing is said. Hide's Return and hide uses it. */
  moveOnly: (from: MoveSide, to: MoveSide, amountCents: number, expectReturnableCents?: number) => Promise<string | null>;
}

export const UNALLOCATED_SIDE: MoveSide = { id: null, name: L.unallocated };

const targetKey = (t: WriteTarget | null) => (t ? `${t.budgetId}|${t.month}|${t.scale}|${t.mode}` : null);

/**
 * Moves money between categories in the month on screen (SPEC 4.6, "Move"): one request, one undo step. Every figure
 * comes from the server; the month, scale and mode from the figures on screen, never the address. The box closes when
 * the write target changes (another budget, month, scale or mode).
 */
export function useMove(target: WriteTarget | null, mayMove: (category: BudgetCategory) => boolean): Mover {
  const [state, setState] = useState<(MoveOpen & { key: string | null }) | null>(null);
  const toast = useToast();
  const qc = useQueryClient();
  const invalidate = useInvalidateMoney();
  const history = useUndoHistory();
  const key = targetKey(target);
  const open = state && state.key === key ? state : null;

  // A box opened on another target is gone for good, so it never comes back with the month it was opened on.
  useEffect(() => { if (state && state.key !== key) setState(null); }, [state, key]);

  function close(keepFocus = false) {
    if (!keepFocus) open?.anchor.focus();
    setState(null);
  }

  function toggle(category: BudgetCategory, anchor: HTMLElement) {
    if (open?.anchor === anchor) return close();
    setState({ categoryId: category.id, anchor, key });
  }

  /**
   * The move itself, to the month on screen, tracked as one undo step; resolves to a refusal's words or null.
   * `expectReturnableCents` (Return and hide): the source's returnable figure as read; refused with `return_changed` when the
   * server's has changed, and the month is then read again so the question shows the new figure.
   */
  async function moveOnly(from: MoveSide, to: MoveSide, amountCents: number, expectReturnableCents?: number): Promise<string | null> {
    if (!target) return 'Wait for the month to load, then try again.';
    const { budgetId, month, scale, mode } = target;
    const money = formatMoney(amountCents);
    try {
      const updated = await history.track(budgetUndoPage(budgetId),
        () => api.forBudget(budgetId).moveMoney(month, { fromCategoryId: from.id, toCategoryId: to.id, amountCents, ...(expectReturnableCents === undefined ? {} : { expectReturnableCents }) }, scale, mode),
        (answer) => ({ id: answer.undoStepId, label: UNDO_TEXT.moved(money, from.name, to.name, monthName(month)) }));
      // As after an allocation: show the month as it now stands, its step id kept out of the cache.
      qc.setQueryData(keys.budget(updated.budgetId, updated.month, updated.scale, updated.mode), { ...updated, undoStepId: null });
      void invalidate(updated.budgetId);
      return null;
    } catch (e) {
      if (e instanceof ApiError && e.code === HIDE_TEXT.changedCode) void invalidate(budgetId);
      return errorText(e);
    }
  }

  async function send(from: MoveSide, to: MoveSide, amountCents: number): Promise<string | null> {
    const refused = await moveOnly(from, to, amountCents);
    if (refused) return refused;
    close();
    toast(`Moved ${formatMoney(amountCents)} from ${from.name} to ${to.name}`);
    return null;
  }

  return { target, open, mayMove, toggle, close, send, moveOnly };
}
