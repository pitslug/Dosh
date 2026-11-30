import { useEffect, useMemo, useRef, useState, type FormEvent, type KeyboardEvent, type MouseEvent, type Ref } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../../api';
import type { Budget, CategoryGroup, PayeeDetail, PayeeOtherName } from '../../api/types';
import { PAYEES_SECTION_ID } from '../../budgets/paths';
import { L } from '../../labels';
import { keys, useCategories, useInvalidatePayees } from '../../queries';
import { useToast } from '../../ui/Toast';
import { categoryOptions } from '../account/categoryOptions';

export const PAYEES_TITLE = L.payees;

const byName = (a: { name: string }, b: { name: string }) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base' });
const txWords = (n: number) => (n === 1 ? '1 transaction' : `${n} transactions`);

/** Display filtering only: the shown name or any other name contains the text, ignoring case. */
function payeeMatches(p: PayeeDetail, text: string): boolean {
  const q = text.trim().toLowerCase();
  return !q || p.name.toLowerCase().includes(q) || p.otherNames.some((n) => n.name.toLowerCase().includes(q));
}

/** Every category in the tree by id, hidden ones included, for naming a payee's current suggestion. */
function categoryNames(groups: CategoryGroup[]): Map<string, string> {
  return new Map(groups.flatMap((g) => g.categories.flatMap((c) => [c, ...c.items])).map((c) => [c.id, c.name]));
}

/**
 * Budget settings' Payees (SPEC 4.12): a filter, the table of this budget's payees, and the selected payee in a panel
 * beside it (People's pattern). Anyone who can see the budget may use it. The list is read for the budget on screen and
 * every write goes to `budget.id`, the server's own entry for it; each refusal shows the server's words. Mounted keyed by
 * budget, so nothing selected, typed or confirmed in one budget carries over to another.
 */
export function PayeesSection({ budget, titleRef }: { budget: Budget; titleRef?: Ref<HTMLHeadingElement> }) {
  const budgetId = budget.id;
  const list = useQuery({ queryKey: keys.payeeList(budgetId), queryFn: () => api.forBudget(budgetId).listAllPayees() });
  const groups = useCategories(budgetId).data;
  const [text, setText] = useState('');
  const [sel, setSel] = useState<string | null>(null);
  // The last refusal for the selected payee, kept here so it stays on screen if the refreshed list shows the payee gone.
  const [refused, setRefused] = useState<{ payeeId: string; text: string } | null>(null);
  const panelRef = useRef<HTMLElement>(null);
  const focusTitle = useRef(false);

  const payees = list.data ?? [];
  const shown = payees.filter((p) => payeeMatches(p, text));
  const selected = payees.find((p) => p.id === sel);
  const names = useMemo(() => categoryNames(groups ?? []), [groups]);

  function pick(id: string, byKeyboard: boolean) {
    setSel(id);
    setRefused(null);
    focusTitle.current = byKeyboard;
    panelRef.current?.scrollIntoView?.({ block: 'nearest' });
  }
  useEffect(() => {
    if (!focusTitle.current) return;
    focusTitle.current = false;
    document.getElementById('py-title')?.focus();
  }, [sel]);

  function arrows(e: KeyboardEvent<HTMLButtonElement>) {
    if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return;
    e.preventDefault();
    const row = e.currentTarget.closest('tr');
    const next = e.key === 'ArrowDown' ? row?.nextElementSibling : row?.previousElementSibling;
    next?.querySelector<HTMLButtonElement>('button.rowpick')?.focus();
  }

  return (
    <section aria-labelledby="payees-title" className="payees" id={PAYEES_SECTION_ID}>
      <div className="sechead">
        <h2 id="payees-title" tabIndex={-1} ref={titleRef}>{PAYEES_TITLE}</h2>
        <p>Who this budget's transactions are with. Select a payee to rename it, merge it into another, change the category it suggests, or remove a name it answers to.</p>
      </div>
      <div className="field sm pyfilter">
        <label htmlFor="py-filter">Filter payees</label>
        <input id="py-filter" type="search" placeholder="Name or other name" autoComplete="off" value={text} onChange={(e) => setText(e.target.value)} />
      </div>
      <div className="pinner">
        <div className="pane plist">
          {list.error && <p className="err" role="alert">{errorText(list.error)}</p>}
          {list.isPending && !list.error && <p className="emptynote" aria-busy="true">Loading</p>}
          {list.data && payees.length === 0 && <p className="emptynote">No payees yet. They are added as transactions are entered or imported.</p>}
          {payees.length > 0 && (
            <table aria-label={PAYEES_TITLE}>
              <thead>
                <tr><th scope="col">Name</th><th scope="col" className="num">Transactions</th><th scope="col">Suggested category</th><th scope="col">Other names</th></tr>
              </thead>
              <tbody>
                {shown.map((p) => {
                  const on = p.id === sel;
                  const cat = p.lastCategoryId ? names.get(p.lastCategoryId) : undefined;
                  return (
                    <tr key={p.id} className={'row' + (on ? ' sel' : '')} onClick={() => pick(p.id, false)}>
                      <td className="name">
                        <button type="button" className="rowpick" id={`py-${p.id}`} aria-current={on ? 'true' : undefined} onKeyDown={arrows}
                          onClick={(e: MouseEvent) => { e.stopPropagation(); pick(p.id, e.detail === 0); }}>
                          <b>{p.name}</b>
                        </button>
                      </td>
                      <td className="num">{p.transactionCount}</td>
                      <td className={p.lastCategoryId ? undefined : 'dim'}>{p.lastCategoryId ? cat ?? '' : 'None'}</td>
                      <td className={'others' + (p.otherNames.length ? '' : ' dim')}>{p.otherNames.length ? p.otherNames.map((n) => n.name).join(', ') : 'None'}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          )}
          {payees.length > 0 && shown.length === 0 && <p className="emptynote">No payee matches that filter.</p>}
        </div>
        <aside className="pane ppanel" id="py-panel" ref={panelRef} aria-label="Selected payee">
          {selected
            ? <PayeePanel key={selected.id} budget={budget} p={selected} payees={payees} groups={groups} names={names} onGone={(next) => setSel(next)}
                onRefused={(text) => setRefused(text ? { payeeId: selected.id, text } : null)} />
            : <>
              {refused && refused.payeeId === sel && <p className="err" role="alert">{refused.text}</p>}
              <p className="note">Select a payee to rename it, merge it, change its suggested category or remove a name it answers to.</p>
            </>}
        </aside>
      </div>
    </section>
  );
}

type Confirm =
  | { kind: 'merge'; from: PayeeDetail; into: PayeeDetail }
  | { kind: 'name'; name: PayeeOtherName }
  | { kind: 'delete'; payee: PayeeDetail }
  | null;

function PayeePanel({ budget, p, payees, groups, names, onGone, onRefused }: {
  budget: Budget; p: PayeeDetail; payees: PayeeDetail[]; groups: CategoryGroup[] | undefined; names: Map<string, string>;
  /** The payee shown is gone: show `next` (the payee merged into), or nothing. */
  onGone: (next: string | null) => void;
  /** A request was refused with these words ('' when the next one starts), so the section can keep them if the payee is gone. */
  onRefused: (text: string) => void;
}) {
  const qc = useQueryClient();
  const toast = useToast();
  const refresh = useInvalidatePayees();
  const [draft, setDraft] = useState(p.name);
  const [intoId, setIntoId] = useState('');
  const [confirm, setConfirm] = useState<Confirm>(null);
  const [problem, setProblem] = useState('');
  const [busy, setBusy] = useState(false);
  // Set as a request starts and cleared when it ends, so a second click before React re-renders sends nothing.
  const inFlight = useRef(false);
  // A rename made here (or elsewhere, once fetched) shows in the field, unless the field holds something being typed.
  const lastName = useRef(p.name);
  useEffect(() => {
    const was = lastName.current;
    lastName.current = p.name;
    setDraft((d) => (d === was ? p.name : d));
  }, [p.name]);

  const others = payees.filter((x) => x.id !== p.id).sort(byName);
  const options = useMemo(() => categoryOptions(groups ?? []).filter((o) => !o.unallocated), [groups]);
  const current = p.lastCategoryId ?? '';
  const currentListed = !current || options.some((o) => o.value === current);
  const b = api.forBudget(budget.id);

  /** One request at a time; the budget is the server's entry on screen. Writes the result into the list, then refreshes. */
  async function send<T>(work: () => Promise<T>, after: (r: T) => string) {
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

  function rename(e: FormEvent) {
    e.preventDefault();
    void send(() => b.updatePayee(p.id, { name: draft }), (r) => { if (r) put(r); return `Renamed to ${r ? r.name : draft}`; });
  }
  function suggest(value: string) {
    const lastCategoryId = value || null;
    void send(() => b.updatePayee(p.id, { lastCategoryId }), (r) => {
      if (r) put(r);
      return lastCategoryId ? `${p.name} now suggests ${names.get(lastCategoryId) ?? 'that category'}` : `${p.name} suggests no category`;
    });
  }
  function merge(c: { from: PayeeDetail; into: PayeeDetail }) {
    // Exactly the two payees the confirmation names.
    void send(() => b.mergePayee(c.from.id, c.into.id), (r) => {
      if (r) put(r, c.from.id);
      onGone(c.into.id);
      return `${c.from.name} merged into ${c.into.name}`;
    });
  }
  function removeName(n: PayeeOtherName) {
    void send(() => b.removePayeeName(p.id, n.id), (r) => { if (r) put(r); setConfirm(null); return `${n.name} removed`; });
  }
  function remove(payee: PayeeDetail) {
    void send(() => b.deletePayee(payee.id), () => {
      qc.setQueryData<PayeeDetail[]>(keys.payeeList(budget.id), (old) => old?.filter((x) => x.id !== payee.id));
      onGone(null);
      return `${payee.name} deleted`;
    });
  }
  function ask(next: Confirm) { setProblem(''); setConfirm(next); }

  const into = others.find((x) => x.id === intoId);
  const used = p.transactionCount > 0;

  return (
    <>
      <div className="ptitle">
        <div>
          <h3 id="py-title" tabIndex={-1}>{p.name}</h3>
          <small>{used ? `Used by ${txWords(p.transactionCount)}` : 'Not used by any transaction'}</small>
        </div>
      </div>
      {problem && <p className="err" role="alert">{problem}</p>}

      <div className="prow">
        <span className="lbl"><label htmlFor="py-name">Name</label></span>
        <div>
          <form className="inline" onSubmit={rename}>
            <input id="py-name" value={draft} autoComplete="off" onChange={(e) => setDraft(e.target.value)} />
            <button type="submit" className="btn ghost sm" disabled={busy || draft === p.name}>Save name</button>
          </form>
          <small>The old name stays as an other name, so rows that arrive with it still come to this payee.</small>
        </div>
      </div>

      <div className="prow">
        <span className="lbl"><label htmlFor="py-cat">Suggested category</label></span>
        <div>
          <select id="py-cat" value={current} disabled={busy || !groups} onChange={(e) => suggest(e.target.value)}>
            <option value="">No suggestion</option>
            {!currentListed && <option value={current}>{names.get(current) ?? 'A category not listed'}</option>}
            {options.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
          </select>
          <small>Filled in when a new transaction is entered for this payee.</small>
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
              <div className="inline">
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
        <span className="lbl">Delete</span>
        <div>
          {used ? (
            <p className="note">Used by {txWords(p.transactionCount)}, so it cannot be deleted. Merge it into another payee instead.</p>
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
