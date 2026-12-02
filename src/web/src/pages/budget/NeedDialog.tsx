import { useEffect, useState, type FormEvent } from 'react';
import { api, errorText } from '../../api';
import type { BudgetCategory, NeedMode, Priority, ScheduledItem, ScheduledItemRequest } from '../../api/types';
import { isLoansOwnSchedule, loanNeedWarnings } from '../../budget/logic';
import { blankScheduleForm, describeSchedule, formFromSchedule, scheduleFromForm, type ScheduleForm } from '../../budget/schedule';
import { today } from '../../clock';
import { dayMonth, toIso } from '../../dates';
import { L, PRIORITY_OPTION } from '../../labels';
import { centsToEntry, parseAmountEntry } from '../../money';
import { useAccounts, useInvalidatePlan } from '../../queries';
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
/** What one opening of the window edits, read once when it opens and then held, whatever a refresh brings. */
type Opening = { status: 'loading' } | { status: 'failed'; message: string } | { status: 'ready'; bill: ScheduledItem | undefined };

/**
 * One snapshot per opening (owner's review, 3 December 2026). The category, as the budget read gave it when the window
 * opened, is held; for a need by a date the stored item is read afresh, straight from the server (never a list cached
 * before the window opened), found by category and kind, and held. After that nothing a refresh brings, the window's own
 * save's or anyone's, replaces, remounts or hides the open form. Loading and Try again show only until that first read
 * lands. With any other need, or none, there is no stored item to read, so the form opens at once.
 */
export function NeedDialog({ budgetId, category, onClose }: { budgetId: string; category: BudgetCategory; onClose: () => void }) {
  const [c] = useState(category);
  const byDate = c.need?.kind === 'bill';
  const [opening, setOpening] = useState<Opening>(byDate ? { status: 'loading' } : { status: 'ready', bill: undefined });
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    if (!byDate) return;
    let live = true;
    api.forBudget(budgetId).listScheduledItems().then(
      (items) => { if (live) setOpening({ status: 'ready', bill: items.find((i) => i.categoryId === c.id && i.kind === 'bill') }); },
      (e: unknown) => { if (live) setOpening({ status: 'failed', message: errorText(e) }); },
    );
    return () => { live = false; };
  }, [attempt, budgetId, byDate, c.id]);

  if (opening.status === 'ready') return <NeedForm budgetId={budgetId} category={c} bill={opening.bill} onClose={onClose} />;
  return (
    <Dialog label={`What ${c.name} needs`} onClose={onClose}>
      <h2>What {c.name} needs</h2>
      {opening.status === 'loading' ? <p aria-busy="true">Loading…</p> : <p className="err" role="alert">{opening.message}</p>}
      <div className="btnrow">
        {opening.status === 'failed' && (
          <button className="btn blue" type="button" onClick={() => { setOpening({ status: 'loading' }); setAttempt((n) => n + 1); }}>Try again</button>
        )}
        <button className="btn ghost" type="button" onClick={onClose}>Cancel</button>
      </div>
    </Dialog>
  );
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
  // The stored need by a date as this window's own writes last confirmed it: gone once its save removed it, the server's
  // answer once its save wrote it. What the form says about stored state reads this, never the opening's `bill`.
  const [held, setHeld] = useState(bill);
  const [name, setName] = useState(bill?.name ?? c.name);
  const [active, setActive] = useState(bill?.isActive ?? true);
  const [form, setForm] = useState<ScheduleForm>(() => (bill ? formFromSchedule(bill.schedule, bill.startDate) : blankScheduleForm(start)));
  // The form the stored need by a date opened with: when the schedule is left as it was, the stored schedule and start
  // date are sent back exactly, never rebuilt from the form.
  const [opened] = useState<ScheduleForm>(form);
  // Every N weeks is offered only to a need by a date stored that way, until the person chooses another repeat.
  const [leftWeeks, setLeftWeeks] = useState(false);
  const offerWeeks = held?.schedule.pattern === 'everyNWeeks' && !leftWeeks;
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
      // Left as it opened: the opening item's own schedule and start date, exactly (what opened was built from).
      const unchanged = held && bill && held.id === bill.id && JSON.stringify(opened) === JSON.stringify(form);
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
    let removed = false;
    try {
      if (request) {
        if (held) setHeld(await b.updateScheduledItem(held.id, request));
        else {
          if (c.need) await b.setNeed(c.id, null);
          setHeld(await b.createScheduledItem(request));
        }
      } else {
        if (held) { await b.deleteScheduledItem(held.id); removed = true; setHeld(undefined); }
        await b.setNeed(c.id, kind === 'weekly' || kind === 'fortnightly' || kind === 'monthly' ? { kind, amountCents: cents ?? 0, mode } : null);
      }
      // Priority is a separate request. If it fails, the server's message shows and the dialog stays open.
      if (kind !== 'none' && priority !== c.priority) await b.updateCategory(c.id, { priority });
      await invalidate(budgetId);
      toast(`${c.name}: ${kind === 'none' ? 'needs nothing now' : 'saved'}`);
      onClose();
    } catch (err) {
      // The server's words, and what this save already did that stays done.
      setError(errorText(err) + (removed ? ' The need by a date was removed.' : ''));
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
            <ScheduleFields budgetId={budgetId} idPrefix="nd" form={form} nextDue={held?.nextDue} offerWeeks={offerWeeks}
              patternNote="For something every week or fortnight, use an amount each week or fortnight."
              onChange={(next) => { if (form.choice === 'weeks' && next.choice !== 'weeks') setLeftWeeks(true); setForm(next); }} />
            {held && (
              <p className="note">
                Saved: {describeSchedule(held.schedule)}.{held.nextDue ? ` Next due ${dayMonth(held.nextDue)}.` : ''}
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
