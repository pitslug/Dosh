import { useCallback, useEffect, useRef, useState, type ButtonHTMLAttributes, type ReactNode } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, ApiError, errorText } from '../../api';
import type { BudgetMonth, Cents } from '../../api/types';
import { fundAnswerMessage, fundSources, untilPayMessage, type FundPick } from '../../budget/fundChoices';
import { findCategory, leaves, visibleGroups } from '../../budget/logic';
import type { WriteTarget } from '../../budget/target';
import { monthName } from '../../dates';
import { UNDO_TEXT } from '../../labels';
import { formatMoney } from '../../money';
import { keys, useInvalidateMoney } from '../../queries';
import { budgetUndoPage } from '../../register/undo';
import { useUndoHistory } from '../../shell/UndoProvider';
import { holdRepeat } from '../../ui/heldKeys';
import { useToast } from '../../ui/Toast';
import { FundBox } from './FundBox';

const targetKey = (t: WriteTarget | null) => (t ? `${t.budgetId}|${t.month}|${t.scale}|${t.mode}` : null);

/** What the server offers to fund now: the total still short, and what Unallocated covers of it. Null when nothing is offered. */
const offered = (kind: 'underfunded' | 'untilPay', data: BudgetMonth | undefined): { totalCents: Cents; fromUnallocatedCents: Cents } | null =>
  !data ? null : kind === 'untilPay' ? data.fund.untilPay : { totalCents: data.fund.underfundedCents, fromUnallocatedCents: data.fund.fromUnallocatedCents };

/**
 * What a note left by a run is about: the month, and which shown categories are short in it and by how much. Never the total, which
 * stays the same when one category's shortfall becomes another's. Hidden categories are left out of the cached month and of the page alike.
 */
const noteKey = (data: BudgetMonth) => [data.budgetId, data.month,
  ...leaves(visibleGroups(data.groups)).filter((c) => c.figures.underfundedCents > 0).map((c) => `${c.id}:${c.figures.underfundedCents}`)].join('|');

export interface FundPress {
  totalCents: Cents;
  /** What one button takes besides its words: which place it is in, and where the focus goes when its press takes it away. */
  button: (place: 'headline' | 'panel', goneTo: () => HTMLElement | null) => ButtonHTMLAttributes<HTMLButtonElement>;
  /** The open Fund box, drawn once by the page: it sits at the button that opened it. */
  box: ReactNode;
  /** What the last run left short: it stays on screen while still true, since a toast is gone before a list can be read. */
  note: string;
}

/**
 * One way to fund, held once by the budget page and handed to every button that does it: the headline's Fund it and Fund until
 * next pay (SPEC 4.6, 4.9), and the same two on the whole budget's panel (4.46). So a run on its way greys them all, and what it
 * left short is said once. A press funds at once when Unallocated covers it all and otherwise opens the Fund box at the button;
 * one write, one toast, one undo step. Every figure is the server's: nothing here is summed or capped.
 *
 * A press that funds everything takes its own button away with the focus on it. The focus then goes where its `goneTo` says, once the
 * figures on screen show nothing is left, and only when it was lost: never taken from elsewhere.
 */
export function useFundPress({ kind, data, target }: { kind: 'underfunded' | 'untilPay'; data: BudgetMonth | undefined; target: WriteTarget | null }): FundPress {
  const toast = useToast();
  const invalidate = useInvalidateMoney();
  const history = useUndoHistory();
  const qc = useQueryClient();
  const [busy, setBusy] = useState(false);
  const [note, setNote] = useState<{ about: string; text: string } | null>(null);
  const { totalCents, fromUnallocatedCents } = offered(kind, data) ?? { totalCents: 0, fromUnallocatedCents: 0 };
  const nothing = totalCents <= 0;

  // The open box and the button that opened it (focus goes back to it), only while the write target is the one it was opened on
  // and something is still to fund; otherwise it is gone for good, as the move box is.
  const [box, setBox] = useState<{ key: string | null; place: string; anchor: HTMLElement } | null>(null);
  const key = targetKey(target);
  const stale = box !== null && (box.key !== key || nothing);
  const openBox = box && !stale ? box : null;
  useEffect(() => { if (stale) setBox(null); }, [stale]);
  const closeBox = useCallback((keepFocus = false) => {
    if (!keepFocus) box?.anchor.focus();
    setBox(null);
  }, [box]);

  // Set when a run's refresh has landed showing nothing left; acted on once the figures on screen say so too.
  const [refocus, setRefocus] = useState(false);
  const gone = useRef<() => HTMLElement | null>(() => null);
  useEffect(() => {
    if (!refocus || !nothing) return;
    setRefocus(false);
    if (!document.activeElement || document.activeElement === document.body) gone.current()?.focus();
  }, [refocus, nothing]);

  function press(place: string, anchor: HTMLElement, goneTo: () => HTMLElement | null) {
    if (!target || busy) return;
    setRefocus(false);
    gone.current = goneTo;
    if (openBox) return closeBox();
    // Unallocated covers it all: funded at once. Otherwise the box asks.
    if (fromUnallocatedCents === totalCents) void fund({ belowZero: false });
    else setBox({ key, place, anchor });
  }

  async function fund({ belowZero, source }: FundPick) {
    if (!target) return;
    const { budgetId, month, scale, mode } = target;
    const forBudget = api.forBudget(budgetId);
    const nameIn = (m: BudgetMonth) => (id: string) => findCategory(m.groups, id)?.name ?? 'a category';
    setBusy(true);
    setNote(null);
    try {
      // One step for the whole call, named by the server's count of categories it funded and the source (SPEC 4.14).
      let message: string, undoStepId: string | null, leftShort = false;
      if (kind === 'underfunded') {
        const r = await history.track(budgetUndoPage(budgetId),
          () => (source ? forBudget.fundUnderfunded(month, undefined, scale, mode, belowZero, source.id) : forBudget.fundUnderfunded(month, undefined, scale, mode, belowZero)),
          (answer) => ({ id: answer.undoStepId, label: UNDO_TEXT.funded(answer.funded.length, monthName(month), source?.name) }));
        message = fundAnswerMessage(r, nameIn(r.month), source?.name);
        undoStepId = r.undoStepId;
        leftShort = r.leftShort.length > 0;
      } else {
        const r = await history.track(budgetUndoPage(budgetId),
          () => (source ? forBudget.fundUntilPay(month, mode, belowZero, source.id) : forBudget.fundUntilPay(month, mode, belowZero)),
          (answer) => ({ id: answer.undoStepId, label: UNDO_TEXT.fundedUntilPay(answer.funded.length, source?.name) }));
        message = untilPayMessage(r, nameIn(r.month), source?.name);
        undoStepId = r.undoStepId;
      }
      await invalidate(budgetId);
      // Judged on the refresh that has just landed in the cache (the screen draws it next), never on the write's answer: if an undo
      // or another change left something to fund, nothing waits to take the focus later.
      const landed = qc.getQueryData<BudgetMonth>(keys.budget(budgetId, month, scale, mode));
      setRefocus(!!landed && offered(kind, landed)?.totalCents === 0);
      // An undo of this very step, accepted while the refresh was on its way, has had its say: these words would follow it and
      // describe a funding that is no longer there.
      if (undoStepId && history.wasUndone(undoStepId)) return;
      toast(message);
      if (leftShort && landed) setNote({ about: noteKey(landed), text: message });
    } catch (e) {
      toast(errorText(e));
      // Until next pay, a refusal (no pay any more, another month, a clash) means the offer on screen is stale: read it again.
      if (kind === 'untilPay' && e instanceof ApiError && e.status === 409) await invalidate(budgetId);
    } finally {
      setBusy(false);
    }
  }

  return {
    totalCents,
    note: note && data && !nothing && note.about === noteKey(data) ? note.text : '',
    button: (place, goneTo) => ({
      type: 'button',
      // aria-disabled while a run is in flight, so the focus the box gives back stays on the button.
      'aria-disabled': busy || !target || undefined, 'aria-haspopup': 'dialog', 'aria-expanded': openBox?.place === place, onKeyDown: holdRepeat,
      // The second click of a double click would close the box the first opened (or fund again): ignored.
      onClick: (e) => { if (e.detail > 1) return; press(place, e.currentTarget, goneTo); },
    }),
    box: openBox && data && (
      <FundBox totalCents={totalCents} fromUnallocatedCents={fromUnallocatedCents} sources={fundSources(data)} anchor={openBox.anchor}
        heading={kind === 'untilPay' ? `Fund ${formatMoney(totalCents)} until next pay` : undefined}
        onClose={closeBox} onConfirm={(pick) => { closeBox(); void fund(pick); }} />
    ),
  };
}
