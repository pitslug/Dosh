import { createContext, useCallback, useContext, useEffect, useRef, useState } from 'react';
import { AppState } from 'react-native';
import { focusManager, QueryClient, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError, type Api } from '../../web/src/api/api';
import type { Account, Budget, BudgetMonth, Id, IsoMonth, Me } from '../../web/src/api/types';
import { toIso, toIsoMonth } from '../../web/src/dates';
import { refreshAfterWrite } from '../../web/src/refresh';
import { wasRefused } from './refused';

/**
 * Figures are held in memory only (docs/SPEC.md 4.41): nothing here is written to the phone. Every key of a budget's data
 * starts with that budget, so one refresh after a write reads them all again.
 */
export const keys = {
  budgets: ['budgets'] as const,
  all: (budgetId: Id) => ['b', budgetId] as const,
  month: (budgetId: Id, month: IsoMonth) => ['b', budgetId, 'month', month] as const,
  categoryTransactions: (budgetId: Id, categoryId: Id) => ['b', budgetId, 'categoryTransactions', categoryId] as const,
  accounts: (budgetId: Id) => ['b', budgetId, 'accounts'] as const,
  payees: (budgetId: Id) => ['b', budgetId, 'payees'] as const,
  allRows: (budgetId: Id) => ['b', budgetId, 'rows'] as const,
  rows: (budgetId: Id, list: RowsOf) => ['b', budgetId, 'rows', list] as const,
};

/** A list of transactions: one account's or every account's, what is searched for, only those waiting, and how many. */
export interface RowsOf { accountId?: Id; search?: string; attention?: true; limit: number }

export const makeClient = () => new QueryClient({
  defaultOptions: { queries: { staleTime: 30_000, networkMode: 'always', retry: (failures, e) => !(e instanceof ApiError) && failures < 1, retryDelay: 500 } },
});

const thisMonth = (): IsoMonth => toIsoMonth(new Date());

/**
 * The phone's own month, as the website goes by its browser's day. Looked at each minute, and on coming back to the app, which
 * also reads again what is on screen when it is old.
 */
export function useThisMonth(): IsoMonth {
  const [month, setMonth] = useState(thisMonth);
  useEffect(() => {
    const look = () => setMonth(thisMonth());
    const heard = AppState.addEventListener('change', (state) => { focusManager.setFocused(state === 'active'); look(); });
    const timer = setInterval(look, 60_000);
    return () => { heard.remove(); clearInterval(timer); };
  }, []);
  return month;
}

/**
 * The month the budget page is on (docs/SPEC.md 4.41): the phone's own until the person turns it, and the phone's own again when
 * the app is come back to on another day. Everything else in the app stays on the phone's own month.
 */
export function useTurnedMonth(own: IsoMonth): [IsoMonth, (to: IsoMonth) => void] {
  const [turned, setTurned] = useState<IsoMonth | null>(null);
  const left = useRef<string | null>(null); // the day the app was last put aside
  useEffect(() => {
    const heard = AppState.addEventListener('change', (state) => {
      const today = toIso(new Date());
      if (state !== 'active') { left.current = today; return; }
      if (left.current !== null && left.current !== today) setTurned(null);
    });
    return () => heard.remove();
  }, []);
  return [turned ?? own, useCallback((to) => setTurned(to === own ? null : to), [own])];
}

/** What Undo sends: the change's step or, for one that is no step (a snooze), whatever puts it back. A repeat of either changes nothing. */
export type Undo = { budgetId: Id } & ({ stepId: Id } | { ask: () => Promise<unknown> });
export interface Said { text: string; undo?: Undo }
export interface Signed {
  api: Api;
  me: Me;
  budget: Budget;
  /** Whether the person may change this budget (docs/SPEC.md 4.39): nothing that changes it is drawn otherwise. */
  mayEdit: boolean;
  /** The phone's own month. The budget page may be on another (`useTurnedMonth`). */
  month: IsoMonth;
  /** Whether there is a new version of the app to fetch, in the menu. */
  news: boolean;
  say: (said: Said) => void;
  /**
   * Takes the one place for a change on its way, or answers false while another holds it; `free` gives it back. It belongs to
   * the person, not to a sheet. While it is held (`saving`) no sheet that moves money opens, so none is left holding the same
   * change ready to send again when the first is done.
   */
  saving: boolean;
  hold: () => boolean;
  free: () => void;
  /** Sends an approval when those before it are done; `going` holds the rows on their way (`useOneAtATime`). */
  inTurn: (budgetId: Id, rows: Id[], ask: () => Promise<Done>) => void;
  /** Holds rows in `going` until `until` settles: a change sent from elsewhere, until its list has been read again. */
  keep: (rows: Id[], until: Promise<unknown>) => void;
  going: ReadonlySet<Id>;
}
export const SignedContext = createContext<Signed | null>(null);
export function useSigned(): Signed {
  const signed = useContext(SignedContext);
  if (!signed) throw new Error('no one is signed in here');
  return signed;
}

/** The budget in a month: the phone's own, unless another is named. */
export function useMonth(named?: IsoMonth) {
  const { api, budget, month: own } = useSigned(), month = named ?? own;
  return useQuery({ queryKey: keys.month(budget.id, month), queryFn: () => api.forBudget(budget.id).getBudget(month, 'month', 'now') });
}
export function useCategoryTransactions(categoryId: Id) {
  const { api, budget } = useSigned();
  return useQuery({ queryKey: keys.categoryTransactions(budget.id, categoryId), queryFn: () => api.forBudget(budget.id).categoryTransactions(categoryId, 50) });
}

/** The open accounts, in the order the person gave them. */
export function useAccounts() {
  const { api, budget } = useSigned();
  return useQuery({ queryKey: keys.accounts(budget.id), queryFn: () => api.forBudget(budget.id).listAccounts(), select: openOnes });
}
const openOnes = (all: Account[]) => all.filter((a) => !a.isClosed);

export function usePayees() {
  const { api, budget } = useSigned();
  return useQuery({ queryKey: keys.payees(budget.id), queryFn: () => api.forBudget(budget.id).searchPayees('') });
}

/**
 * A list of transactions. While a longer or a searched one is read, and when that read fails, the rows before it stay on screen:
 * what reads a list is keyed to its budget and account, so they are always the same list's.
 */
export function useRows(list: RowsOf) {
  const { api, budget } = useSigned();
  const read = useQuery({ queryKey: keys.rows(budget.id, list), queryFn: () => api.forBudget(budget.id).listAllTransactions(list) });
  return { data: useLast(read.data), isError: read.isError, error: read.error, refetch: read.refetch, settled: read.isSuccess };
}
/** The last value there was, kept while the next is read and when reading it fails. */
export function useLast<T>(value: T | undefined): T | undefined {
  const last = useRef(value);
  if (value !== undefined) last.current = value;
  return last.current;
}
/** How many transactions wait for the person, in the whole budget: each once, whatever it waits for. */
export const useWaitingCount = () => useRows({ attention: true, limit: 1 }).data?.totalCount ?? 0;

export const NO_ANSWER = 'No answer from your server. Check your budget before trying again.';
export const NO_ANSWER_ROWS = 'No answer from your server. Check the list before saving again.';
export const STILL_SAVING = 'Your last change is still being saved.';

/**
 * What a write answered: the month as it now stands, when it gives one, the words for it (null where the page it leaves open says
 * enough), and its undo step, or `undo` for a change that is no step.
 */
export interface Done { month?: BudgetMonth; words: string | null; stepId: Id | null; undo?: () => Promise<unknown> }
const saidOf = ({ words, stepId, undo }: Done, budgetId: Id): Said | null =>
  (words === null ? null : { text: words, undo: stepId ? { budgetId, stepId } : undo && { budgetId, ask: undo } });

/**
 * Sends a change of the budget on screen. One at a time for the person, whatever sheets come and go; the sheet it came from
 * closes only once the server has said yes, and only if it is still the one open (`send` answers true). With no answer the
 * change may still have been saved (docs/SPEC.md 4.41): the figures are read again and nothing is sent twice.
 */
export function useWrite(budgetId: Id, unanswered: string = NO_ANSWER) {
  const qc = useQueryClient();
  const { say, hold, free, keep } = useSigned();
  const here = useRef(true);
  useEffect(() => { here.current = true; return () => { here.current = false; }; }, []);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  /** `rows`: the transactions the change is to, which take no other press until their list has been read again. */
  async function send(ask: () => Promise<Done>, rows: Id[] = []): Promise<boolean> {
    if (!hold()) {
      if (!busy) setProblem(STILL_SAVING);
      return false;
    }
    setBusy(true);
    setProblem('');
    // The rows are marked from the moment the change is on its way: let go at once on a refusal, otherwise once read again.
    let release = () => undefined as void;
    keep(rows, new Promise<void>((done) => { release = done; }));
    try {
      const done = await ask();
      const { month } = done;
      void refreshAfterWrite(qc, budgetId, [keys.all(budgetId)], month && (() => qc.setQueryData(keys.month(budgetId, month.month), { ...month, undoStepId: null }))).catch(() => undefined).then(release);
      const said = saidOf(done, budgetId);
      if (said) say(said);
      if (here.current) setProblem(''); // a second press meanwhile may have been told to wait, on a sheet that stays open
      return here.current;
    } catch (e) {
      const refused = wasRefused(e);
      if (refused) release();
      else void refreshAfterWrite(qc, budgetId, [keys.all(budgetId)]).catch(() => undefined).then(release);
      const words = refused ? e.message : unanswered;
      if (here.current) setProblem(words); else say({ text: words });
      return false;
    } finally {
      free();
      if (here.current) setBusy(false);
    }
  }
  return { send, busy, problem };
}

/**
 * The one place for a change on its way, and the approvals waiting for it. Approving goes down a list faster than a server
 * answers, so those wait their turn instead of being turned away. All of it belongs to the signed-in person, never to a page: a
 * page may be left and opened again while its approvals are still being sent, and must find them still marked, or the same row
 * could be given a second category and then the first one again. Signing out (`drop`) drops what has not been sent.
 */
export function useOneAtATime(qc: QueryClient, say: (said: Said) => void) {
  const held = useRef(false), queue = useRef<{ budgetId: Id; ids: Id[]; ask: () => Promise<Done> }[]>([]), running = useRef(false);
  const marked = useRef(new Set<Id>()), gone = useRef(false);
  const [saving, setSaving] = useState(false);
  const [going, setGoing] = useState<ReadonlySet<Id>>(new Set());
  // The queue waits for the hold to be given back, or for the person to go.
  const freed = useRef<(() => void) | null>(null);
  const wake = useCallback(() => { const go = freed.current; freed.current = null; go?.(); }, []);
  useEffect(() => { gone.current = false; return () => { gone.current = true; wake(); }; }, [wake]);
  const show = useCallback(() => { setSaving(held.current || running.current); setGoing(new Set(marked.current)); }, []);
  const hold = useCallback(() => { if (held.current) return false; held.current = true; show(); return true; }, [show]);
  const free = useCallback(() => { held.current = false; show(); wake(); }, [show, wake]);
  // A row stays marked until the list has been read again, whichever way its change was sent, or it could be pressed while it
  // is still drawn as it was.
  const keep = useCallback((ids: Id[], until: Promise<unknown>) => {
    if (!ids.length) return void until.catch(() => undefined);
    for (const id of ids) marked.current.add(id);
    show();
    void until.catch(() => undefined).then(() => { for (const id of ids) marked.current.delete(id); show(); });
  }, [show]);
  const inTurn = useCallback((budgetId: Id, ids: Id[], ask: () => Promise<Done>) => {
    if (ids.some((id) => marked.current.has(id))) return; // pressed already
    for (const id of ids) marked.current.add(id);
    queue.current.push({ budgetId, ids, ask });
    if (running.current) return show();
    running.current = true;
    show();
    void (async () => {
      for (let next = queue.current.shift(); next; next = queue.current.shift()) {
        while (!gone.current && !hold()) await new Promise<void>((done) => { freed.current = done; });
        if (gone.current) return;
        const { budgetId: at, ids: rows, ask: sent } = next;
        let said: Said | null;
        try {
          said = saidOf(await sent(), at);
        } catch (e) {
          said = { text: wasRefused(e) ? e.message : NO_ANSWER_ROWS };
        }
        held.current = false;
        if (said) say(said);
        void refreshAfterWrite(qc, at, [keys.all(at)]).catch(() => undefined).then(() => { for (const id of rows) marked.current.delete(id); show(); });
      }
      running.current = false;
      show();
    })();
  }, [hold, qc, say, show]);
  const drop = useCallback(() => { gone.current = true; wake(); }, [wake]);
  return { saving, hold, free, going, inTurn, keep, drop };
}

/** Undoes one change, answering the words for it. A lost answer is asked again once: a repeat of an undo changes nothing (docs/SPEC.md 4.14). */
export async function undoStep(api: Api, qc: QueryClient, undo: Undo): Promise<string> {
  const ask = () => ('stepId' in undo ? api.forBudget(undo.budgetId).undoStep(undo.stepId) : undo.ask());
  let words = 'Undone';
  try {
    await ask().catch((e: unknown) => { if (wasRefused(e)) throw e; return ask(); });
  } catch (e) {
    words = wasRefused(e) ? e.message : NO_ANSWER;
  }
  void refreshAfterWrite(qc, undo.budgetId, [keys.all(undo.budgetId)]).catch(() => undefined);
  return words;
}
