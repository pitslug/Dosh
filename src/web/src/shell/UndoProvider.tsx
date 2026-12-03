import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import type { Id, Me } from '../api/types';
import { keys } from '../queries';
import { dropStep, NO_STEPS, pushStep, stepDone, type UndoDirection, type UndoPage, type UndoPair } from '../register/undo';

export interface PageHistory { budgetId: Id; pair: UndoPair; pending: number; running: boolean }
const EMPTY: PageHistory = { budgetId: '', pair: NO_STEPS, pending: 0, running: false };

/** What a write's answer says about its step: the server's id (null when it recorded none) and the words for it. */
export type StepOf<T> = (answer: T) => { id: Id | null; label: string } | null;

export interface UndoHistory {
  page(page: UndoPage): PageHistory;
  /**
   * Runs a write from a page: while it waits the page's buttons are disabled, and if its answer names a step, the step is
   * pushed in the order the request was sent. A refusal is thrown on to the caller as it came.
   */
  track<T>(page: UndoPage, work: () => Promise<T>, stepOf: StepOf<T>): Promise<T>;
  /** Marks the page's undo or redo as running; false if one already is. */
  begin(page: UndoPage): boolean;
  end(page: UndoPage): void;
  done(page: UndoPage, id: Id, direction: UndoDirection): void;
  /**
   * Whether the server accepted an undo of this step and no redo since: read at once, not from the next render, so a write
   * still finishing (its refresh) can tell that its own step was undone meanwhile and say nothing more.
   */
  wasUndone(id: Id): boolean;
  drop(page: UndoPage, id: Id): void;
  /** Every page of a budget forgets its steps: the budget is gone or out of sight. */
  dropBudget(budgetId: Id): void;
  /** Everything forgotten: signed out, or the person's own budgets changed. */
  clear(): void;
}

const UndoContext = createContext<UndoHistory | null>(null);

type Generation = { all: number; budget: Map<string, number> };
const generationOf = (g: Generation, budgetId: Id) => `${g.all}:${g.budget.get(budgetId) ?? 0}`;

/**
 * Holds every page's undo and redo stacks, in memory only: never in storage, a URL or the query cache. They last for the
 * tab and are lost on reload or sign-out.
 */
export function UndoProvider({ children }: { children: ReactNode }) {
  const [pages, setPages] = useState<Record<string, PageHistory>>({});
  const order = useRef(0);
  const running = useRef(new Set<string>());
  // Steps undone and not redone since, by id (the server's, unique); in memory with the rest.
  const undone = useRef(new Set<Id>());

  const update = useCallback((page: UndoPage, change: (h: PageHistory) => PageHistory) =>
    setPages((all) => ({ ...all, [page.key]: change(all[page.key] ?? { ...EMPTY, budgetId: page.budgetId }) })), []);

  // Raised each time history is forgotten, everywhere or for one budget: a write sent before that never pushes its step.
  const generation = useRef<Generation>({ all: 0, budget: new Map() });

  const track = useCallback(async <T,>(page: UndoPage, work: () => Promise<T>, stepOf: StepOf<T>): Promise<T> => {
    const sent = ++order.current;
    const sentIn = generationOf(generation.current, page.budgetId);
    update(page, (h) => ({ ...h, pending: h.pending + 1 }));
    try {
      const answer = await work();
      const step = stepOf(answer);
      if (step?.id && generationOf(generation.current, page.budgetId) === sentIn) {
        const id = step.id;
        update(page, (h) => ({ ...h, pair: pushStep(h.pair, { id, label: step.label, order: sent }) }));
      }
      return answer;
    } finally {
      update(page, (h) => ({ ...h, pending: h.pending - 1 }));
    }
  }, [update]);

  // Everything but `page` keeps its identity across renders, so an effect can depend on it.
  const forget = useCallback((which: (h: PageHistory) => boolean) =>
    setPages((all) => Object.fromEntries(Object.entries(all).map(([k, h]) => [k, which(h) ? { ...h, pair: NO_STEPS } : h]))), []);
  const actions = useMemo(() => ({
    track,
    begin: (page: UndoPage) => {
      if (running.current.has(page.key)) return false;
      running.current.add(page.key);
      update(page, (h) => ({ ...h, running: true }));
      return true;
    },
    end: (page: UndoPage) => {
      running.current.delete(page.key);
      update(page, (h) => ({ ...h, running: false }));
    },
    done: (page: UndoPage, id: Id, direction: UndoDirection) => {
      if (direction === 'undo') undone.current.add(id); else undone.current.delete(id);
      update(page, (h) => ({ ...h, pair: stepDone(h.pair, id, direction) }));
    },
    wasUndone: (id: Id) => undone.current.has(id),
    drop: (page: UndoPage, id: Id) => update(page, (h) => ({ ...h, pair: dropStep(h.pair, id) })),
    dropBudget: (budgetId: Id) => {
      const g = generation.current.budget;
      g.set(budgetId, (g.get(budgetId) ?? 0) + 1);
      forget((h) => h.budgetId === budgetId);
    },
    clear: () => {
      generation.current.all++;
      undone.current.clear();
      forget(() => true);
    },
  }), [track, update, forget]);

  // The one place sign-out is handled: every sign-out path clears the query cache, which removes the signed-in
  // person's query; a different person signing in replaces it. Either way nothing of the last person's history stays.
  const qc = useQueryClient();
  const clear = actions.clear;
  useEffect(() => {
    const personOf = (data: unknown) => (data as Me | undefined)?.id ?? null;
    let person = personOf(qc.getQueryData(keys.me));
    return qc.getQueryCache().subscribe((event) => {
      if (event.query.queryKey[0] !== keys.me[0]) return;
      const now = event.type === 'removed' ? null : personOf(event.query.state.data);
      if (person !== null && now !== person) clear();
      person = now;
    });
  }, [qc, clear]);
  const value = useMemo<UndoHistory>(() => ({ ...actions, page: (page) => pages[page.key] ?? EMPTY }), [actions, pages]);

  return <UndoContext.Provider value={value}>{children}</UndoContext.Provider>;
}

// eslint-disable-next-line react-refresh/only-export-components
export function useUndoHistory(): UndoHistory {
  const history = useContext(UndoContext);
  if (!history) throw new Error('useUndoHistory needs UndoProvider above it (the app root).');
  return history;
}
