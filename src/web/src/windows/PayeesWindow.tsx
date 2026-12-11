import { useEffect, useMemo, useRef, useState, type KeyboardEvent, type MouseEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../api';
import type { Account, Budget, CategoryChoice, PayeeDetail, PayeeOtherName, PayeeRuleKind, PayeeRuleView } from '../api/types';
import { L } from '../labels';
import { keys, useAccounts, useInvalidatePayees } from '../queries';
import { useToast } from '../ui/Toast';
import { useSaveOnBlur, WAITING_TEXT } from './useSaveOnBlur';
import { withWords } from '../pages/account/useRegisterActions';

const byName = (a: { name: string }, b: { name: string }) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base' });
const txWords = (n: number) => (n === 1 ? '1 transaction' : `${n} transactions`);
/** How a payee rule reads (SPEC 4.12, "Payee rules", "Web"): "Equals …" or "Contains …". */
const KIND_WORDS: Record<PayeeRuleKind, string> = { equals: 'Equals', contains: 'Contains' };
const ruleWords = (r: PayeeRuleView) => `${KIND_WORDS[r.kind]} ${r.text}`;
const waitingRowsWords = (n: number) => (n === 1 ? '1 waiting row' : `${n} waiting rows`);
/**
 * What uses a payee, from the server's figures: its transactions, else the payments it is set to be (SPEC 4.24), else its rules
 * (either keeps a payee from being unused), else split lines alone. Only for a payee the server says is used (`unused` false).
 */
const usedWords = (p: PayeeDetail, accounts: Account[] | undefined) =>
  p.transactionCount > 0 ? `Used by ${txWords(p.transactionCount)}`
    : p.paymentAccountId ? `Used for payments${toAccount(p.paymentAccountId, accounts)}`
    : p.rules.length > 0 ? 'Used by its rules' : 'Used only by split lines';

const nameOf = (id: string, accounts: Account[] | undefined) => accounts?.find((a) => a.id === id)?.name;
const toAccount = (id: string, accounts: Account[] | undefined) => { const name = nameOf(id, accounts); return name ? ` to ${name}` : ''; };

/** Display filtering only: the shown name or any other name contains the text, ignoring case. */
function payeeMatches(p: PayeeDetail, text: string): boolean {
  const q = text.trim().toLowerCase();
  return !q || p.name.toLowerCase().includes(q) || p.otherNames.some((n) => n.name.toLowerCase().includes(q));
}

/** The words for each category choice (SPEC 4.12, "The payee's category"; mockups/assets/windows.js). */
const CHOICE_WORDS: Record<CategoryChoice, string> = { mostUsed: 'Most used', lastUsed: 'Last used' };

/**
 * The Payees window (SPEC 4.12; mockups/assets/windows.js): a search and the list of this budget's payees on the left, the
 * chosen payee on the right. Anyone who can see the budget may use it. The list is read for the budget on screen and
 * every write goes to `budget.id`, the server's own entry for it; each refusal shows the server's words.
 */
export function PayeesWindow({ budget }: { budget: Budget }) {
  const budgetId = budget.id;
  const list = useQuery({ queryKey: keys.payeeList(budgetId), queryFn: () => api.forBudget(budgetId).listAllPayees() });
  const accounts = useAccounts(budgetId).data;
  const [text, setText] = useState('');
  const [sel, setSel] = useState<string | null>(null);
  // The last refusal for the chosen payee, kept here so it stays on screen if the refreshed list shows the payee gone.
  // A refused rename also keeps what was typed, so the payee's panel can come back with it.
  const [refused, setRefused] = useState<{ payeeId: string; text: string; draft?: string } | null>(null);
  const panelRef = useRef<HTMLElement>(null);
  const focusTitle = useRef(false);

  const payees = useMemo(() => [...(list.data ?? [])].sort(byName), [list.data]);
  const shown = payees.filter((p) => payeeMatches(p, text));
  const selected = payees.find((p) => p.id === sel);

  function pick(id: string, byKeyboard: boolean) {
    setSel(id);
    // A kept refusal stays until its payee's panel shows it (`onConsumed`).
    focusTitle.current = byKeyboard;
    panelRef.current?.scrollTo?.({ top: 0 });
  }
  useEffect(() => {
    if (!focusTitle.current) return;
    focusTitle.current = false;
    document.getElementById('py-title')?.focus();
  }, [sel]);

  function arrows(e: KeyboardEvent<HTMLButtonElement>) {
    if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return;
    e.preventDefault();
    const li = e.currentTarget.closest('li');
    const next = e.key === 'ArrowDown' ? li?.nextElementSibling : li?.previousElementSibling;
    next?.querySelector<HTMLButtonElement>('button')?.focus();
  }

  return (
    <>
      <div className="pyside">
        <div className="field sm pyfilter">
          <label htmlFor="py-filter">Search payees</label>
          <input id="py-filter" type="search" placeholder="Name or other name" autoComplete="off" value={text} onChange={(e) => setText(e.target.value)} />
        </div>
        <div style={{ overflow: 'auto', minHeight: 0 }} id="py-listwrap">
          {list.error && <p className="err" role="alert">{errorText(list.error)}</p>}
          {list.isPending && !list.error && <p className="emptynote" aria-busy="true">Loading</p>}
          {list.data && payees.length === 0 && <p className="emptynote">No payees yet. They are added as transactions are entered or imported.</p>}
          {payees.length > 0 && (
            <ul className="pylist" aria-label={L.payees}>
              {shown.map((p) => {
                return (
                  <li key={p.id}>
                    <button type="button" id={`py-${p.id}`} aria-current={p.id === sel ? 'true' : undefined}
                      aria-labelledby={`py-${p.id}-n`} aria-describedby={`${refused?.payeeId === p.id && p.id !== sel ? `py-${p.id}-r ` : ''}py-${p.id}-d${p.otherNames.length ? ` py-${p.id}-o` : ''}`}
                      onKeyDown={arrows} onClick={(e: MouseEvent) => pick(p.id, e.detail === 0)}>
                      <b id={`py-${p.id}-n`}>{p.name}</b>
                      {/* A refusal that arrived after the person moved on to another payee: marked here, shown in full when chosen. */}
                      {refused?.payeeId === p.id && p.id !== sel && <small className="neg" id={`py-${p.id}-r`}>{refused.text}</small>}
                      <small id={`py-${p.id}-d`}>{p.transactionCount ? txWords(p.transactionCount) : p.unused ? 'Not used' : usedWords(p, accounts)}</small>
                      {p.otherNames.length > 0 && <small id={`py-${p.id}-o`}>Also {p.otherNames.map((n) => n.name).join(', ')}</small>}
                    </button>
                  </li>
                );
              })}
            </ul>
          )}
          {payees.length > 0 && shown.length === 0 && <p className="emptynote">No payee matches that search.</p>}
        </div>
        {list.data && <DeleteUnused budget={budget} payees={list.data} onDeleted={() => { if (selected?.unused) setSel(null); }} />}
      </div>
      <section className="pydetail" id="py-panel" ref={panelRef} aria-label="Chosen payee">
        {selected
          ? <PayeePanel key={selected.id} budget={budget} p={selected} payees={payees} accounts={accounts}
              initial={refused?.payeeId === selected.id ? refused : null}
              onGone={(next) => { if (next) focusTitle.current = true; setSel(next); if (!next) document.getElementById('py-filter')?.focus(); }}
              onConsumed={() => setRefused(null)}
              onRefused={(t, draft) => {
                // A refusal arriving after the person moved on to another payee does not take the selection back: the
                // payee is marked in the list and shows it, with the name that was typed, when chosen again.
                const id = selected.id;
                setRefused((cur) => (t ? { payeeId: id, text: t, draft } : cur?.payeeId === id ? null : cur));
              }} />
          : <>
            {refused && refused.payeeId === sel && <p className="err" role="alert">{refused.text}</p>}
            <p className="note">Choose a payee to rename it, merge it, choose how it picks its category or remove a name it answers to.</p>
          </>}
      </section>
    </>
  );
}

const payeeWords = (n: number) => (n === 1 ? '1 payee' : `${n} payees`);

/**
 * Delete unused (SPEC 4.12): deletes every payee the server marks `unused` in one request, after one question in the
 * window. The count is the server's flag counted over the whole list. Escape closes the question first; a held Enter or
 * the second click of a double-click on Delete sends nothing. A refusal shows the server's words.
 */
function DeleteUnused({ budget, payees, onDeleted }: { budget: Budget; payees: PayeeDetail[]; onDeleted: () => void }) {
  const toast = useToast();
  const refresh = useInvalidatePayees();
  const qc = useQueryClient();
  const [asking, setAsking] = useState(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  // Set as the request starts, so a second press before React re-renders sends nothing.
  const inFlight = useRef(false);
  const opener = useRef<HTMLButtonElement>(null);
  const yes = useRef<HTMLButtonElement>(null);
  const count = payees.filter((p) => p.unused).length;

  // Set when the question closes without deleting, so the focus goes back to the button that asked once it is drawn again.
  const backToOpener = useRef(false);
  useEffect(() => {
    if (asking) yes.current?.focus();
    else if (backToOpener.current) { backToOpener.current = false; opener.current?.focus(); }
  }, [asking]);

  function close() {
    backToOpener.current = true;
    setAsking(false);
  }
  function questionKeys(e: KeyboardEvent<HTMLDivElement>) {
    if (e.key === 'Escape') { e.preventDefault(); if (!busy) close(); }
    else if (e.key === 'Enter' && e.repeat) e.preventDefault();
  }
  async function send(e: MouseEvent) {
    if (e.detail > 1 || inFlight.current) return;
    inFlight.current = true;
    setBusy(true);
    setProblem('');
    try {
      const r = await api.forBudget(budget.id).deleteUnusedPayees(count);
      // The list on screen loses them at once, as a single delete's does, so the count never invites a second press
      // while the refresh is on its way.
      qc.setQueryData<PayeeDetail[]>(keys.payeeList(budget.id), (old) => old?.filter((x) => !x.unused));
      setAsking(false);
      onDeleted();
      toast(`Deleted ${payeeWords(r.deletedCount)}`);
      // The question and its buttons are gone, and the button that asked is disabled: nothing is left to delete.
      document.getElementById('py-filter')?.focus();
      void refresh(budget.id);
    } catch (err) {
      setProblem(errorText(err));
      void refresh(budget.id);
    } finally {
      inFlight.current = false;
      setBusy(false);
    }
  }

  return (
    <div className="pyfoot">
      {problem && <p className="err" role="alert">{problem}</p>}
      {asking ? (
        <div className="warnbox" role="group" aria-label="Confirm deleting unused payees" onKeyDown={questionKeys}>
          <p><b>Delete {payeeWords(count)} that no transaction or rule uses?</b> They are removed, and their other names go with them. This cannot be undone.</p>
          <div className="btnrow">
            <button type="button" ref={yes} className="btn blue sm" disabled={busy} onClick={(e) => void send(e)}>Delete</button>
            <button type="button" className="btn ghost sm" disabled={busy} onClick={close}>Cancel</button>
          </div>
        </div>
      ) : (
        <>
          <div className="btnrow">
            <button type="button" ref={opener} className="btn ghost sm" disabled={count === 0} aria-describedby={count === 0 ? 'py-unused-none' : undefined}
              onClick={() => { setProblem(''); setAsking(true); }}>Delete unused ({count})</button>
          </div>
          {count === 0 && <small id="py-unused-none">Every payee is used by a transaction, a rule or a payment.</small>}
        </>
      )}
    </div>
  );
}

type Confirm =
  | { kind: 'merge'; from: PayeeDetail; into: PayeeDetail }
  | { kind: 'name'; name: PayeeOtherName }
  | { kind: 'delete'; payee: PayeeDetail }
  | null;

function PayeePanel({ budget, p, payees, accounts, initial, onGone, onRefused, onConsumed }: {
  budget: Budget; p: PayeeDetail; payees: PayeeDetail[];
  /** The budget's accounts, or undefined until they are read. */
  accounts: Account[] | undefined;
  /** A refusal this payee had while its panel was not shown, and the name that was typed for a refused rename. */
  initial: { text: string; draft?: string } | null;
  /** The payee shown is gone: show `next` (the payee merged into, with the focus on its title), or nothing. */
  onGone: (next: string | null) => void;
  /**
   * A request was refused with these words ('' when the next one starts), so the window can keep them if the payee is
   * gone; for a rename, with the name typed.
   */
  onRefused: (text: string, draft?: string) => void;
  /** The kept refusal (`initial`) is now shown here. */
  onConsumed: () => void;
}) {
  const qc = useQueryClient();
  const toast = useToast();
  const refresh = useInvalidatePayees();
  const [draft, setDraft] = useState(initial?.draft ?? p.name);
  const [intoId, setIntoId] = useState('');
  const [confirm, setConfirm] = useState<Confirm>(null);
  const [problem, setProblem] = useState(initial?.text ?? '');
  // The add row of the rules (SPEC 4.12, "Payee rules"): kept when the server refuses, emptied once it says yes.
  const [ruleKind, setRuleKind] = useState<PayeeRuleKind>('equals');
  const [ruleText, setRuleText] = useState('');
  // Buttons wait while a request the person pressed for is answered; not while a name left in its box is saved.
  const [busy, setBusy] = useState(false);
  // Set as a request starts and cleared when it ends, so a second click before React re-renders sends nothing.
  const inFlight = useRef(false);
  // The payee's name as the server now has it, for the words of a press that waited on a rename.
  const nameRef = useRef(p.name);
  nameRef.current = p.name;
  const draftRef = useRef(draft);
  draftRef.current = draft;
  /**
   * The name box saves on Enter or on leaving it (`useSaveOnBlur`): nothing is sent while it still says the payee's name, nor
   * on leaving it while it holds the name the server last refused (marked on any failure, a request lost in transit included;
   * Enter sends it again). A leave while the rename is on its way is sent once it is answered, with what the box then holds.
   * A press made while it is on its way waits behind it (`send`), and is dropped if it is refused or the panel goes.
   */
  const nameBox = useSaveOnBlur<'name', PayeeDetail | undefined>({
    pending: () => (draftRef.current === nameRef.current ? null : draftRef.current),
    write: (_key, name) => {
      setProblem('');
      onRefused('');
      return b.updatePayee(p.id, { name });
    },
    saved: (_key, name, r) => {
      if (r) put(r);
      nameRef.current = r ? r.name : name;
      void refresh(budget.id);
      toast(`Renamed to ${nameRef.current}`);
    },
    refused: (_key, _name, e) => {
      const text = errorText(e);
      setProblem(text);
      onRefused(text, draftRef.current);
      // The refusal may come from a change made elsewhere (a clash, a payee gone): read the list again.
      void refresh(budget.id);
    },
  });
  // Nothing answered after the panel goes (another payee chosen, the window closed) moves the selection.
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    if (initial) onConsumed();
    // A refused rename kept while the panel was not shown: leaving the box still holding it sends nothing.
    if (initial?.draft !== undefined) nameBox.markRefused('name', initial.draft);
    return () => { mounted.current = false; };
    // Once, as the panel opens.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);
  // A rename made here (or elsewhere, once fetched) shows in the field, unless the field holds something being typed.
  const lastName = useRef(p.name);
  useEffect(() => {
    const was = lastName.current;
    lastName.current = p.name;
    setDraft((d) => (d === was ? p.name : d));
  }, [p.name]);

  const others = payees.filter((x) => x.id !== p.id).sort(byName);
  const b = api.forBudget(budget.id);

  /**
   * One request at a time; the budget is the server's entry on screen. Writes the result into the list, then refreshes.
   * Pressed while a rename is being saved (the name box was left by pressing it), it is sent after the rename, or not at
   * all if the rename is refused (`useSaveOnBlur`'s `after`). Pressed while anything else is answered, it is a second press
   * and sends nothing.
   */
  function send<T>(work: () => Promise<T>, after: (r: T) => string) {
    nameBox.after('name', () => void sendNow(work, after));
  }
  async function sendNow<T>(work: () => Promise<T>, after: (r: T) => string) {
    if (inFlight.current) return;
    inFlight.current = true;
    setBusy(true);
    setProblem('');
    onRefused('');
    try {
      const r = await work();
      const message = after(r);
      void refresh(budget.id);
      toast(message);
    } catch (e) {
      const text = errorText(e);
      setProblem(text);
      onRefused(text);
      // The refusal may come from a change made elsewhere (a clash, a payee gone): read the list again.
      void refresh(budget.id);
    } finally {
      inFlight.current = false;
      setBusy(false);
    }
  }
  const put = (r: PayeeDetail, removed?: string) =>
    qc.setQueryData<PayeeDetail[]>(keys.payeeList(budget.id), (old) => old?.filter((x) => x.id !== removed).map((x) => (x.id === r.id ? r : x)));

  /** Saves the name box, on Enter or on leaving it (`left`); a press the person made is being answered: nothing. */
  function rename(left = false) {
    if (inFlight.current) return;
    void (left ? nameBox.leave('name') : nameBox.enter('name'));
  }
  function nameKeys(e: KeyboardEvent<HTMLInputElement>) {
    if (e.key === 'Enter') { e.preventDefault(); if (!e.repeat) rename(); }
    // Escape puts the name back; with nothing typed it closes the window.
    else if (e.key === 'Escape' && draft !== p.name) { e.preventDefault(); setDraft(p.name); setProblem(''); }
  }
  function choose(categoryChoice: CategoryChoice) {
    void send(() => b.updatePayee(p.id, { categoryChoice }), (r) => {
      if (r) put(r);
      return `${nameRef.current} now takes its ${CHOICE_WORDS[categoryChoice].toLowerCase()} category`;
    });
  }
  /** Payments from the bank (SPEC 4.24): '' is an ordinary transaction. */
  function choosePayment(accountId: string) {
    void send(() => b.updatePayee(p.id, { paymentAccountId: accountId || null }), (r) => {
      if (r) put(r);
      return `${nameRef.current} will come in as ${accountId ? `Payment: ${nameOf(accountId, accounts) ?? ''}` : 'an ordinary transaction'}`;
    });
  }
  function merge(c: { from: PayeeDetail; into: PayeeDetail }) {
    // Exactly the two payees the confirmation names.
    void send(() => b.mergePayee(c.from.id, c.into.id), (r) => {
      if (r) put(r, c.from.id);
      if (mounted.current) onGone(c.into.id);
      return `${nameRef.current} merged into ${c.into.name}`;
    });
  }
  function removeName(n: PayeeOtherName) {
    void send(() => b.removePayeeName(p.id, n.id), (r) => {
      if (r) put(r);
      setConfirm(null);
      // The button that had the focus is gone with the name; a panel already gone (another payee chosen) takes nothing.
      if (mounted.current) document.getElementById('py-title')?.focus();
      return `${n.name} removed`;
    });
  }
  function remove(payee: PayeeDetail) {
    void send(() => b.deletePayee(payee.id), () => {
      qc.setQueryData<PayeeDetail[]>(keys.payeeList(budget.id), (old) => old?.filter((x) => x.id !== payee.id));
      if (mounted.current) onGone(null);
      return `${nameRef.current} deleted`;
    });
  }
  function ask(next: Confirm) { setProblem(''); setConfirm(next); }
  /** Adds the rule the add row holds; the server cleans the text and says how many waiting rows the rules then moved. */
  function addRule() {
    const kind = ruleKind, text = ruleText, before = new Set(p.rules.map((r) => r.id));
    void send(() => b.addPayeeRule(p.id, kind, text), (r) => {
      put(r.payee);
      setRuleText('');
      const added = r.payee.rules.find((x) => !before.has(x.id));
      return withWords(added ? `Rule added: ${ruleWords(added)}` : 'Rule added',
        // `applied` counts rows moved to whichever payee the rules gave them, so it is never worded as this payee's.
        r.applied > 0 ? `${waitingRowsWords(r.applied)} moved.` : '');
    });
  }
  function removeRule(rule: PayeeRuleView) {
    void send(() => b.deletePayeeRule(rule.id), () => {
      qc.setQueryData<PayeeDetail[]>(keys.payeeList(budget.id), (old) => old?.map((x) => (x.id === p.id ? { ...x, rules: x.rules.filter((y) => y.id !== rule.id) } : x)));
      // The button that had the focus is gone with the rule; a panel already gone (another payee chosen) takes nothing.
      if (mounted.current) document.getElementById('py-rule-text')?.focus();
      return `Rule removed: ${ruleWords(rule)}`;
    });
  }

  const into = others.find((x) => x.id === intoId);
  // The server's flag (SPEC 4.12), which counts split lines and rules too; `transactionCount` counts whole transactions only.
  const used = !p.unused;

  return (
    <>
      <div className="ptitle">
        <div>
          <h3 id="py-title" tabIndex={-1}>{p.name}</h3>
          <small>{used ? usedWords(p, accounts) : 'Not used by any transaction'}</small>
        </div>
      </div>
      {problem && <p className="err" role="alert">{problem}</p>}

      <div className="prow">
        <span className="lbl"><label htmlFor="py-name">Name</label></span>
        <div>
          <input id="py-name" className="field-in" value={draft} autoComplete="off" onChange={(e) => setDraft(e.target.value)} onKeyDown={nameKeys}
            // Left because the window is closing by Escape: nothing is saved (`useSaveOnBlur` asks `useWindowClosing`).
            onBlur={() => rename(true)}
            style={{ font: '500 15px var(--body)', padding: '7px 9px', border: '1px solid var(--line)', borderRadius: 8, width: '100%' }} />
          <small>Saved when you press Enter or leave the box. The old name stays as an other name, so rows that arrive with it still come to this payee.</small>
          {/* A press made while the rename is on its way waits for it: said, since a rename that never answers would hold it silently. */}
          {nameBox.waiting('name') && <p className="quiet" role="status">{WAITING_TEXT}</p>}
        </div>
      </div>

      <div className="prow">
        <span className="lbl"><label htmlFor="py-cat">Category</label></span>
        <div className="field sm">
          <select id="py-cat" value={p.categoryChoice} disabled={busy} onChange={(e) => choose(e.target.value as CategoryChoice)}>
            {(Object.keys(CHOICE_WORDS) as CategoryChoice[]).map((c) => <option key={c} value={c}>{CHOICE_WORDS[c]}</option>)}
          </select>
          <small>A row that arrives for this payee, and a row you enter for it, takes the category on most of its rows, or on its latest row.</small>
        </div>
      </div>

      <div className="prow">
        <span className="lbl"><label htmlFor="py-pays">From the bank</label></span>
        <div className="field sm">
          <select id="py-pays" value={p.paymentAccountId ?? ''} disabled={busy || !accounts} onChange={(e) => choosePayment(e.target.value)}>
            <option value="">An ordinary transaction</option>
            {/* Each open card and loan, and the one set if it has closed since (4.24). */}
            {accounts?.filter((a) => a.id === p.paymentAccountId || (!a.isClosed && (a.group === 'credit' || a.group === 'loan')))
              .map((a) => <option key={a.id} value={a.id}>Payment: {a.name}</option>)}
          </select>
          <small>Money out of a cash account that arrives for this payee comes in as this payment.</small>
        </div>
      </div>

      <div className="prow">
        <span className="lbl"><label htmlFor="py-into">Merge into</label></span>
        <div>
          {confirm?.kind === 'merge' ? (
            <div className="warnbox" role="group" aria-label="Confirm merge">
              <p><b>Merge {confirm.from.name} into {confirm.into.name}?</b></p>
              <p>
                {txWords(confirm.from.transactionCount)} will move from {confirm.from.name} to {confirm.into.name}, and every name {confirm.from.name} answers
                to will then mean {confirm.into.name}. {confirm.from.name} is then gone. This cannot be undone.
              </p>
              <div className="btnrow">
                <button type="button" className="btn blue sm" disabled={busy} onClick={() => merge(confirm)}>Yes, merge</button>
                <button type="button" className="btn ghost sm" disabled={busy} onClick={() => setConfirm(null)}>Cancel</button>
              </div>
            </div>
          ) : (
            <>
              <div className="inline field sm">
                <select id="py-into" value={intoId} onChange={(e) => { setIntoId(e.target.value); setConfirm(null); }}>
                  <option value="">Choose a payee</option>
                  {others.map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}
                </select>
                <button type="button" className="btn ghost sm" disabled={!into || busy} onClick={() => into && ask({ kind: 'merge', from: p, into })}>Merge</button>
              </div>
              <small>Moves its transactions and names to the payee you choose. Use it when one shop has come in under two names.</small>
            </>
          )}
        </div>
      </div>

      <div className="prow">
        <span className="lbl">Other names</span>
        <div>
          {p.otherNames.length === 0 ? <p className="note">No other names.</p> : (
            <ul className="mlist">
              {p.otherNames.map((n) => (
                <li key={n.id}>
                  <span className="mmain">{n.name}</span>
                  <span className="acts">
                    <button type="button" className="btn ghost sm" aria-label={`Remove ${n.name}`} disabled={busy} onClick={() => ask({ kind: 'name', name: n })}>Remove</button>
                  </span>
                </li>
              ))}
            </ul>
          )}
          {confirm?.kind === 'name' && (
            <div className="warnbox" role="group" aria-label="Confirm removing a name">
              <p><b>Remove {confirm.name.name}?</b></p>
              <p>
                A transaction that arrives with this name will make a new payee again. The next time an import is run again, imported rows that came
                in under {confirm.name.name} and have not been changed here will move to whatever {confirm.name.name} means then.
              </p>
              <div className="btnrow">
                <button type="button" className="btn blue sm" disabled={busy} onClick={() => removeName(confirm.name)}>Yes, remove</button>
                <button type="button" className="btn ghost sm" disabled={busy} onClick={() => setConfirm(null)}>Keep it</button>
              </div>
            </div>
          )}
          <small>Other names are names this payee also answers to, such as the one on a bank statement.</small>
        </div>
      </div>

      <div className="prow">
        <span className="lbl">Rules</span>
        <div>
          {p.rules.length === 0 ? <p className="note">No rules.</p> : (
            <ul className="mlist" aria-label={`Rules of ${p.name}`}>
              {p.rules.map((r) => (
                <li key={r.id}>
                  <span className="mmain">{ruleWords(r)}</span>
                  <span className="acts">
                    <button type="button" className="btn ghost sm" aria-label={`Remove ${ruleWords(r)}`} disabled={busy} onClick={() => removeRule(r)}>Remove</button>
                  </span>
                </li>
              ))}
            </ul>
          )}
          <form className="inline field sm pyrule" onSubmit={(e) => { e.preventDefault(); addRule(); }}>
            <label className="sr-only" htmlFor="py-rule-kind">Kind of rule</label>
            <select id="py-rule-kind" value={ruleKind} onChange={(e) => setRuleKind(e.target.value as PayeeRuleKind)}>
              {(Object.keys(KIND_WORDS) as PayeeRuleKind[]).map((k) => <option key={k} value={k}>{KIND_WORDS[k]}</option>)}
            </select>
            <label className="sr-only" htmlFor="py-rule-text">Rule text</label>
            <input id="py-rule-text" value={ruleText} placeholder="Name from the bank" autoComplete="off" onChange={(e) => setRuleText(e.target.value)}
              // A held Enter adds nothing; a press while an add is on its way sends nothing (`send`).
              onKeyDown={(e) => { if (e.key === 'Enter' && e.repeat) e.preventDefault(); }} />
            <button type="submit" className="btn ghost sm" aria-label="Add rule" disabled={busy}>Add</button>
          </form>
          <small>A row from a bank feed whose name matches a rule arrives with this payee. Equals matches the whole name; Contains matches it anywhere in the name. Changing a payee on a waiting bank row adds an Equals rule by itself.</small>
        </div>
      </div>

      <div className="prow">
        <span className="lbl">Delete</span>
        <div>
          {used ? (
            <p className="note">{usedWords(p, accounts)}, so it cannot be deleted. Merge it into another payee instead.</p>
          ) : confirm?.kind === 'delete' ? (
            <div className="warnbox" role="group" aria-label="Confirm delete">
              <p><b>Delete {confirm.payee.name}?</b> It and its names are removed. This cannot be undone.</p>
              <div className="btnrow">
                <button type="button" className="btn blue sm" disabled={busy} onClick={() => remove(confirm.payee)}>Yes, delete</button>
                <button type="button" className="btn ghost sm" disabled={busy} onClick={() => setConfirm(null)}>Keep</button>
              </div>
            </div>
          ) : (
            <>
              <p>Not used by any transaction.</p>
              <div className="btnrow"><button type="button" className="btn ghost sm" onClick={() => ask({ kind: 'delete', payee: p })}>Delete payee</button></div>
            </>
          )}
        </div>
      </div>
    </>
  );
}
