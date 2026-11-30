import { useState, type FormEvent } from 'react';
import { api, errorText } from '../../api';
import type { BudgetCategory, NeedMode, Priority, ScheduledItem, ScheduledItemRequest } from '../../api/types';
import { isLoansOwnSchedule, loanNeedWarnings } from '../../budget/logic';
import { blankScheduleForm, describeSchedule, formFromSchedule, scheduleFromForm, type ScheduleForm } from '../../budget/schedule';
import { today } from '../../clock';
import { dayText, toIso } from '../../dates';
import { L, PRIORITY_OPTION } from '../../labels';
import { centsToEntry, parseAmountEntry } from '../../money';
import { useAccounts, useInvalidatePlan, useScheduledItems } from '../../queries';
import { Dialog } from '../../ui/Dialog';
import { useToast } from '../../ui/Toast';
import { Field, ScheduleFields } from './ScheduleFields';

type Kind = 'none' | 'weekly' | 'monthly' | 'bill';

const KIND_TEXT: Record<Kind, string> = { none: 'Nothing', weekly: 'An amount each week', monthly: 'An amount each month', bill: 'A bill' };

/** The two ways a weekly or monthly amount treats last month's left-over, in the owner's words. */
const MODES: readonly { value: NeedMode; label: string; hint: string }[] = [
  { value: 'topUp', label: 'Top up to this amount', hint: 'Money left over from last month counts towards it.' },
  { value: 'setAside', label: 'Set aside this much every time', hint: 'Adds the full amount whatever is left over. Builds a balance.' },
];

/**
 * "Set what this needs" for a leaf category: nothing, a weekly or monthly
 * amount, or a bill with its schedule. A category has one need, so switching
 * kinds removes the old one first (the server refuses a second).
 */
export function NeedDialog({ budgetId, category: c, onClose }: { budgetId: string; category: BudgetCategory; onClose: () => void }) {
  const { data: items = [] } = useScheduledItems(budgetId);
  const { data: accounts = [] } = useAccounts(budgetId);
  const bill: ScheduledItem | undefined = c.need?.kind === 'bill' ? items.find((i) => i.id === c.need?.scheduledItemId) : undefined;
  const start = toIso(today());
  const [kind, setKind] = useState<Kind>(c.need?.kind ?? 'none');
  const [amount, setAmount] = useState(c.need ? centsToEntry(c.need.amountCents) : '');
  const [mode, setMode] = useState<NeedMode>(c.need?.mode ?? 'topUp');
  const [priority, setPriority] = useState<Priority>(c.priority);
  const [name, setName] = useState(bill?.name ?? c.name);
  const [accountId, setAccountId] = useState(bill?.accountId ?? '');
  const [active, setActive] = useState(bill?.isActive ?? true);
  const [form, setForm] = useState<ScheduleForm>(() => (bill ? formFromSchedule(bill.schedule, bill.startDate) : blankScheduleForm(start)));
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  // The warnings the owner has already been shown for exactly this choice; saving again goes ahead.
  const [warned, setWarned] = useState('');
  const [warnings, setWarnings] = useState<string[]>([]);
  const toast = useToast();
  const invalidate = useInvalidatePlan();
  const billAllowed = c.kind !== 'cardPayment';
  const loan = c.kind === 'loanPayment' ? accounts.find((a) => a.paymentCategoryId === c.id)?.loan : undefined;
  const payFrom = accounts.filter((a) => (a.group === 'cash' || a.group === 'credit') && (!a.isClosed || a.id === accountId));

  async function save(e: FormEvent) {
    e.preventDefault();
    if (busy) return;
    setError('');
    const cents = kind === 'none' ? 0 : parseAmountEntry(amount || '', 0);
    if (kind !== 'none' && (cents === null || cents < 0)) return setError('Enter the amount, such as 80 or 400.00.');
    let request: ScheduledItemRequest | null = null;
    if (kind === 'bill') {
      const built = scheduleFromForm(form);
      if ('error' in built) return setError(built.error);
      if (!name.trim()) return setError('Give the bill a name, such as who it is paid to.');
      request = {
        kind: 'bill', name: name.trim(), amountCents: cents ?? 0, categoryId: c.id, accountId: accountId || null,
        startDate: form.startDate, schedule: built.schedule, isActive: active,
      };
    }
    // A loan's repayment can be lowered or removed, but only after a warning (brief 5.6).
    const found = loan ? loanNeedWarnings({ kind, amountCents: cents ?? 0, active, priority, scheduleChanged: !!request && !isLoansOwnSchedule(request.schedule, loan.frequency) }, loan.repaymentCents) : [];
    setWarnings(found);
    const shown = found.join(' | ');
    if (found.length && shown !== warned) return setWarned(shown);
    setBusy(true);
    const b = api.forBudget(budgetId);
    try {
      if (request) {
        if (bill) await b.updateScheduledItem(bill.id, request);
        else {
          if (c.need) await b.setNeed(c.id, null);
          await b.createScheduledItem(request);
        }
      } else {
        if (bill) await b.deleteScheduledItem(bill.id);
        await b.setNeed(c.id, kind === 'weekly' || kind === 'monthly' ? { kind, amountCents: cents ?? 0, mode } : null);
      }
      // Priority is a separate request. If it fails, the server's message shows and the dialog stays open.
      if (kind !== 'none' && priority !== c.priority) await b.updateCategory(c.id, { priority });
      await invalidate(budgetId);
      toast(`${c.name}: ${kind === 'none' ? 'needs nothing now' : 'saved'}`);
      onClose();
    } catch (err) {
      setError(errorText(err));
      await invalidate(budgetId);
    } finally {
      setBusy(false);
    }
  }

  return (
    <Dialog label={`What ${c.name} needs`} onClose={onClose}>
      <form onSubmit={(e) => void save(e)} style={{ display: 'contents' }}>
        <h2>What {c.name} needs</h2>
        <Field id="nd-kind" label={L.needed}>
          <select id="nd-kind" value={kind} onChange={(e) => setKind(e.target.value as Kind)}>
            {(Object.keys(KIND_TEXT) as Kind[]).filter((k) => k !== 'bill' || billAllowed).map((k) => <option key={k} value={k}>{KIND_TEXT[k]}</option>)}
          </select>
        </Field>
        {kind !== 'none' && (
          <Field id="nd-priority" label="If money is short">
            <select id="nd-priority" value={priority} onChange={(e) => setPriority(e.target.value as Priority)}>
              {(Object.keys(PRIORITY_OPTION) as Priority[]).map((p) => <option key={p} value={p}>{PRIORITY_OPTION[p]}</option>)}
            </select>
          </Field>
        )}
        {kind === 'weekly' && <p className="note">Each month needs this amount for every week the month holds, counted by the weekday in Settings.</p>}
        {kind !== 'none' && kind !== 'bill' && (
          <Field id="nd-amount" label={kind === 'weekly' ? 'Amount a week' : 'Amount a month'}>
            <input id="nd-amount" inputMode="decimal" placeholder="0.00" value={amount} onChange={(e) => setAmount(e.target.value)} />
          </Field>
        )}
        {(kind === 'weekly' || kind === 'monthly') && (
          <fieldset className="modes">
            <legend>Money left over from last month</legend>
            {MODES.map((m) => (
              <label key={m.value} className="check">
                <input type="radio" name="nd-mode" value={m.value} checked={mode === m.value} onChange={() => setMode(m.value)} aria-describedby={`nd-mode-${m.value}`} />
                <span><b>{m.label}</b><small id={`nd-mode-${m.value}`}>{m.hint}</small></span>
              </label>
            ))}
          </fieldset>
        )}
        {kind === 'bill' && (
          <>
            <div className="two">
              <Field id="nd-name" label="Paid to">
                <input id="nd-name" value={name} onChange={(e) => setName(e.target.value)} />
              </Field>
              <Field id="nd-amount" label="Amount each time">
                <input id="nd-amount" inputMode="decimal" placeholder="0.00" value={amount} onChange={(e) => setAmount(e.target.value)} />
              </Field>
            </div>
            <Field id="nd-account" label="Usually paid from (optional)">
              <select id="nd-account" value={accountId} onChange={(e) => setAccountId(e.target.value)}>
                <option value="">Any account</option>
                {payFrom.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
              </select>
            </Field>
            <ScheduleFields budgetId={budgetId} idPrefix="nd" form={form} onChange={setForm} nextDue={bill?.nextDue} />
            {bill && (
              <p className="note">
                Saved: {describeSchedule(bill.schedule)}.{bill.nextDue ? ` Next due ${dayText(bill.nextDue)}.` : ''}
                {c.bill?.paidThrough ? ` Paid up to ${dayText(c.bill.paidThrough)}.` : ''}
              </p>
            )}
            <label className="check"><input type="checkbox" checked={active} onChange={(e) => setActive(e.target.checked)} /> Active (an inactive bill asks for nothing)</label>
          </>
        )}
        {error && <p className="err" role="alert">{error}</p>}
        {warnings.length > 0 && (
          <div className="warnbox" role="alert">
            {warnings.map((w) => <p key={w}>{w}</p>)}
          </div>
        )}
        <div className="btnrow">
          <button className="btn blue" type="submit" disabled={busy}>{warnings.length > 0 ? 'Save anyway' : 'Save'}</button>
          <button className="btn ghost" type="button" onClick={onClose}>Cancel</button>
        </div>
      </form>
    </Dialog>
  );
}
