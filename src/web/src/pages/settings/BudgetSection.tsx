import { useEffect, useRef, useState, type FormEvent } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../../api';
import type { Budget, CopiedCounts } from '../../api/types';
import { budgetSettingsPath, forgetBudget } from '../../budgets/paths';
import { L } from '../../labels';
import { keys, useBudgets } from '../../queries';
import { NEW_BUDGET_PARAM } from '../../settings/logic';
import { FreshProof } from '../../shell/FreshSignIn';
import { useToast } from '../../ui/Toast';
import { SectionHead, type SectionProps } from './SectionHead';
import { useGuarded } from './useGuarded';

/**
 * Budgets (SPEC 4.10), for an administrator: what only an administrator does across budgets. Every budget, with a link
 * to its own Budget settings (its name, weekday and pay are changed there, not here), creating one, and deleting one,
 * which asks for the name typed exactly and a fresh sign-in. `?new=1` (the budget menu's New budget) opens the create
 * form; it is read once and taken out of the address.
 */
export function BudgetSection({ titleRef, notice }: SectionProps) {
  const { data: budgets, error } = useBudgets();
  const [params, setParams] = useSearchParams();
  const [adding, setAdding] = useState(() => params.get(NEW_BUDGET_PARAM) === '1');
  const focusId = useRef<string | null>(null);
  useEffect(() => {
    const el = focusId.current ? document.getElementById(focusId.current) : null;
    if (el) { focusId.current = null; el.focus(); }
  });
  useEffect(() => {
    if (!params.has(NEW_BUDGET_PARAM)) return;
    // Opened again from the menu while already here: open the form.
    if (params.get(NEW_BUDGET_PARAM) === '1') setAdding(true);
    const rest = new URLSearchParams(params);
    rest.delete(NEW_BUDGET_PARAM);
    setParams(rest, { replace: true });
  }, [params, setParams]);

  const intro = 'Each budget is a separate set of accounts, categories and transactions.';
  const add = !adding ? <button type="button" className="btn ghost" id="badd-btn" onClick={() => setAdding(true)}>+ New budget</button> : undefined;

  return (
    <section aria-labelledby="sec-title">
      <SectionHead title="Budgets" intro={intro} titleRef={titleRef} notice={notice} action={add} />
      {adding && <NewBudget budgets={budgets ?? []} onDone={(b) => { setAdding(false); focusId.current = b ? `bt-${b.id}` : 'badd-btn'; }} />}
      {error && <p className="err" role="alert">{error.message}</p>}
      {!budgets && !error && <p aria-busy="true">Loading</p>}
      {budgets?.length === 0 && <p className="nobudget">There are no budgets yet. Create one to start.</p>}
      <div className="blist">
        {budgets?.map((b) => <BudgetCard key={b.id} budget={b} onGone={() => { focusId.current = 'sec-title'; }} />)}
      </div>
    </section>
  );
}

/**
 * The toast for a budget made (SPEC 4.43), worded from the answer's `copied` only: what came, named by the budget it came from,
 * and how many needs and pays could not.
 */
function createdText(name: string, sourceName: string, copied: CopiedCounts | undefined): string {
  const kept = [
    ...(copied && copied.groups + copied.categories + copied.needs + copied.pays > 0 ? ['categories'] : []),
    ...(copied && copied.payees + copied.rules > 0 ? ['payees'] : []),
  ];
  if (kept.length === 0) return `${name} created. It is empty: add its accounts first.`;
  const left = copied && copied.leftOut > 0 ? ` ${copied.leftOut} couldn't be copied.` : '';
  return `${name} created with ${sourceName}'s ${kept.join(' and ')}. Add its accounts next.${left}`;
}

function NewBudget({ budgets, onDone }: { budgets: Budget[]; onDone: (b: Budget | null) => void }) {
  const qc = useQueryClient();
  const toast = useToast();
  const [name, setName] = useState('');
  const [fromId, setFromId] = useState('');
  const [keepCategories, setKeepCategories] = useState(true);
  const [keepPayees, setKeepPayees] = useState(true);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  const source = budgets.find((b) => b.id === fromId);

  async function create(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setProblem('');
    // `from` only when a budget is chosen and something is ticked; otherwise the budget starts empty.
    const from = source && (keepCategories || keepPayees) ? { budgetId: source.id, categories: keepCategories, payees: keepPayees } : null;
    try {
      const b = from ? await api.createBudget(name.trim(), from) : await api.createBudget(name.trim());
      const { copied, ...made } = b;
      qc.setQueryData<Budget[]>(keys.budgets, (old) => [...(old ?? []), made]);
      void qc.invalidateQueries({ queryKey: keys.budgets });
      toast(createdText(made.name, source?.name ?? '', copied));
      onDone(made);
    } catch (err) {
      setProblem(errorText(err));
      // A name taken may be this budget, made by an earlier press whose answer was lost: read the list again.
      void qc.invalidateQueries({ queryKey: keys.budgets });
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="addcard" aria-labelledby="badd-title" onSubmit={(e) => void create(e)} onKeyDown={(e) => { if (e.key === 'Escape') onDone(null); }}>
      <h2 id="badd-title">New budget</h2>
      <div className="field sm">
        <label htmlFor="badd-name">Name</label>
        <input id="badd-name" autoComplete="off" value={name} autoFocus onChange={(e) => setName(e.target.value)} />
        <small>Up to 60 characters.</small>
      </div>
      <div className="field sm">
        <label htmlFor="badd-from">Start from</label>
        <select id="badd-from" value={fromId} onChange={(e) => { setFromId(e.target.value); setKeepCategories(true); setKeepPayees(true); }}>
          <option value="">Nothing: an empty budget</option>
          {budgets.map((b) => <option key={b.id} value={b.id}>{b.name}</option>)}
        </select>
        <small>{source ? 'No accounts, money or transactions come across.' : 'No accounts, categories or transactions.'}</small>
      </div>
      {source && (
        <div className="keepfrom">
          <label className="check" htmlFor="badd-cats">
            <input type="checkbox" id="badd-cats" checked={keepCategories} onChange={(e) => setKeepCategories(e.target.checked)} /><span>Its categories, needs and pays</span>
          </label>
          <label className="check" htmlFor="badd-payees">
            <input type="checkbox" id="badd-payees" checked={keepPayees} onChange={(e) => setKeepPayees(e.target.checked)} /><span>Its payees and payee rules</span>
          </label>
        </div>
      )}
      {problem && <p className="err" role="alert">{problem}</p>}
      <div className="btnrow" style={{ marginTop: 0 }}>
        <button type="submit" className="btn blue sm" disabled={busy || !name.trim()}>Create budget</button>
        <button type="button" className="btn ghost sm" onClick={() => onDone(null)}>Cancel</button>
      </div>
    </form>
  );
}

function BudgetCard({ budget: b, onGone }: { budget: Budget; onGone: () => void }) {
  const [deleting, setDeleting] = useState(false);
  return (
    <article className="bcard" aria-labelledby={`bt-${b.id}`}>
      <header>
        <h2 id={`bt-${b.id}`} tabIndex={-1}>{b.name}</h2>
        <Link className="btn ghost sm" to={budgetSettingsPath(b.id)} aria-label={`Budget settings for ${b.name}`}>{L.budgetSettings}</Link>
        <button type="button" className="btn ghost sm" aria-label={`Delete ${b.name}`} aria-expanded={deleting} onClick={() => setDeleting(true)}>Delete…</button>
      </header>
      {deleting && <DeleteBudget budget={b} onCancel={() => setDeleting(false)} onDeleted={onGone} />}
    </article>
  );
}

/** Deleting a budget removes everything in it, so it asks for the name typed exactly and a fresh sign-in. */
function DeleteBudget({ budget: b, onCancel, onDeleted }: { budget: Budget; onCancel: () => void; onDeleted: () => void }) {
  const qc = useQueryClient();
  const toast = useToast();
  const g = useGuarded();
  const [typed, setTyped] = useState('');

  async function remove(e: FormEvent) {
    e.preventDefault();
    const confirmName = typed;
    await g.act((proof) => api.deleteBudget(b.id, proof ? { confirmName, currentPassword: proof } : { confirmName }), () => {
      qc.setQueryData<Budget[]>(keys.budgets, (old) => old?.filter((x) => x.id !== b.id));
      void qc.invalidateQueries({ queryKey: keys.budgets });
      void qc.invalidateQueries({ queryKey: keys.users });
      void qc.invalidateQueries({ queryKey: keys.invites });
      qc.removeQueries({ queryKey: keys.b(b.id) });
      forgetBudget(b.id);
      toast(`${b.name} deleted`);
      onDeleted();
    });
  }
  const cancel = () => { g.drop(); onCancel(); };

  return (
    <div className="panel">
      <h3>Delete {b.name}</h3>
      <div className="warnbox" role="note">
        <p><b>This cannot be undone.</b> Every account, transaction, category, need and pay in {b.name} is removed, reconciled and imported ones included. Nobody can use it afterwards.</p>
      </div>
      <form onSubmit={(e) => void remove(e)} onKeyDown={(e) => { if (e.key === 'Escape' && !g.fresh.need) cancel(); }}>
        <div className="field sm">
          <label htmlFor={`bdel-${b.id}`}>Type <b>{b.name}</b> to confirm</label>
          {/* Any change to the name drops a request held for a fresh sign-in: Confirm only ever sends what is typed here. */}
          <input id={`bdel-${b.id}`} autoComplete="off" value={typed} autoFocus onChange={(e) => { g.drop(); setTyped(e.target.value); }} />
        </div>
        <div className="btnrow" style={{ marginTop: 0 }}>
          <button type="submit" className="btn danger sm" disabled={!typed || g.fresh.busy}>Delete budget</button>
          <button type="button" className="btn ghost sm" onClick={cancel}>Cancel</button>
        </div>
      </form>
      <FreshProof fresh={g.fresh} idPrefix={`bdel-${b.id}`} section="budget" onRetry={() => void g.retry()} onCancel={g.drop} />
    </div>
  );
}
