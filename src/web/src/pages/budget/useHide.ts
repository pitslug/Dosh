import { useCallback } from 'react';
import { api } from '../../api';
import type { HideGroupResult, HideResult, Id, IsoMonth, Mode, Scale } from '../../api/types';
import { monthName } from '../../dates';
import { UNDO_TEXT } from '../../labels';
import { useInvalidateHidden } from '../../queries';
import { budgetUndoPage } from '../../register/undo';
import { useUndoHistory } from '../../shell/UndoProvider';

/** Where a hide goes: the budget and month of the figures on screen (the Categories window: this month, the month scale, Now). */
export interface HideTarget { budgetId: Id; month: IsoMonth; scale: Scale; mode: Mode }

/**
 * The hide write (SPEC 4.6, "Hide"), shared by the budget page and the Categories window: one request that clears the
 * category out from the month on and hides it, tracked as one undo step on the budget page's history when it changed an
 * allocation. Its answer goes into the cache only through the money refresh with the categories (`useInvalidateHidden`),
 * so a read of the month begun before the hide never lands as current. Resolves to the answer and the refresh (`refreshed`,
 * which a caller awaits after saying what happened); a refusal throws, after starting a refresh so the question follows
 * the newest read.
 */
export function useHide() {
  const history = useUndoHistory();
  const invalidate = useInvalidateHidden();
  return useCallback(async (t: HideTarget, c: { id: Id; name: string }): Promise<{ answer: HideResult; refreshed: Promise<void> }> => {
    let answer: HideResult;
    try {
      answer = await history.track(budgetUndoPage(t.budgetId), () => api.forBudget(t.budgetId).hideCategory(t.month, c.id, t.scale, t.mode),
        (a) => ({ id: a.undoStepId, label: UNDO_TEXT.returnedOnHide(c.name, monthName(t.month)) }));
    } catch (e) {
      void invalidate(t.budgetId);
      throw e;
    }
    return { answer, refreshed: invalidate(t.budgetId, answer.month) };
  }, [history, invalidate]);
}

/**
 * Hiding a whole group (SPEC 4.6, "Hide a group"; the group panel): one request that clears every shown category of the group
 * out from the month on and hides them all, tracked as one undo step on the budget page's history when it changed an
 * allocation, its answer going in through the same money refresh as a hide. A refusal throws, after starting a refresh.
 */
export function useHideGroup() {
  const history = useUndoHistory();
  const invalidate = useInvalidateHidden();
  return useCallback(async (t: HideTarget, g: { id: Id; name: string }): Promise<{ answer: HideGroupResult; refreshed: Promise<void> }> => {
    let answer: HideGroupResult;
    try {
      answer = await history.track(budgetUndoPage(t.budgetId), () => api.forBudget(t.budgetId).hideCategoryGroup(t.month, g.id, t.scale, t.mode),
        (a) => ({ id: a.undoStepId, label: UNDO_TEXT.returnedOnHide(g.name, monthName(t.month)) }));
    } catch (e) {
      void invalidate(t.budgetId);
      throw e;
    }
    return { answer, refreshed: invalidate(t.budgetId, answer.month) };
  }, [history, invalidate]);
}