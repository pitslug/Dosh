import { useId, useState, type FormEvent } from 'react';
import { api, errorText } from '../../api';
import type { BudgetCategory, NeedMode, Priority, ScheduledItem, ScheduledItemRequest } from '../../api/types';
import { isLoansOwnSchedule, loanNeedWarnings } from '../../budget/logic';
import { blankScheduleForm, describeSchedule, formFromSchedule, scheduleFromForm, type ScheduleForm } from '../../budget/schedule';
import { today } from '../../clock';
import { dayMonth, toIso } from '../../dates';
import { L, PRIORITY_OPTION } from '../../labels';
import { centsToEntry, parseAmountEntry } from '../../money';
import { useQuery } from '@tanstack/react-query';
import { keys, useAccounts, useInvalidatePlan } from '../../queries';
import { Dialog } from '../../ui/Dialog';
import { useToast } from '../../ui/Toast';
import { Field, ScheduleFields } from './ScheduleFields';

type Kind = 'none' | 'weekly' | 'fortnightly' | 'monthly' | 'bill';

const KIND_TEXT: Record<Kind, string> = {
  none: 'Nothing', weekly: 'An amount each week', fortnightly: 'An amount each fortnight', monthly: 'An amount each month', bill: 'An amount by a date',
};
const AMOUNT_LABEL = { weekly: 'Amount a week', fortnightly: 'Amount a fortnight', monthly: 'Amount a month' } as const;

/** The two ways a need treats money left over, in the owner's words. */
const MODE_LABEL: Record<NeedMode, string> = { topUp: 'Top up to this amount', setAside: 'Set aside this much every time' };
const MODE_HINT: Record<'month' | 'cycle', Record<NeedMode, string>> = {
  month: { topUp: 'Money left over from last month counts towards it.', setAside: 'Adds the full amount whatever is left over. Builds a balance.' },
  // A need by a date (docs/SPEC.md 4.15): judged by what is assigned in each cycle of its dates.
  cycle: { topUp: 'Money left over when a new cycle starts counts towards it.', setAside: 'Asks for the full amount every cycle, whatever is left over.' },
};
const MODES: readonly NeedMode[] = ['topUp', 'setAside'];

/**
 * "Set Needs" for a leaf category: nothing, a weekly, fortnightly or
 * monthly amount, or an amount by a date with its schedule. A category has one need, so
 * switching kinds removes the old one first (the server refuses a second).
 */
export function NeedDialog({ budgetId, category: c, onClose }: { budgetId: string; category: BudgetCategory; onClose: () => void }) {
  // Only a need by a date reads its scheduled item. Whether the category has one is the budget read's `need.kind`; with
  // any other need, or none, there is no stored item to show, so the window opens at once.
  if (c.need?.kind !== 'bill') return <NeedForm budgetId={budgetId} category={c} bill={undefined} onClose={onClose} />;
  return <StoredBill budgetId={budgetId} category={c} scheduledItemId={c.need.scheduledItemId} onClose={onClose} />;
}

/**
 * A need by a date: the scheduled items are read afresh when the window opens, and the form is drawn only from THAT read,
 * never from a list cached earlier (one read before the need existed would open a blank form, and Save would then overwrite
 * the stored item). A failed read shows the server's words with Try again.
 */
function StoredBill({ budgetId, category: c, scheduledItemId, onClose }: { budgetId: string; category: BudgetCategory; scheduledItemId: string | null; onClose: () => void }) {
  // A key of this opening's own, so no list cached before it opened can answer it; dropped when the window closes.
  const opening = useId();
  const read = useQuery({ queryKey: keys.scheduledFresh(budgetId, opening), queryFn: () => api.forBudget(budgetId).listScheduledItems(), gcTime: 0, staleTime: Infinity });
  if (read.isPending || (read.isError && read.isFetching)) {
    return (
      <Dialog label={`What ${c.name} needs`} onClose={onClose}>
        <h2>What {c.name} needs</h2>
        <p aria-busy="true">Loading…</p>
        <div className="btnrow"><button className="btn ghost" type="button" onClick={onClose}>Cancel</button></div>
      </Dialog>
    );
  }
  if (read.isError) {
    return (
      <Dialog label={`What ${c.name} needs`} onClose={onClose}>
        <h2>What {c.name} needs</h2>
        <p className="err" role="alert">{errorText(read.error)}</p>
        <div className="btnrow">
          <button className="btn blue" type="button" onClick={() => void read.refetch()}>Try again</button>
          <button className="btn ghost" type="button" onClick={onClose}>Cancel</button>
        </div>
      </Dialog>
    );
  }
  const bill = read.data?.find((i) => i.id === scheduledItemId);
  // Keyed on the stored item, so the form never holds state filled for another item or for none.
  return <NeedForm key={bill?.id ?? 'none'} budgetId={budgetId} category={c} bill={bill} onClose={onClose} />;
}

function NeedForm({ budgetId, category: c, bill, onClose }: { budgetId: string; category: BudgetCategory; bill: ScheduledItem | undefined; onClose: () => void }) {
  const { data: accounts = [] } = useAccounts(budgetId);
  const start = toIso(today());
  // The monthly buffer's need is the read's own, never stored (SPEC 4.9): the category has none to edit.
  const stored = c.need?.kind === 'buffer' ? null : c.need;
  const [kind, setKind] = useState<Kind>(stored && stored.kind !== 'buffer' ? stored.kind : 'none');
  const [amount, setAmount] = useState(stored ? centsToEntry(stored.amountCents) : '');
  const [mode, setMode] = useState<NeedMode>(c.need?.mode ?? 'topUp');
  const [priority, setPriority] = useState<Priority>(c.priority);
  const [name, setName] = useState(bill?.name ?? c.name);
  const [active, setActive] = useState(bill?.isActive ?? true);
  const [form, setForm] = useState<ScheduleForm>(() => (bill ? formFromSchedule(bill.schedule, bill.startDate) : blankScheduleForm(start)));
  // The form the stored need by a date opened with: when the schedule is left as it was, the stored schedule and start
  // date are sent back exactly, never rebuilt from the form.
  const [opened] = useState<ScheduleForm>(form);
  // Every N weeks is offered only to a need by a date stored that way, until the person chooses another repeat.
  const [leftWeeks, setLeftWeeks] = useState(false);
  const offerWeeks = bill?.schedule.pattern === 'everyNWeeks' && !leftWeeks;
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  // The warnings the owner has already been shown for exactly this choice; saving again goes ahead.
  const [warned, setWarned] = useState('');
  const [warnings, setWarnings] = useState<string[]>([]);
  const toast = useToast();
  const invalidate = useInvalidatePlan();
  const billAllowed = c.kind !== 'cardPayment';
  const loan = c.kind === 'loanPayment' ? accounts.find((a) => a.paymentCategoryId === c.id)?.loan : undefined;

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
      if (!name.trim()) return setError('Give it a name, such as who it is paid to.');
      const unchanged = bill && JSON.stringify(opened) === JSON.stringify(form);
      request = {
        kind: 'bill', name: name.trim(), amountCents: cents ?? 0, categoryId: c.id,
        startDate: unchanged ? bill.startDate : form.startDate, schedule: unchanged ? bill.schedule : built.schedule, isActive: active, mode,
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
        await b.setNeed(c.id, kind === 'weekly' || kind === 'fortnightly' || kind === 'monthly' ? { kind, amountCents: cents ?? 0, mode } : null);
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
        {kind === 'fortnightly' && <p className="note">Each month needs half this amount for every week the month holds, counted by the weekday in Settings.</p>}
        {kind !== 'none' && kind !== 'bill' && (
          <Field id="nd-amount" label={AMOUNT_LABEL[kind]}>
            <input id="nd-amount" inputMode="decimal" placeholder="0.00" value={amount} onChange={(e) => setAmount(e.target.value)} />
          </Field>
        )}
        {kind === 'bill' && (
          <div className="two">
            <Field id="nd-name" label="Paid to">
              <input id="nd-name" value={name} onChange={(e) => setName(e.target.value)} />
            </Field>
            <Field id="nd-amount" label="Amount each time">
              <input id="nd-amount" inputMode="decimal" placeholder="0.00" value={amount} onChange={(e) => setAmount(e.target.value)} />
            </Field>
          </div>
        )}
        {kind !== 'none' && (
          <fieldset className="modes">
            <legend>{kind === 'bill' ? 'Money left over' : 'Money left over from last month'}</legend>
            {MODES.map((m) => (
              <label key={m} className="check">
                <input type="radio" name="nd-mode" value={m} checked={mode === m} onChange={() => setMode(m)} aria-describedby={`nd-mode-${m}`} />
                <span><b>{MODE_LABEL[m]}</b><small id={`nd-mode-${m}`}>{MODE_HINT[kind === 'bill' ? 'cycle' : 'month'][m]}</small></span>
              </label>
            ))}
          </fieldset>
        )}
        {kind === 'bill' && (
          <>
            <ScheduleFields budgetId={budgetId} idPrefix="nd" form={form} nextDue={bill?.nextDue} offerWeeks={offerWeeks}
              patternNote="For something every week or fortnight, use an amount each week or fortnight."
              onChange={(next) => { if (form.choice === 'weeks' && next.choice !== 'weeks') setLeftWeeks(true); setForm(next); }} />
            {bill && (
              <p className="note">
                Saved: {describeSchedule(bill.schedule)}.{bill.nextDue ? ` Next due ${dayMonth(bill.nextDue)}.` : ''}
              </p>
            )}
            <label className="check"><input type="checkbox" checked={active} onChange={(e) => setActive(e.target.checked)} /> Active (an inactive need asks for nothing)</label>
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
