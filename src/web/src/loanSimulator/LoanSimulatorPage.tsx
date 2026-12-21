import { useCallback, useContext, useEffect, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { UNSAFE_NavigationContext, useLocation, useNavigate, type To } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../api';
import type { LoanScenario, SimulationInputs, SimulationResult } from '../api/types';
import { accountPath, loanSimulatorPath } from '../budgets/paths';
import { useBudgetId } from '../budgets/scope';
import { useCanEdit } from '../budgets/access';
import { today } from '../clock';
import { monthShortYear, shortDate, shortDateYear, toIso } from '../dates';
import { formatMoney } from '../money';
import { keys, refreshAfterWrite, useAccounts, useValuations, valuationsQuery } from '../queries';
import { focusHome } from '../shell/focusHome';
import { useToast } from '../ui/Toast';
import { useFocusTarget } from '../ui/useFocusTarget';
import { blankForm, bodyOf, formOf, moneyEntry, PROPERTY_GROWTH_MAX_BP, PROPERTY_GROWTH_MIN_BP, rateEntry, refreshed, refreshWords, type ListKind, type SimForm } from './form';
import { SimInputs } from './SimInputs';
import { SimResults } from './SimResults';
import { dateText, ignoredText, pctOne } from './words';

export const UNREADABLE_SCENARIO = 'This scenario could not be read. Start a new one.';
const NEW_NAME = 'New scenario';
/** How long after the last change a run is sent (SPEC 4.27). */
export const RUN_DELAY_MS = 300;

/** The scenario on screen. `form` is null for a saved one whose inputs no longer read. */
interface Current {
  id: string | null;
  name: string;
  accountId: string | null;
  revision: number | null;
  form: SimForm | null;
  /** What was last saved: the name, the boxes as text, and the body sent (for a rename). Null for one never saved. */
  saved: { name: string; form: string; body: SimulationInputs | null } | null;
}
type Next = { kind: 'open'; id: string } | { kind: 'loan'; accountId: string } | { kind: 'own' };
type Ask =
  | { kind: 'saveas' | 'rename'; name: string; err: string; then?: Next }
  | { kind: 'delete'; err: string }
  | { kind: 'leave'; then: Next; err: string }
  /** A move to another page of the app (a link, the budget menu), made only on Leave (`leaving`). */
  | { kind: 'away'; err: string };

const dirtyOf = (c: Current | null) => !!c?.form && (c.saved === null || c.saved.name !== c.name || c.saved.form !== JSON.stringify(c.form));

/**
 * The loan simulator (docs/SPEC.md 4.27; mockups/loan-simulator.html): a projection of a loan, minimum repayments alone
 * against the person's own strategy. It reads the budget's loans, writes only saved scenarios, and works out no figure: a
 * run is sent 300 ms after the last change, any run still on its way is cancelled, and only the answer to the inputs on
 * screen is drawn. Someone who may not change the budget may try any figure and open any scenario, with nothing to save and so
 * nothing asked on leaving (SPEC 4.39).
 */
export function LoanSimulatorPage() {
  const budgetId = useBudgetId();
  const qc = useQueryClient();
  const toast = useToast();
  const navigate = useNavigate();
  const location = useLocation();
  const { data: accounts } = useAccounts(budgetId);
  const { data: scenarios } = useQuery({ queryKey: keys.loanScenarios(budgetId), queryFn: () => api.forBudget(budgetId).listLoanScenarios() });
  const canEdit = useCanEdit();
  const mayEdit = canEdit === 'yes';
  const [cur, setCur] = useState<Current | null>(null);
  const [pickerOpen, setPickerOpen] = useState(true);
  const [ask, setAsk] = useState<Ask | null>(null);
  const [headError, setHeadError] = useState('');
  const [busy, setBusy] = useState(false);
  const pickerRef = useRef<HTMLButtonElement>(null);
  const focusTo = useFocusTarget();
  const anchorRef = useRef<HTMLDivElement>(null);
  const askRef = useRef<HTMLInputElement>(null);
  const askYesRef = useRef<HTMLButtonElement>(null);
  /** The control that opened the bar's question: the focus goes back to it when the question is put away unanswered. */
  const askOpener = useRef<HTMLElement | null>(null);
  /**
   * Raised whenever the scenario on screen is replaced (`show`). An answer that arrives later is applied only through a
   * functional update, and only while this is what it was when the request was sent, merging into the form as it is then.
   */
  const generation = useRef(0);
  /** Raised by every open or start: of several on their way, the last one chosen is the one shown. */
  const opening = useRef(0);
  /** Raised by every choice in Property's Value from: of several reads on their way, the last choice wins. */
  const choosingProperty = useRef(0);

  // The run: the answer stored with the body it answered, so only the answer to what is on screen is drawn.
  const [answer, setAnswer] = useState<{ key: string; body: SimulationInputs; result: SimulationResult } | null>(null);
  const [refusal, setRefusal] = useState<{ key: string; words: string } | null>(null);
  const built = useMemo(() => (cur?.form ? bodyOf(cur.form) : null), [cur?.form]);
  const key = built && 'body' in built ? JSON.stringify(built.body) : null;
  useEffect(() => {
    if (key === null) return;
    const ctl = new AbortController();
    const timer = window.setTimeout(() => {
      const body = JSON.parse(key) as SimulationInputs;
      api.forBudget(budgetId).runLoanSimulation(body, ctl.signal).then(
        (result) => { if (!ctl.signal.aborted) { setAnswer({ key, body, result }); setRefusal(null); } },
        (e: unknown) => { if (!ctl.signal.aborted) setRefusal({ key, words: errorText(e) }); },
      );
    }, RUN_DELAY_MS);
    return () => { window.clearTimeout(timer); ctl.abort(); };
  }, [key, budgetId]);
  const fresh = answer !== null && answer.key === key;
  const words = built && 'unreadable' in built ? built.unreadable : refusal && refusal.key === key ? refusal.words : '';

  const curRef = useRef(cur);
  curRef.current = cur;
  const dirty = mayEdit && dirtyOf(cur);
  // A page left with changes not saved asks the browser's own question; nothing is kept in the browser.
  useEffect(() => {
    if (!dirty) return;
    const onLeave = (e: BeforeUnloadEvent) => { e.preventDefault(); e.returnValue = ''; };
    window.addEventListener('beforeunload', onLeave);
    return () => window.removeEventListener('beforeunload', onLeave);
  }, [dirty]);
  // A move to another page of the app asks in the bar first. The router here is not a data router, so it has no blocker:
  // while there are changes not saved the router's own push is held, so a link runs all of its own handler (its state,
  // the budget menu closing) and only the move itself waits for Leave. A replace is the app correcting the address (sign
  // out, a budget gone), never a person leaving, and goes at once. Back and Forward are not asked about (TODO.md).
  const { navigator: routerNav } = useContext(UNSAFE_NavigationContext);
  const here = location.pathname + location.search;
  const hereRef = useRef(here);
  hereRef.current = here;
  /** The held move, made on Leave. */
  const leaving = useRef<(() => void) | null>(null);
  const holdingRef = useRef(false);
  holdingRef.current = busy || ask !== null;
  useEffect(() => {
    if (!dirty) return;
    const push = routerNav.push;
    const hold = (to: To, state?: unknown, opts?: Parameters<typeof push>[2]) => {
      const go = () => push.call(routerNav, to, state, opts);
      const path = typeof to === 'string' ? new URL(to, window.location.origin + hereRef.current) : to;
      if ((path.pathname ?? hereRef.current.split('?')[0]) + (path.search ?? '') === hereRef.current) { go(); return; }
      // Another question, or a save on its way: the move is held and nothing new is asked.
      if (holdingRef.current) return;
      leaving.current = go;
      holdingRef.current = true;
      openAsk({ kind: 'away', err: '' });
    };
    routerNav.push = hold;
    // Only this page patches the navigator, and it takes back only its own hold.
    return () => { if (routerNav.push === hold) routerNav.push = push; };
  }, [dirty, routerNav]);

  /** Makes the held move once: a second press while it is on its way finds nothing held. */
  const leave = () => { const go = leaving.current; leaving.current = null; go?.(); };

  const loanName = (id: string | null) => (id ? accounts?.find((a) => a.id === id)?.name ?? null : null);
  const show = useCallback((next: Current) => {
    generation.current++;
    // The run is keyed on the body, so a scenario with the same body as the one replaced sends no run: its answer stays.
    const b = next.form ? bodyOf(next.form) : null;
    const nextKey = b && 'body' in b ? JSON.stringify(b.body) : null;
    setCur(next); setAsk(null); setPickerOpen(false); setHeadError('');
    setAnswer((a) => (a && a.key === nextKey ? a : null));
    setRefusal((x) => (x && x.key === nextKey ? x : null));
    setTimeout(() => pickerRef.current?.focus());
  }, []);
  const opened = (s: LoanScenario): Current => {
    const form = s.inputs ? formOf(s.inputs) : null;
    return { id: s.id, name: s.name, accountId: s.accountId, revision: s.revision, form, saved: { name: s.name, form: JSON.stringify(form), body: s.inputs } };
  };

  /** Opens a saved scenario or starts a new one. Resolves false when it could not (said in a toast), or a later choice took over. */
  const perform = useCallback(async (next: Next): Promise<boolean> => {
    const b = api.forBudget(budgetId);
    const mine = ++opening.current;
    try {
      let shown: Current;
      if (next.kind === 'own') shown = { id: null, name: NEW_NAME, accountId: null, revision: null, form: blankForm(toIso(today())), saved: null };
      else if (next.kind === 'open') shown = opened(await b.getLoanScenario(next.id));
      else {
        const start = await b.startLoanSimulation(next.accountId);
        const name = accounts?.find((a) => a.id === next.accountId)?.name ?? NEW_NAME;
        shown = { id: null, name, accountId: next.accountId, revision: null, form: formOf(start.inputs), saved: null };
      }
      if (mine !== opening.current) return false;
      show(shown);
      return true;
    } catch (e) {
      if (mine === opening.current) toast(errorText(e));
      return false;
    }
  }, [budgetId, accounts, show, toast]);

  /** Opening another or starting a new one asks first while there are changes not saved. */
  const go = (next: Next) => {
    setPickerOpen(false);
    if (dirty) { openAsk({ kind: 'leave', then: next, err: '' }); return; }
    void perform(next);
  };

  // Simulate on a loan's page: started from that loan, and the loan taken out of the address so a reload starts afresh.
  const fromLoan = new URLSearchParams(location.search).get('loan');
  const took = useRef(false);
  useEffect(() => {
    if (!fromLoan || took.current || !accounts) return;
    took.current = true;
    navigate(loanSimulatorPath(budgetId), { replace: true });
    void perform({ kind: 'loan', accountId: fromLoan });
  }, [fromLoan, accounts, budgetId, navigate, perform]);

  // The picker closes on a click elsewhere.
  useEffect(() => {
    if (!pickerOpen || !cur) return;
    const away = (e: MouseEvent) => { if (!anchorRef.current?.contains(e.target as Node)) setPickerOpen(false); };
    document.addEventListener('mousedown', away);
    return () => document.removeEventListener('mousedown', away);
  }, [pickerOpen, cur]);

  // The bar's question takes the focus when it opens.
  const askKind = ask?.kind ?? null;
  useEffect(() => {
    if (askKind === 'saveas' || askKind === 'rename') askRef.current?.select();
    else if (askKind) askYesRef.current?.focus();
  }, [askKind]);

  const refreshList = () => refreshAfterWrite(qc, budgetId, [keys.loanScenarios(budgetId)]);
  const setForm = (change: (f: SimForm) => SimForm) => setCur((c) => (c?.form ? { ...c, form: change(c.form) } : c));
  const set = <K extends keyof SimForm>(k: K, v: SimForm[K]) => setForm((f) => ({ ...f, [k]: v }));
  const setList = (kind: ListKind, change: (list: SimForm[ListKind]) => SimForm[ListKind]) => setForm((f) => ({ ...f, [kind]: change(f[kind]) }));
  /** The body to save, or its words said where a refusal would be. */
  const bodyToSave = (form: SimForm, say: (w: string) => void): SimulationInputs | null => {
    const b = bodyOf(form);
    if ('unreadable' in b) { say(b.unreadable); return null; }
    return b.body;
  };

  /** Save over the scenario open. Resolves true once saved. */
  async function saveOver(c: Current, say: (w: string) => void): Promise<boolean> {
    if (!c.form || c.id === null || c.revision === null || busy) return false;
    const body = bodyToSave(c.form, say);
    if (!body) return false;
    const g = generation.current;
    setBusy(true);
    try {
      const v = await api.forBudget(budgetId).replaceLoanScenario(c.id, { name: c.name, inputs: body, revision: c.revision });
      // The write landed whatever is on screen now, so the picker's list follows it.
      void refreshList();
      if (g !== generation.current) return false;
      const form = JSON.stringify(c.form);
      // What was typed while the save was on its way stays on screen, as a change not saved.
      setCur((now) => (g === generation.current && now && now.id === v.id ? { ...now, revision: v.revision, name: v.name, saved: { name: v.name, form, body } } : now));
      toast(`${v.name} saved.`);
      return true;
    } catch (e) {
      say(errorText(e));
      return false;
    } finally {
      setBusy(false);
    }
  }

  async function answerAsk(yes: boolean) {
    const a = ask, c = cur;
    if (!a || !c) return;
    if (!yes) {
      putAway();
      return;
    }
    if (busy) return;
    const g = generation.current;
    const fail = (err: string) => setAsk((now) => (now ? { ...now, err } : now));
    if (a.kind === 'delete') {
      if (c.id === null) return;
      setBusy(true);
      try {
        await api.forBudget(budgetId).deleteLoanScenario(c.id);
      } catch (e) {
        fail(errorText(e));
        return;
      } finally {
        setBusy(false);
      }
      // The question is answered: it goes now, before the next scenario opens.
      setAsk(null);
      toast(`${c.name} deleted.`);
      await refreshList();
      const left = qc.getQueryData<{ id: string }[]>(keys.loanScenarios(budgetId)) ?? [];
      if (g !== generation.current) return;
      if (!(await perform(left[0] ? { kind: 'open', id: left[0].id } : { kind: 'own' })) && g === generation.current) {
        // Nothing to show in its place: the picker, never the deleted scenario.
        generation.current++;
        setCur(null);
        setPickerOpen(true);
        // The question's button has gone with it: the focus goes to the picker deliberately, once it is drawn open.
        focusTo(() => pickerRef.current);
      }
      return;
    }
    if (a.kind === 'leave') {
      if (c.id === null) { setAsk({ kind: 'saveas', name: c.name, err: '', then: a.then }); return; }
      if (await saveOver(c, fail)) void perform(a.then);
      return;
    }
    if (a.kind === 'away') { leave(); return; }
    const name = askRef.current?.value ?? a.name;
    if (a.kind === 'rename') {
      if (c.id === null || !c.saved?.body) {
        if (!name.trim()) return fail('Enter a name for the scenario.');
        setCur({ ...c, name: name.trim() });
        setAsk(null);
        toast('Renamed.');
        return;
      }
      setBusy(true);
      try {
        const v = await api.forBudget(budgetId).replaceLoanScenario(c.id, { name, inputs: c.saved.body, revision: c.revision ?? 0 });
        void refreshList();
        if (g !== generation.current) return;
        setCur((now) => (g === generation.current && now && now.id === v.id && now.saved ? { ...now, name: v.name, revision: v.revision, saved: { ...now.saved, name: v.name } } : now));
        setAsk(null);
        toast('Renamed.');
        pickerRef.current?.focus();
      } catch (e) {
        fail(errorText(e));
      } finally {
        setBusy(false);
      }
      return;
    }
    // Save as: a new scenario from what is on screen.
    if (!c.form) return;
    const body = bodyToSave(c.form, fail);
    if (!body) return;
    setBusy(true);
    try {
      const v = await api.forBudget(budgetId).createLoanScenario({ name, accountId: c.accountId, inputs: body });
      void refreshList();
      if (g !== generation.current) return;
      const form = JSON.stringify(c.form);
      // Saved as what was sent; anything typed while it was on its way stays on screen, as a change not saved.
      setCur((now) => (g === generation.current && now
        ? { ...now, id: v.id, name: v.name, accountId: v.accountId, revision: v.revision, saved: { name: v.name, form, body } } : now));
      setAsk(null);
      toast(`${v.name} saved.`);
      if (a.then) void perform(a.then);
      else pickerRef.current?.focus();
    } catch (e) {
      fail(errorText(e));
    } finally {
      setBusy(false);
    }
  }

  /** A tracking account's valuations as they are now: the one read of them, never an older copy from the cache. */
  const readValuations = (id: string) => qc.fetchQuery({ ...valuationsQuery(budgetId, id), staleTime: 0 });
  const accountName = (id: string) => accounts?.find((a) => a.id === id)?.name ?? 'the account';

  /**
   * Refresh (SPEC 4.27): from the loan the scenario started from, and in Advanced from its linked property (the value only).
   * The toast names both when there are both.
   */
  async function refresh() {
    const c0 = cur;
    if (!c0?.form) return;
    const loanId = c0.accountId, propId = c0.form.advanced && c0.form.propFrom ? c0.form.propFrom : null;
    if (!loanId && !propId) return;
    const name = [loanId ? loanName(loanId) ?? c0.name : null, propId ? accountName(propId) : null].filter(Boolean).join(' and ');
    const g = generation.current;
    try {
      const [start, history] = await Promise.all([
        loanId ? api.forBudget(budgetId).startLoanSimulation(loanId) : Promise.resolve(null),
        propId ? readValuations(propId) : Promise.resolve(null),
      ]);
      if (g !== generation.current) return;
      // The toast reads the form as it now stands; the update merges into the form as it stands when it applies. A
      // property chosen again meanwhile is not given the old one's value.
      const now = curRef.current?.form;
      if (!now) return;
      const value = (f: SimForm) => (history && f.propFrom === propId ? history.valueCents : null);
      setCur((c) => (g === generation.current && c?.form ? { ...c, form: refreshed(c.form, start, value(c.form)).form } : c));
      toast(refreshWords(refreshed(now, start, value(now)).changed, name));
    } catch (e) {
      if (g === generation.current) toast(errorText(e));
    }
  }

  /**
   * Property's Value from (SPEC 4.27). Typed in clears the account and leaves the figures. Choosing an account reads its
   * valuations; only once that read has answered is the account set, with its value and, when there is one the simulator
   * takes (-2,000 to 2,000), its growth a year. A read that fails leaves Value from as it was. Of several choices on their
   * way the last one wins, and nothing lands on a scenario opened since.
   */
  async function chooseProperty(id: string) {
    const mine = ++choosingProperty.current;
    if (!id) { set('propFrom', ''); return; }
    const g = generation.current, name = accountName(id);
    try {
      const h = await readValuations(id);
      if (mine !== choosingProperty.current || g !== generation.current) return;
      const growth = h.growthBp !== null && h.growthBp >= PROPERTY_GROWTH_MIN_BP && h.growthBp <= PROPERTY_GROWTH_MAX_BP ? h.growthBp : null;
      setCur((c) => (g === generation.current && c?.form
        ? { ...c, form: { ...c.form, propFrom: id, propValue: moneyEntry(h.valueCents), ...(growth !== null ? { propGrowth: rateEntry(growth) } : {}) } } : c));
      toast(`Value${growth !== null ? ' and growth' : ''} filled in from ${name}.`);
    } catch (e) {
      if (mine === choosingProperty.current && g === generation.current) toast(errorText(e));
    }
  }

  function addRedraw(date: string, cents: number) {
    setForm((f) => ({ ...f, wdAmt: '', redraws: [...f.redraws, { date, amount: moneyEntry(cents) }].sort((x, y) => x.date.localeCompare(y.date)) }));
    toast(`Redraw added: ${formatMoney(cents)} on ${dateText(date)}.`);
  }

  /** Opens a question in the bar, remembering the control that asked. */
  const openAsk = (a: Ask) => {
    askOpener.current = document.activeElement instanceof HTMLElement && document.activeElement !== document.body ? document.activeElement : null;
    setAsk(a);
  };
  /**
   * Puts the bar's question away unanswered: the focus goes back to what asked, or when that has gone to the picker; for a
   * move away whose link has gone (the budget menu closes behind it), to where a closed dialog's focus goes (`focusHome`:
   * the budget menu's button here), then the picker.
   */
  function putAway() {
    const kind = ask?.kind;
    setAsk(null);
    const back = askOpener.current;
    setTimeout(() => {
      if (back?.isConnected && !(back as HTMLButtonElement).disabled) { back.focus(); return; }
      if (kind === 'away') {
        focusHome();
        if (document.activeElement && document.activeElement !== document.body) return;
      }
      pickerRef.current?.focus();
    });
  }

  const onAskKey = (e: KeyboardEvent) => {
    if (e.key === 'Escape') { e.preventDefault(); void answerAsk(false); return; }
    if (e.key === 'Enter' && !e.repeat && (e.target === askRef.current || e.target === askYesRef.current)) { e.preventDefault(); void answerAsk(true); }
  };

  const loans = (accounts ?? []).filter((a) => a.group === 'loan' && !a.isClosed);
  const propertyAccounts = (accounts ?? []).filter((a) => a.group === 'tracking' && a.trackingKind === 'property' && !a.isClosed);
  const propFrom = cur?.form?.propFrom || null;
  const { data: propHistory } = useValuations(budgetId, propFrom);
  /** "Latest valuation of Home, 30 Sep 2026. It has grown 3.0% a year on average since May 2018.": the server's figures. */
  const propNote = !propFrom || !propHistory?.latestDate ? ''
    : `Latest valuation of ${accountName(propFrom)}, ${shortDateYear(propHistory.latestDate)}.`
      + (propHistory.growthBp !== null && propHistory.growthSince ? ` It has grown ${pctOne(propHistory.growthBp)} a year on average since ${monthShortYear(propHistory.growthSince)}.` : '');
  const from = cur ? loanName(cur.accountId) : null;
  const isNew = cur?.id === null;
  // The frame keeps this page through a reduction of access (`BudgetFrame`), for its figures: its question and refusal go here.
  useEffect(() => { if (canEdit === 'no') { setAsk(null); setHeadError(''); } }, [canEdit]);

  return (
    <div className="col sim">
      <header className="simhead">
        <div className="titlerow"><div><h1>Loan simulator</h1><small>A projection. Your loans are not changed.</small></div></div>
        <div className="scenrow">
          <div className="anchor" ref={anchorRef}>
            <button type="button" ref={pickerRef} className="btn ghost picker" aria-haspopup="true" aria-expanded={pickerOpen} aria-controls="sc-menu"
              onClick={() => setPickerOpen((o) => !o)}
              onKeyDown={(e) => { if (e.key === 'Escape' && pickerOpen && cur) { e.preventDefault(); setPickerOpen(false); } }}>
              <span>Scenario</span><b>{cur ? cur.name : 'Choose one'}</b><i aria-hidden="true">▾</i>
            </button>
            {pickerOpen && (
              <div className="simmenu" id="sc-menu" onKeyDown={(e) => { if (e.key === 'Escape' && cur) { e.preventDefault(); setPickerOpen(false); pickerRef.current?.focus(); } }}>
                <h3 id="sc-saved">Saved scenarios</h3>
                <div role="group" aria-labelledby="sc-saved">
                  {scenarios?.length ? scenarios.map((s) => (
                    <button type="button" key={s.id} aria-current={cur?.id === s.id ? 'true' : undefined} onClick={() => go({ kind: 'open', id: s.id })}>
                      {s.name}<small>{s.accountName ? `From ${s.accountName}` : 'Your own figures'} · saved {shortDate(new Date(s.updatedAt))}</small>
                    </button>
                  )) : <p className="empty" style={{ padding: '4px 8px' }}>{scenarios ? 'None saved yet.' : ''}</p>}
                </div>
                <h3 id="sc-new">New</h3>
                <div role="group" aria-labelledby="sc-new">
                  {loans.map((a) => (
                    <button type="button" key={a.id} onClick={() => go({ kind: 'loan', accountId: a.id })}>From {a.name}{a.owingTodayCents !== null && <small>Owing today {formatMoney(a.owingTodayCents)}</small>}</button>
                  ))}
                  <button type="button" onClick={() => go({ kind: 'own' })}>From your own figures</button>
                </div>
              </div>
            )}
          </div>
          {cur && <>
            {dirty && <span className="dirty">Not saved</span>}
            {from && <span className="from">Started from {from}</span>}
            <span className="acts">
              {cur.form && (from || (cur.form.advanced && cur.form.propFrom)) && <button type="button" className="btn ghost" onClick={() => void refresh()}>Refresh</button>}
              {mayEdit && <><button type="button" className="btn" disabled={!cur.form || (!isNew && !dirty)}
                onClick={() => {
                  setHeadError('');
                  if (isNew) openAsk({ kind: 'saveas', name: cur.name, err: '' });
                  else void saveOver(cur, setHeadError);
                }}>Save</button>
              <button type="button" className="btn ghost" disabled={!cur.form}
                onClick={() => openAsk({ kind: 'saveas', name: isNew ? cur.name : `${cur.name} copy`, err: '' })}>Save as</button>
              <button type="button" className="btn ghost" disabled={!isNew && !cur.saved?.body} onClick={() => openAsk({ kind: 'rename', name: cur.name, err: '' })}>Rename</button>
              <button type="button" className="btn ghost" disabled={isNew} title={isNew ? 'This scenario is not saved yet' : undefined}
                onClick={() => openAsk({ kind: 'delete', err: '' })}>Delete</button></>}
            </span>
          </>}
        </div>
        {headError && <div className="failbox" role="alert">{headError}</div>}
      </header>

      {ask && cur && mayEdit && <AskBar ask={ask} name={cur.name} inputRef={askRef} yesRef={askYesRef} onKey={onAskKey} onAnswer={(yes) => void answerAsk(yes)}
        onAnswerLeave={(choice) => {
          if (choice === 'cancel') putAway();
          else if (choice === 'discard' && ask.kind === 'leave') void perform(ask.then);
          else if (choice === 'discard' && ask.kind === 'away') leave();
          else void answerAsk(true);
        }} />}

      {cur && !cur.form && <p className="pane startnote" role="alert">{UNREADABLE_SCENARIO}</p>}
      {cur?.form && (
        <div className="simbody">
          <SimInputs form={cur.form} set={set} setList={setList} loanName={from} answer={fresh ? answer.result : null}
            repaymentCents={fresh ? answer.body.repaymentCents : null}
            property={{ accounts: propertyAccounts, choose: (id) => void chooseProperty(id), note: propNote, link: propFrom ? accountPath(budgetId, propFrom) : null }} />
          <section className={'results' + (answer && (!fresh || words) ? ' stale' : '')} aria-label="Results" aria-live="off">
            {words && <div className="failbox" role="alert">{words}</div>}
            {fresh && answer.result.ignored.length > 0 && <p className="note">{ignoredText(answer.result.ignored)}</p>}
            {answer ? <SimResults shown={answer} current={fresh && !words} form={cur.form} set={set} onAddRedraw={addRedraw} />
              : !words && <p className="pane startnote">Fill in the loan to see where it goes.</p>}
          </section>
        </div>
      )}
    </div>
  );
}

/** Rename, Save as, Delete and the unsaved-changes question, in the bar above the inputs. Enter answers yes, Escape no. */
function AskBar({ ask, name, inputRef, yesRef, onKey, onAnswer, onAnswerLeave }: {
  ask: Ask; name: string; inputRef: React.RefObject<HTMLInputElement>; yesRef: React.RefObject<HTMLButtonElement>;
  onKey: (e: KeyboardEvent) => void; onAnswer: (yes: boolean) => void; onAnswerLeave: (choice: 'save' | 'discard' | 'cancel') => void;
}) {
  const err = ask.err ? <p className="barerr" role="alert">{ask.err}</p> : null;
  if (ask.kind === 'delete') {
    return (
      <div className="selbar" role="alertdialog" aria-labelledby="ask-q" onKeyDown={onKey}>
        <b id="ask-q">Delete the scenario {name}?</b>
        <button type="button" className="btn" ref={yesRef} onClick={() => onAnswer(true)}>Yes, delete</button>
        <button type="button" className="btn ghost" onClick={() => onAnswer(false)}>Keep</button>{err}
      </div>
    );
  }
  if (ask.kind === 'away') {
    // Stay takes the focus: Enter or a slip of the hand keeps what was typed. A key still held from the link that asked
    // (its repeat) answers nothing.
    const heldKey = (e: KeyboardEvent) => { if (e.repeat && (e.key === 'Enter' || e.key === ' ')) e.preventDefault(); };
    return (
      <div className="selbar" role="alertdialog" aria-labelledby="ask-q" onKeyDown={(e) => { if (e.key === 'Escape') { e.preventDefault(); onAnswerLeave('cancel'); } }}>
        <b id="ask-q">{name} has changes not saved. Leave this page?</b>
        <button type="button" className="btn ghost" onKeyDown={heldKey} onClick={() => onAnswerLeave('discard')}>Leave</button>
        <button type="button" className="btn" ref={yesRef} onKeyDown={heldKey} onClick={() => onAnswerLeave('cancel')}>Stay</button>{err}
      </div>
    );
  }
  if (ask.kind === 'leave') {
    return (
      <div className="selbar" role="alertdialog" aria-labelledby="ask-q" onKeyDown={(e) => { if (e.key === 'Escape') { e.preventDefault(); onAnswerLeave('cancel'); } }}>
        <b id="ask-q">{name} has changes not saved.</b>
        <button type="button" className="btn" ref={yesRef} onClick={() => onAnswerLeave('save')}>Save</button>
        <button type="button" className="btn ghost" onClick={() => onAnswerLeave('discard')}>Don’t save</button>
        <button type="button" className="btn ghost" onClick={() => onAnswerLeave('cancel')}>Cancel</button>{err}
      </div>
    );
  }
  const [title, yes] = ask.kind === 'rename' ? ['Rename the scenario', 'Rename'] : ['Save as a new scenario', 'Save'];
  return (
    <div className="selbar" role="group" aria-labelledby="ask-q" onKeyDown={onKey}>
      <b id="ask-q">{title}</b>
      <label htmlFor="ask-name">Name</label>
      <input id="ask-name" ref={inputRef} maxLength={80} defaultValue={ask.name} />
      <button type="button" className="btn" onClick={() => onAnswer(true)}>{yes}</button>
      <button type="button" className="btn ghost" onClick={() => onAnswer(false)}>Cancel</button>{err}
    </div>
  );
}
