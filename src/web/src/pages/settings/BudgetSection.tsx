import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../../api';
import type { Budget, Weekday } from '../../api/types';
import { forgetBudget } from '../../budgets/paths';
import { today } from '../../clock';
import { monthTitle, toIsoMonth, WEEKDAY_NAME, WEEKDAYS } from '../../dates';
import { keys, useBudget, useBudgets } from '../../queries';
import { FreshProof } from '../../shell/FreshSignIn';
import { NO_BUDGET_TEXT } from '../../shell/OpenBudget';
import { useToast } from '../../ui/Toast';
import { SectionHead, type SectionProps } from './SectionHead';
import { useGuarded } from './useGuarded';

/**
 * Budgets (SPEC 4.10): every budget the visitor can see, each with its own settings (for now the weekday weeks are
 * counted by), changed in place. An administrator can also create, rename and delete; deleting asks for the name
 * typed exactly and a fresh sign-in.
 */
export function BudgetSection({ me, titleRef, notice }: SectionProps) {
  const { data: budgets, error } = useBudgets();
  const [adding, setAdding] = useState(false);
  const focusId = useRef<string | null>(null);
  useEffect(() => {
    const el = focusId.current ? document.getElementById(focusId.current) : null;
    if (el) { focusId.current = null; el.focus(); }
  });

  const intro = me.isAdmin
    ? 'Each budget is a separate set of accounts, categories and transactions. Its settings apply to everyone who uses it.'
    : 'The budgets you can use. Their settings apply to everyone who uses them.';
  const add = me.isAdmin && !adding
    ? <button type="button" className="btn ghost" id="badd-btn" onClick={() => setAdding(true)}>+ New budget</button> : undefined;

  return (
    <section aria-labelledby="sec-title">
      <SectionHead title="Budgets" intro={intro} titleRef={titleRef} notice={notice} action={add} />
      {adding && <NewBudget onDone={(b) => { setAdding(false); focusId.current = b ? `bt-${b.id}` : 'badd-btn'; }} />}
      {error && <p className="err" role="alert">{error.message}</p>}
      {!budgets && !error && <p aria-busy="true">Loading</p>}
      {budgets?.length === 0 && <p className="nobudget">{me.isAdmin ? 'There are no budgets yet. Create one to start.' : NO_BUDGET_TEXT}</p>}
      <div className="blist">
        {budgets?.map((b) => <BudgetCard key={b.id} budget={b} isAdmin={me.isAdmin} onGone={() => { focusId.current = 'sec-title'; }} />)}
      </div>
      <div className="setting later">More budget settings will join each budget as they are added, each with its explanation on the left and its control on the right.</div>
    </section>
  );
}

function NewBudget({ onDone }: { onDone: (b: Budget | null) => void }) {
  const qc = useQueryClient();
  const toast = useToast();
  const [name, setName] = useState('');
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');

  async function create(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setProblem('');
    try {
      const b = await api.createBudget(name.trim());
      qc.setQueryData<Budget[]>(keys.budgets, (old) => [...(old ?? []), b]);
      void qc.invalidateQueries({ queryKey: keys.budgets });
      toast(`${b.name} created. It is empty: add its accounts first.`);
      onDone(b);
    } catch (err) {
      setProblem(errorText(err));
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
        <small>Up to 60 characters. It starts empty: no accounts, categories or transactions.</small>
      </div>
      {problem && <p className="err" role="alert">{problem}</p>}
      <div className="btnrow" style={{ marginTop: 0 }}>
        <button type="submit" className="btn blue sm" disabled={busy || !name.trim()}>Create budget</button>
        <button type="button" className="btn ghost sm" onClick={() => onDone(null)}>Cancel</button>
      </div>
    </form>
  );
}

function BudgetCard({ budget: b, isAdmin, onGone }: { budget: Budget; isAdmin: boolean; onGone: () => void }) {
  const qc = useQueryClient();
  const toast = useToast();
  const [mode, setMode] = useState<'view' | 'rename' | 'delete'>('view');
  const [problem, setProblem] = useState('');
  // How many weeks this month has under the setting is the server's figure, not worked out here.
  const month = toIsoMonth(today());
  const { data: figures } = useBudget(b.id, month, 'month', 'now');

  async function weekday(w: Weekday) {
    setProblem('');
    try {
      // The budget comes from the list on screen, so the change goes to the card it was made in.
      await api.forBudget(b.id).updateSettings({ weekCountWeekday: w });
      await Promise.all([
        qc.invalidateQueries({ queryKey: keys.budgets }), qc.invalidateQueries({ queryKey: keys.settings(b.id) }), qc.invalidateQueries({ queryKey: keys.budgetAll(b.id) }),
      ]);
      toast(`${b.name}: weeks are now counted by ${WEEKDAY_NAME[w]}s`);
    } catch (e) {
      setProblem(errorText(e));
    }
  }

  return (
    <article className="bcard" aria-labelledby={`bt-${b.id}`}>
      <header>
        {mode === 'rename'
          ? <Rename budget={b} onDone={() => setMode('view')} />
          : (
            <>
              <h2 id={`bt-${b.id}`} tabIndex={-1}>{b.name}</h2>
              {isAdmin && (
                <>
                  <button type="button" className="btn ghost sm" aria-label={`Rename ${b.name}`} onClick={() => setMode('rename')}>Rename</button>
                  <button type="button" className="btn ghost sm" aria-label={`Delete ${b.name}`} aria-expanded={mode === 'delete'} onClick={() => setMode('delete')}>Delete…</button>
                </>
              )}
            </>
          )}
      </header>
      {mode === 'delete' && <DeleteBudget budget={b} onCancel={() => setMode('view')} onDeleted={onGone} />}
      <div className="setting">
        <div>
          <h3><label htmlFor={`wd-${b.id}`}>Weekday used to count weeks</label></h3>
          <p className="note">
            A weekly amount needs one week of money for each time this weekday falls in the month, so some months need 4 weeks and some 5.
            Pick the day most of your weekly spending is counted from, usually payday.
          </p>
        </div>
        <div className="field sm">
          <select id={`wd-${b.id}`} value={b.weekCountWeekday} onChange={(e) => void weekday(e.target.value as Weekday)}>
            {WEEKDAYS.map((w) => <option key={w} value={w}>{WEEKDAY_NAME[w]}</option>)}
          </select>
          {figures && figures.budgetId === b.id && figures.weekCountWeekday === b.weekCountWeekday && <small>{monthTitle(month)} has {figures.weeksInMonth} of them.</small>}
        </div>
      </div>
      {problem && <p className="err" role="alert">{problem}</p>}
    </article>
  );
}

function Rename({ budget: b, onDone }: { budget: Budget; onDone: () => void }) {
  const qc = useQueryClient();
  const toast = useToast();
  const [name, setName] = useState(b.name);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');

  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setProblem('');
    try {
      const renamed = await api.renameBudget(b.id, name.trim());
      qc.setQueryData<Budget[]>(keys.budgets, (old) => old?.map((x) => (x.id === renamed.id ? renamed : x)));
      void qc.invalidateQueries({ queryKey: keys.budgets });
      toast('Budget renamed');
      onDone();
    } catch (err) {
      setProblem(errorText(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form onSubmit={(e) => void save(e)} onKeyDown={(e) => { if (e.key === 'Escape') onDone(); }}>
      <input id={`bname-${b.id}`} aria-label={`New name for ${b.name}`} value={name} autoFocus autoComplete="off" onChange={(e) => setName(e.target.value)} />
      <button type="submit" className="btn blue sm" disabled={busy || !name.trim() || name.trim() === b.name}>Save name</button>
      <button type="button" className="btn ghost sm" onClick={onDone}>Cancel</button>
      {problem && <p className="err" role="alert" style={{ flexBasis: '100%' }}>{problem}</p>}
    </form>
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
        <p><b>This cannot be undone.</b> Every account, transaction, category, bill and pay in {b.name} is removed, reconciled and imported ones included. Nobody can use it afterwards.</p>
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
