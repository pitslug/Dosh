import { useState, type FormEvent } from 'react';
import { api, errorText } from '../../api';
import type { ScheduledItem, ScheduledItemRequest } from '../../api/types';
import { blankScheduleForm, describeSchedule, formFromSchedule, scheduleFromForm, type ScheduleForm } from '../../budget/schedule';
import { today } from '../../clock';
import { dayText, toIso } from '../../dates';
import { L } from '../../labels';
import { centsToEntry, formatMoney, parseAmountEntry } from '../../money';
import { useAccounts, useInvalidatePlan, useScheduledItems } from '../../queries';
import { Dialog } from '../../ui/Dialog';
import { useToast } from '../../ui/Toast';
import { Field, ScheduleFields } from './ScheduleFields';

function PayForm({ budgetId, item, onDone }: { budgetId: string; item: ScheduledItem | null; onDone: () => void }) {
  const { data: accounts = [] } = useAccounts(budgetId);
  const [name, setName] = useState(item?.name ?? '');
  const [amount, setAmount] = useState(item ? centsToEntry(item.amountCents) : '');
  const [accountId, setAccountId] = useState(item?.accountId ?? '');
  const [active, setActive] = useState(item?.isActive ?? true);
  const [form, setForm] = useState<ScheduleForm>(() => (item ? formFromSchedule(item.schedule, item.startDate) : blankScheduleForm(toIso(today()))));
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const invalidate = useInvalidatePlan();
  const toast = useToast();
  const cash = accounts.filter((a) => a.group === 'cash' && (!a.isClosed || a.id === accountId));

  async function save(e: FormEvent) {
    e.preventDefault();
    if (busy) return;
    setError('');
    const cents = parseAmountEntry(amount, 0);
    if (!name.trim()) return setError('Say who or what pays it, such as a name or an employer.');
    if (cents === null || cents < 0) return setError('Enter the amount of each pay.');
    const built = scheduleFromForm(form);
    if ('error' in built) return setError(built.error);
    const body: ScheduledItemRequest = {
      kind: 'pay', name: name.trim(), amountCents: cents, categoryId: null, accountId: accountId || null,
      startDate: form.startDate, schedule: built.schedule, isActive: active,
    };
    setBusy(true);
    try {
      const b = api.forBudget(budgetId);
      if (item) await b.updateScheduledItem(item.id, body); else await b.createScheduledItem(body);
      await invalidate(budgetId);
      toast(`${body.name} saved`);
      onDone();
    } catch (err) {
      setError(errorText(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form onSubmit={(e) => void save(e)} className="subform">
      <h3>{item ? `Edit ${item.name}` : 'Add a pay'}</h3>
      <div className="two">
        <Field id="pf-name" label="Who or what pays it">
          <input id="pf-name" value={name} onChange={(e) => setName(e.target.value)} placeholder="For example, Alex" />
        </Field>
        <Field id="pf-amount" label="Amount each time">
          <input id="pf-amount" inputMode="decimal" placeholder="0.00" value={amount} onChange={(e) => setAmount(e.target.value)} />
        </Field>
      </div>
      <Field id="pf-account" label="Paid into (optional)">
        <select id="pf-account" value={accountId} onChange={(e) => setAccountId(e.target.value)}>
          <option value="">Not set</option>
          {cash.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
        </select>
      </Field>
      <p className="note">A pay is matched to money coming in on that account whose payee or note contains its name.</p>
      <ScheduleFields budgetId={budgetId} idPrefix="pf" form={form} onChange={setForm} nextDue={item?.nextDue} />
      <label className="check"><input type="checkbox" checked={active} onChange={(e) => setActive(e.target.checked)} /> Active</label>
      {error && <p className="err" role="alert">{error}</p>}
      <div className="btnrow">
        <button className="btn blue" type="submit" disabled={busy}>{item ? 'Save pay' : 'Add pay'}</button>
        <button className="btn ghost" type="button" onClick={onDone}>Cancel</button>
      </div>
    </form>
  );
}

/** Income schedules: list, add, edit, delete (brief 6.3). `budgetId` is the budget whose figures are on screen. */
export function PayDialog({ budgetId, onClose }: { budgetId: string; onClose: () => void }) {
  const { data: items } = useScheduledItems(budgetId);
  const [editing, setEditing] = useState<ScheduledItem | 'new' | null>(null);
  const [confirm, setConfirm] = useState<string | null>(null);
  const [error, setError] = useState('');
  const invalidate = useInvalidatePlan();
  const toast = useToast();
  const pays = (items ?? []).filter((i) => i.kind === 'pay');

  async function remove(p: ScheduledItem) {
    setError('');
    try {
      await api.forBudget(budgetId).deleteScheduledItem(p.id);
      await invalidate(budgetId);
      toast(`${p.name} deleted`);
      setConfirm(null);
    } catch (e) {
      setError(errorText(e));
    }
  }

  return (
    <Dialog label={L.pay} onClose={onClose}>
      <h2>{L.pay}</h2>
      <p className="note">Each income stream with its own schedule. Pay feeds the Now figures, the weeks until pay and the Plan totals.</p>
      {!items && <p aria-busy="true">Loading</p>}
      {items && !pays.length && <p className="note">No pay set up yet.</p>}
      {pays.length > 0 && (
        <ul className="mlist">
          {pays.map((p) => (
            <li key={p.id}>
              <span className="mmain"><b>{p.name}</b><small>{describeSchedule(p.schedule)}. {p.nextDue ? `Next ${dayText(p.nextDue)}` : 'Not active'}</small></span>
              <span className="mamt">{formatMoney(p.amountCents)}</span>
              <span className="acts">
                {confirm === p.id ? (
                  <>
                    <span role="alert">Delete {p.name}?</span>
                    <button type="button" className="btn sm" onClick={() => void remove(p)}>Yes, delete</button>
                    <button type="button" className="btn ghost sm" onClick={() => setConfirm(null)}>Keep</button>
                  </>
                ) : (
                  <>
                    <button type="button" className="btn ghost sm" onClick={() => setEditing(p)} aria-label={`Edit ${p.name}`}>Edit</button>
                    <button type="button" className="btn ghost sm" onClick={() => setConfirm(p.id)} aria-label={`Delete ${p.name}`}>Delete</button>
                  </>
                )}
              </span>
            </li>
          ))}
        </ul>
      )}
      {error && <p className="err" role="alert">{error}</p>}
      {editing ? (
        <PayForm key={editing === 'new' ? 'new' : editing.id} budgetId={budgetId} item={editing === 'new' ? null : editing} onDone={() => setEditing(null)} />
      ) : (
        <div className="btnrow">
          <button type="button" className="btn blue" onClick={() => setEditing('new')}>Add a pay</button>
          <button type="button" className="btn ghost" onClick={onClose}>Close</button>
        </div>
      )}
    </Dialog>
  );
}
