import { useEffect, useRef, useState, type ChangeEvent, type FocusEvent, type FormEvent, type KeyboardEvent } from 'react';
import { api, errorText } from '../api';
import type { ScheduledItem, ScheduledItemRequest } from '../api/types';
import { blankScheduleForm, describeSchedule, formFromSchedule, scheduleFromForm, type ScheduleForm } from '../budget/schedule';
import { today } from '../clock';
import { dayText, toIso } from '../dates';
import { L } from '../labels';
import { centsToEntry, formatMoney, parseAmountEntry } from '../money';
import { useInvalidatePlan, useScheduledItems } from '../queries';
import { useToast } from '../ui/Toast';
import { Field, ScheduleFields } from '../pages/budget/ScheduleFields';
import { useSaveOnBlur } from './useSaveOnBlur';

/** Under the pay form (docs/SPEC.md 4.15): a pay is an estimate for the cash projection, never a budget figure. */
export const PAY_NOTE = 'About this much on each date. It shows when money comes in; the real deposit may be more or less, and it never changes what you have to allocate.';
const NAME_NEEDED = 'Say who or what pays it, such as a name or an employer.';
const AMOUNT_NEEDED = 'Enter the amount of each pay.';

interface Draft { name: string; amount: string; active: boolean; form: ScheduleForm }
type Built = { body: ScheduledItemRequest } | { field: 'name' | 'amount' | 'schedule'; text: string };

/** The request a pay's fields make, or the field the client cannot read. */
function build(d: Draft): Built {
  if (!d.name.trim()) return { field: 'name', text: NAME_NEEDED };
  const cents = parseAmountEntry(d.amount, 0);
  if (cents === null || cents < 0) return { field: 'amount', text: AMOUNT_NEEDED };
  const built = scheduleFromForm(d.form);
  if ('error' in built) return { field: 'schedule', text: built.error };
  return { body: { kind: 'pay', name: d.name.trim(), amountCents: cents, categoryId: null, startDate: d.form.startDate, schedule: built.schedule, isActive: d.active, mode: null } };
}
const draftOf = (p: ScheduledItem): Draft => ({ name: p.name, amount: centsToEntry(p.amountCents), active: p.isActive, form: formFromSchedule(p.schedule, p.startDate) });
const fieldError = (problem: { field: string; text: string } | null, field: string) => (problem?.field === field ? problem.text : null);

/** Adding a pay: it needs all of its fields before it exists, so it keeps its Add pay button. */
function AddPay({ budgetId, onDone }: { budgetId: string; onDone: () => void }) {
  const [d, setD] = useState<Draft>(() => ({ name: '', amount: '', active: true, form: blankScheduleForm(toIso(today())) }));
  const [problem, setProblem] = useState<{ field: string; text: string } | null>(null);
  const [busy, setBusy] = useState(false);
  const invalidate = useInvalidatePlan();
  const toast = useToast();

  async function save(e: FormEvent) {
    e.preventDefault();
    if (busy) return;
    const built = build(d);
    if (!('body' in built)) return setProblem(built);
    setProblem(null);
    setBusy(true);
    try {
      await api.forBudget(budgetId).createScheduledItem(built.body);
      await invalidate(budgetId);
      toast(`${built.body.name} added`);
      onDone();
    } catch (err) {
      setProblem({ field: 'server', text: errorText(err) });
    } finally {
      setBusy(false);
    }
  }

  return (
    <form onSubmit={(e) => void save(e)} className="subform">
      <h3>Add a pay</h3>
      <PayFields budgetId={budgetId} d={d} onChange={setD} problem={problem} autoFocus />
      <p className="note">{PAY_NOTE}</p>
      {problem && (problem.field === 'schedule' || problem.field === 'server') && <p className="err" role="alert">{problem.text}</p>}
      <div className="btnrow" style={{ marginTop: 0 }}>
        <button className="btn blue" type="submit" disabled={busy}>Add pay</button>
        <button className="btn ghost" type="button" onClick={onDone}>Cancel</button>
      </div>
    </form>
  );
}

function PayFields({ budgetId, d, onChange, problem, nextDue, autoFocus }: {
  budgetId: string; d: Draft; onChange: (d: Draft) => void; problem: { field: string; text: string } | null; nextDue?: string | null; autoFocus?: boolean;
}) {
  const nameErr = fieldError(problem, 'name'), amountErr = fieldError(problem, 'amount');
  return (
    <>
      <div className="two">
        <Field id="pf-name" label="Who or what pays it">
          <input id="pf-name" data-pf="name" value={d.name} placeholder="For example, Alex" autoComplete="off" autoFocus={autoFocus}
            aria-invalid={nameErr ? true : undefined} aria-describedby={nameErr ? 'pf-err' : undefined}
            onChange={(e) => onChange({ ...d, name: e.target.value })} />
          {nameErr && <small role="alert" id="pf-err">{nameErr}</small>}
        </Field>
        <Field id="pf-amount" label="Amount each time">
          <input id="pf-amount" data-pf="amount" inputMode="decimal" placeholder="0.00" value={d.amount} autoComplete="off"
            aria-invalid={amountErr ? true : undefined} aria-describedby={amountErr ? 'pf-err' : undefined}
            onChange={(e) => onChange({ ...d, amount: e.target.value })} />
          {amountErr && <small role="alert" id="pf-err">{amountErr}</small>}
        </Field>
      </div>
      <ScheduleFields budgetId={budgetId} idPrefix="pf" form={d.form} onChange={(form) => onChange({ ...d, form })} nextDue={nextDue} />
      <label className="check"><input type="checkbox" checked={d.active} onChange={(e) => onChange({ ...d, active: e.target.checked })} /> Active</label>
    </>
  );
}

/**
 * A pay being edited, open under its row: each field saves on its own, when a list or tick box changes, or when a box is
 * left or Enter is pressed in it. Nothing is sent while the fields say what is already saved. A field the client cannot
 * read shows under that field; a refusal shows the server's words under the fields. Escape in a field that differs
 * from what is saved puts the saved fields back and keeps the window open; in an unchanged one it closes the window, and
 * a window closing by Escape saves nothing. Saving follows the one save-on-blur rule (`useSaveOnBlur`): a change made while
 * another is being sent is sent once that one is answered, with the fields as they are then, and never after the editor
 * has gone; leaving a box while the fields are what the server last refused sends nothing again (Enter does).
 */
function EditPay({ budgetId, pay }: { budgetId: string; pay: ScheduledItem }) {
  const [d, setD] = useState<Draft>(() => draftOf(pay));
  const draft = useRef(d);
  draft.current = d;
  // What the server last had, as a request: a field left unchanged sends nothing.
  const saved = useRef(JSON.stringify(build(draftOf(pay))));
  // The fields as the server last confirmed them, and the fields being sent now: Escape puts back the newer of the two,
  // so the screen never shows less than the server will hold.
  const savedDraft = useRef<Draft>(draftOf(pay));
  const sendingDraft = useRef<Draft | null>(null);
  const [problem, setProblem] = useState<{ field: string; text: string } | null>(null);
  const invalidate = useInvalidatePlan();
  const toast = useToast();

  // The request the fields make now, for the send that follows at once.
  const toSend = useRef<ScheduledItemRequest | null>(null);
  const fields = useSaveOnBlur<'pay', ScheduledItemRequest>({
    // What the fields would send now: nothing while they say what is saved, or while one cannot be read (said under it).
    pending: () => {
      const built = build(draft.current);
      if (!('body' in built)) { setProblem(built); return null; }
      const key = JSON.stringify(built);
      if (key === saved.current) { setProblem(null); return null; }
      toSend.current = built.body;
      return key;
    },
    write: () => {
      const body = toSend.current as ScheduledItemRequest;
      setProblem(null);
      sendingDraft.current = draft.current;
      return api.forBudget(budgetId).updateScheduledItem(pay.id, body).then(() => body);
    },
    saved: (_key, key, body) => {
      saved.current = key;
      // The name before this save is the last one the server confirmed here, never the data on screen, which a refresh
      // can already have brought up to date before this answer lands.
      const before = savedDraft.current.name;
      savedDraft.current = sendingDraft.current ?? savedDraft.current;
      sendingDraft.current = null;
      toast(body.name !== before ? `Saved: ${body.name}` : `${body.name} saved`);
      void invalidate(budgetId);
    },
    refused: (_key, _value, e) => {
      sendingDraft.current = null;
      setProblem({ field: 'server', text: errorText(e) });
      void invalidate(budgetId);
    },
  });
  /** A choice in a list, a tick or Enter sends the fields; leaving a box (`left`) sends them unless they were just refused. */
  const commit = (left = false) => void (left ? fields.leave('pay') : fields.enter('pay'));
  const change = (next: Draft) => { draft.current = next; setD(next); };
  // A list or tick box saves as soon as it changes; a text box when it is left or Enter is pressed in it.
  const onChange = (e: ChangeEvent<HTMLLIElement>) => {
    const t = e.target as HTMLElement;
    if (t instanceof HTMLSelectElement || (t instanceof HTMLInputElement && t.type === 'checkbox')) commit();
  };
  const onBlur = (e: FocusEvent<HTMLLIElement>) => {
    const t = e.target;
    // Left because the window is closing by Escape: nothing is saved (`useSaveOnBlur` asks `useWindowClosing`).
    if (t instanceof HTMLInputElement && t.type !== 'checkbox') commit(true);
  };
  const onKeyDown = (e: KeyboardEvent<HTMLLIElement>) => {
    if (e.key === 'Escape') {
      // The first Escape puts back what is saved; with nothing to put back, the key goes on and closes the window.
      const baseline = sendingDraft.current ?? savedDraft.current;
      if (JSON.stringify(draft.current) === JSON.stringify(baseline)) return;
      e.preventDefault();
      change(baseline);
      setProblem(null);
      return;
    }
    if (e.key !== 'Enter' || !(e.target instanceof HTMLInputElement) || e.target.type === 'checkbox') return;
    e.preventDefault();
    if (!e.repeat) commit();
  };

  return (
    <li className="payedit" role="group" aria-label={`Edit ${pay.name}`} onChange={onChange} onBlur={onBlur} onKeyDown={onKeyDown}>
      <PayFields budgetId={budgetId} d={d} onChange={change} problem={problem} nextDue={pay.nextDue} autoFocus />
      <p className="note">{PAY_NOTE} Each change is saved as you make it.</p>
      {problem && (problem.field === 'schedule' || problem.field === 'server') && <p className="err" role="alert">{problem.text}</p>}
    </li>
  );
}

/**
 * The Income window (mockups/assets/windows.js): each pay, when it arrives and how much; add, edit and delete them
 * (brief 6.3). `budgetId` is the budget on screen (from the server's list), which every write goes to.
 */
export function IncomeWindow({ budgetId }: { budgetId: string }) {
  const { data: items } = useScheduledItems(budgetId);
  const [editing, setEditing] = useState<string | 'new' | null>(null);
  const [confirm, setConfirm] = useState<string | null>(null);
  const [error, setError] = useState('');
  const invalidate = useInvalidatePlan();
  const toast = useToast();
  const root = { get current() { return document.querySelector<HTMLElement>('.win'); } };
  const focusNext = useRef<string | null>(null);
  useEffect(() => {
    if (!focusNext.current) return;
    const el = root.current?.querySelector<HTMLElement>(focusNext.current);
    if (el) { focusNext.current = null; el.focus(); }
  });
  const pays = (items ?? []).filter((i) => i.kind === 'pay');

  async function remove(p: ScheduledItem) {
    setError('');
    try {
      await api.forBudget(budgetId).deleteScheduledItem(p.id);
      await invalidate(budgetId);
      toast(`${p.name} deleted`);
      setConfirm(null);
      document.getElementById('win-title')?.focus();
    } catch (e) {
      setError(errorText(e));
    }
  }

  return (
    <>
      <p className="note">Each pay and when it arrives. It feeds the weeks until pay, the coming-up strip, the Runway and the {L.plan} totals.</p>
      {!items && <p aria-busy="true">Loading</p>}
      {items && !pays.length && <p className="note">No pay set up yet.</p>}
      {pays.length > 0 && (
        <ul className="mlist">
          {pays.map((p) => {
            const open = editing === p.id;
            return [
              <li key={p.id} className={open ? 'editing' : undefined}>
                <span className="mmain"><b>{p.name}</b><small>{describeSchedule(p.schedule)}. {p.nextDue ? `Next ${dayText(p.nextDue)}` : 'Not active'}</small></span>
                <span className="mamt">{formatMoney(p.amountCents)}</span>
                <span className="acts">
                  {confirm === p.id ? (
                    <>
                      <span role="alert">Delete {p.name}?</span>
                      <button type="button" className="btn sm" onClick={() => void remove(p)}>Yes, delete</button>
                      <button type="button" className="btn ghost sm" data-w="pay-keep" data-id={p.id} onClick={() => { setConfirm(null); focusNext.current = `[data-w="pay-ask"][data-id="${p.id}"]`; }}>Keep</button>
                    </>
                  ) : (
                    <>
                      <button type="button" className="btn ghost sm" aria-expanded={open} aria-label={`${open ? 'Close' : 'Edit'} ${p.name}`}
                        onClick={() => { setEditing(open ? null : p.id); setConfirm(null); }}>{open ? 'Close' : 'Edit'}</button>
                      <button type="button" className="btn ghost sm" aria-label={`Delete ${p.name}`} data-w="pay-ask" data-id={p.id}
                        onClick={() => { setConfirm(p.id); setEditing(null); focusNext.current = `[data-w="pay-keep"][data-id="${p.id}"]`; }}>Delete</button>
                    </>
                  )}
                </span>
              </li>,
              open && <EditPay key={`${p.id}-edit`} budgetId={budgetId} pay={p} />,
            ];
          })}
        </ul>
      )}
      {error && <p className="err" role="alert">{error}</p>}
      {editing === 'new' ? (
        <AddPay budgetId={budgetId} onDone={() => { setEditing(null); focusNext.current = '[data-w="pay-new"]'; }} />
      ) : (
        <div className="btnrow" style={{ marginTop: 0 }}>
          <button type="button" className="btn blue" data-w="pay-new" onClick={() => { setEditing('new'); setConfirm(null); }}>Add a pay</button>
        </div>
      )}
    </>
  );
}
