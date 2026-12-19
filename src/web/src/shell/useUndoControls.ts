import { useEffect, useRef } from 'react';
import { api, ApiError, errorText, isUndoStepDead } from '../api';
import type { UndoResult } from '../api/types';
import { UNDO_TEXT } from '../labels';
import { useInvalidateMoney } from '../queries';
import { isMac, isTextEntry, nextStep, undoKeyOf, undoTitle, type UndoDirection, type UndoPage } from '../register/undo';
import { useToast } from '../ui/Toast';
import { useUndoHistory } from './UndoProvider';
import { useMayEdit } from '../budgets/access';

export interface UndoButtonState { can: boolean; title: string }
export interface UndoControls {
  undo: UndoButtonState; redo: UndoButtonState; go: (direction: UndoDirection) => void;
  /** False for someone who may not change the budget (SPEC 4.39): neither the buttons nor the keys are there. */
  offered: boolean;
}

/**
 * Undo and redo for one page (SPEC 4.14): the two buttons' state, and Ctrl+Z, Ctrl+Y and Ctrl+Shift+Z (Cmd on a Mac).
 * Each is disabled when its stack is empty, while an undo or redo is running, while a write from the page is waiting
 * for its answer, and while `blocked` says why (a row or an amount being edited). The keys also do nothing on a held
 * key, while a dialog is open, and while focus is in a text-entry control, where the browser's own text undo applies.
 *
 * After an undo or redo the step moves to the other stack, every money figure of the budget refreshes, `onDone` gets
 * the server's answer and the toast names the step. Focus is never moved. A refusal with one of the step-is-dead codes
 * drops the step; any other refusal keeps it; no answer at all refreshes and keeps it, since asking again is harmless.
 */
export function useUndoControls(forPage: UndoPage | null, blocked: string | null, onDone?: (r: UndoResult) => void): UndoControls {
  const history = useUndoHistory();
  const toast = useToast();
  const invalidate = useInvalidateMoney();
  const offered = useMayEdit();
  const page = offered ? forPage : null;
  const h = page ? history.page(page) : null;
  const busy = !h || h.running || h.pending > 0;
  const mac = isMac();

  const state = (direction: UndoDirection): UndoButtonState => {
    const step = h ? nextStep(h.pair, direction) : undefined;
    return { can: !!step && !busy && !blocked, title: undoTitle(direction, step, blocked, mac) };
  };
  const undo = state('undo'), redo = state('redo');

  async function go(direction: UndoDirection) {
    const step = h ? nextStep(h.pair, direction) : undefined;
    if (!page || !step || busy || blocked || !history.begin(page)) return;
    try {
      const b = api.forBudget(page.budgetId);
      const answer = await (direction === 'undo' ? b.undoStep(step.id) : b.redoStep(step.id));
      history.done(page, step.id, direction);
      await invalidate(page.budgetId);
      onDone?.(answer);
      toast(UNDO_TEXT.done(direction, step.label));
    } catch (e) {
      if (isUndoStepDead(e)) {
        history.drop(page, step.id);
        toast(errorText(e));
      } else if (e instanceof ApiError) {
        toast(e.message);
      } else {
        await invalidate(page.budgetId);
        toast(errorText(e));
      }
    } finally {
      history.end(page);
    }
  }

  const latest = useRef({ undo, redo, go });
  latest.current = { undo, redo, go };
  useEffect(() => {
    function onKey(e: KeyboardEvent) {
      const direction = undoKeyOf(e, mac);
      if (!direction || isTextEntry(e.target) || document.querySelector('.veil')) return;
      const s = latest.current;
      if (!s[direction].can) return;
      e.preventDefault();
      void s.go(direction);
    }
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [mac]);

  return { offered, undo, redo, go: (direction) => void go(direction) };
}
