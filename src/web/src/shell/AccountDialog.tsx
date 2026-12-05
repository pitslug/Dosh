import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { useNavigate } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../api';
import type { Account, AccountGroup, CreateAccountRequest, LoanFrequency, LoanTermsRequest, TrackingKind, UpdateAccountRequest } from '../api/types';
import { ACCOUNT_KIND_OPTIONS, LOAN_FREQUENCY_LABEL } from '../labels';
import { centsToEntry, formatMoney, parseAmountEntry } from '../money';
import { keys, refreshAfterWrite, useAccounts } from '../queries';
import { accountPath } from '../budgets/paths';
import { useBudgetId } from '../budgets/scope';
import { today } from '../clock';
import { toIso } from '../dates';
import { Dialog } from '../ui/Dialog';
import { loanTermsBody, openingCents } from './accountForm';
import { useToast } from '../ui/Toast';

/**
 * Adding goes to the budget named in the navigation bar (from GET /budgets, the data on screen); editing goes to the
 * account's own budget, from the server's answer (SPEC 4.10).
 */
export type DialogTarget = { mode: 'add'; budgetId: string } | { mode: 'edit'; id: string };

type Kind = (typeof ACCOUNT_KIND_OPTIONS)[number]['value'];
const TRACKING: readonly string[] = ['property', 'super', 'investment', 'other'];
const groupOf = (k: Kind): AccountGroup => (TRACKING.includes(k) ? 'tracking' : (k as AccountGroup));
const kindOf = (a: Account): Kind => (a.group === 'tracking' ? a.trackingKind ?? 'property' : a.group);

interface Form {
  name: string; kind: Kind; amount: string; asAt: string;
  rate: string; rateFrom: string; repay: string; every: LoanFrequency; nextDue: string; offset: string;
  inCredit: boolean;
}

function initialForm(account: Account | undefined): Form {
  const loan = account?.loan;
  // Basis points read like cents: 550 -> "5.50".
  const rate = loan && loan.rateBasisPoints !== null ? centsToEntry(loan.rateBasisPoints) : '';
  return {
    name: account?.name ?? '', kind: account ? kindOf(account) : 'cash', amount: '', asAt: toIso(today()),
    rate, rateFrom: '', repay: loan ? centsToEntry(loan.repaymentCents) : '', every: loan?.frequency ?? 'monthly',
    nextDue: loan?.nextDue ?? '', offset: loan?.offsetAccountId ?? '', inCredit: false,
  };
}

function Input({ id, label, value, onChange, type = 'text', placeholder, inputMode, readOnly }: {
  id: string; label: string; value: string; onChange: (v: string) => void; type?: string; placeholder?: string; inputMode?: 'decimal'; readOnly?: boolean;
}) {
  return (
    <div className="field sm">
      <label htmlFor={id}>{label}</label>
      <input id={id} type={type} value={value} placeholder={placeholder} inputMode={inputMode} readOnly={readOnly} onChange={(e) => onChange(e.target.value)} />
    </div>
  );
}
const Two = ({ children }: { children: ReactNode }) => <div className="two">{children}</div>;

export function AccountDialog({ target, onClose }: { target: DialogTarget; onClose: () => void }) {
  const { data: accounts = [] } = useAccounts(useBudgetId());
  const account = target.mode === 'edit' ? accounts.find((a) => a.id === target.id) : undefined;
  const budgetId = account?.budgetId ?? (target.mode === 'add' ? target.budgetId : '');
  const b = api.forBudget(budgetId);
  const [f, setF] = useState<Form>(() => initialForm(account));
  const [initial] = useState<Form>(() => initialForm(account));
  const [busy, setBusy] = useState(false);
  const qc = useQueryClient();
  const toast = useToast();
  const navigate = useNavigate();
  // A save that answers after the dialog has gone (the person switched budget meanwhile) must not move the page.
  const mounted = useRef(true);
  useEffect(() => { mounted.current = true; return () => { mounted.current = false; }; }, []);
  const set = <K extends keyof Form>(k: K) => (v: Form[K]) => setF((prev) => ({ ...prev, [k]: v }));

  if (target.mode === 'edit' && !account) return null;
  const isNew = !account;
  const group = groupOf(f.kind);
  const locked = !!account?.hasTransactions;

  /**
   * The loan terms to send: none for another kind, and none when editing a loan whose terms were not touched. The next
   * repayment goes only when the owner edited it, or with a loan's first terms (`loanTermsBody`).
   */
  function loanTerms(): LoanTermsRequest | null | 'invalid' {
    if (group !== 'loan') return null;
    return loanTermsBody(initial, f, !!account?.loan);
  }
  // A loan with terms and no repayment need by a date has no next repayment: nothing holds one, so the box is read-only.
  const noRepaymentDate = !!account?.loan && account.loan.nextDue === null;

  async function run(action: () => Promise<Account>, done: (a: Account) => string) {
    setBusy(true);
    try {
      const a = await action();
      // Through the shared refresh after a write, registers included: a new account's starting balance, or a closed
      // account's rows, change All accounts.
      await refreshAfterWrite(qc, a.budgetId, [keys.accounts(a.budgetId), keys.categories(a.budgetId), keys.budgetAll(a.budgetId), keys.registerAll(a.budgetId)]);
      toast(done(a));
      onClose();
      if (isNew && mounted.current) navigate(accountPath(a.budgetId, a.id));
    } catch (e) {
      toast(errorText(e));
    } finally {
      setBusy(false);
    }
  }

  function save(e: FormEvent) {
    e.preventDefault();
    if (busy) return;
    const name = f.name.trim();
    if (!name) return toast('Give the account a name');
    const loan = loanTerms();
    if (loan === 'invalid') return toast('Enter the rate, the repayment and the next repayment date');
    const trackingKind = group === 'tracking' ? (f.kind as TrackingKind) : undefined;
    if (isNew) {
      const cents = parseAmountEntry(f.amount || '0', 0);
      if (cents === null) return toast('Could not read that amount');
      if (!f.asAt) return toast('Enter the date the figure is as at');
      const body: CreateAccountRequest = { name, group, openingCents: openingCents(group, cents, f.inCredit), asAt: f.asAt, ...(trackingKind ? { trackingKind } : {}), ...(loan ? { loan } : {}) };
      void run(() => b.createAccount(body), (a) => `${a.name} added`);
    } else {
      const body: UpdateAccountRequest = { name };
      if (!locked && groupOf(kindOf(account)) !== group) body.group = group;
      if (!locked && trackingKind) body.trackingKind = trackingKind;
      if (loan) {
        body.loan = loan;
        if (account.loan && loan.rateBasisPoints !== account.loan.rateBasisPoints && f.rateFrom) body.rateFrom = f.rateFrom;
      }
      if (loan && account.loan && loan.rateBasisPoints !== account.loan.rateBasisPoints && !f.rateFrom) return toast('Say which date the new rate applies from');
      void run(() => b.updateAccount(account.id, body), (a) => `${a.name} saved`);
    }
  }

  function closeOrReopen() {
    if (!account) return;
    void run(() => (account.isClosed ? b.reopenAccount(account.id) : b.closeAccount(account.id)), (a) => `${a.name} ${a.isClosed ? 'closed' : 'reopened'}`);
  }

  const amountLabel = group === 'cash' ? 'Balance today' : group === 'credit' ? (f.inCredit ? 'Amount in credit' : 'Amount owing') : group === 'loan' ? 'Amount owing today' : 'Value today';
  const offsets = accounts.filter((a) => a.group === 'cash' && !a.isClosed);

  return (
    <Dialog label={isNew ? 'Add an account' : `Edit ${account.name}`} onClose={onClose}>
      <form onSubmit={save} style={{ display: 'contents' }}>
        <h2>{isNew ? 'Add an account' : 'Edit account'}</h2>
        <Input id="af-name" label="Name" value={f.name} onChange={set('name')} placeholder="For example, Everyday" />
        <div className="field sm">
          <label htmlFor="af-kind">Kind of account</label>
          <select id="af-kind" value={f.kind} disabled={locked} onChange={(e) => set('kind')(e.target.value as Kind)}>
            {['In the budget', 'Tracking only'].map((section) => (
              <optgroup key={section} label={section}>
                {ACCOUNT_KIND_OPTIONS.filter((k) => k.section === section).map((k) => <option key={k.value} value={k.value}>{k.label}</option>)}
              </optgroup>
            ))}
          </select>
        </div>
        {locked && <p className="note">The kind cannot change once the account has transactions.</p>}

        {isNew ? (
          <>
            <Two>
              <Input id="af-amount" label={amountLabel} value={f.amount} onChange={set('amount')} placeholder="0.00" inputMode="decimal" />
              <Input id="af-asAt" label="As at" type="date" value={f.asAt} onChange={set('asAt')} />
            </Two>
            {group === 'credit' && (
              <label className="check"><input type="checkbox" checked={f.inCredit} onChange={(e) => set('inCredit')(e.target.checked)} /> The card is in credit (the bank owes you)</label>
            )}
            <p className="note">{group === 'tracking'
              ? 'Saved as the first valuation. You update the value from time to time; it is never part of the budget.'
              : 'Saved as a starting transaction on that date, so the balance always comes from transactions.'}</p>
          </>
        ) : (
          <p className="note">{group === 'tracking'
            ? `Valued at ${formatMoney(account.balanceCents)}. Add a new valuation from the account page.`
            : `Balance ${formatMoney(account.balanceCents)}. It comes from the transactions, so it is not edited here. If it is wrong, reconcile the account.`}</p>
        )}

        {group === 'credit' && <p className="note">{isNew ? 'Creates' : 'Has'} a payment category in the budget, named after the card. Spending on the card moves money into it.</p>}
        {group === 'loan' && (
          <>
            <Two>
              <Input id="af-rate" label="Interest rate, % a year" value={f.rate} onChange={set('rate')} placeholder="0.00" inputMode="decimal" />
              {!isNew && <Input id="af-rateFrom" label="Rate applies from" type="date" value={f.rateFrom} onChange={set('rateFrom')} />}
            </Two>
            <Two>
              <Input id="af-repay" label="Repayment" value={f.repay} onChange={set('repay')} placeholder="0.00" inputMode="decimal" />
              <div className="field sm">
                <label htmlFor="af-every">How often</label>
                <select id="af-every" value={f.every} onChange={(e) => set('every')(e.target.value as LoanFrequency)}>
                  {(Object.keys(LOAN_FREQUENCY_LABEL) as LoanFrequency[]).map((k) => <option key={k} value={k}>{LOAN_FREQUENCY_LABEL[k]}</option>)}
                </select>
              </div>
            </Two>
            <Two>
              <Input id="af-nextDue" label="Next repayment" type="date" value={f.nextDue} onChange={set('nextDue')} readOnly={noRepaymentDate} />
              <div className="field sm">
                <label htmlFor="af-offset">Linked offset account</label>
                <select id="af-offset" value={f.offset} onChange={(e) => set('offset')(e.target.value)}>
                  <option value="">None</option>
                  {offsets.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
                </select>
              </div>
            </Two>
            {noRepaymentDate && <p className="note">{account.name} has no repayment need by a date, so it has no next repayment. Give its category a need by a date on the budget page.</p>}
            <p className="note">{isNew ? 'Creates' : 'Has'} a payment category in the budget. Each repayment splits into interest and principal using the rate.{isNew ? '' : ' Changing the rate keeps the old rate for earlier repayments.'}</p>
          </>
        )}

        {!isNew && group !== 'tracking' && account.balanceCents !== 0 && !account.isClosed && (
          <p className="note">An account closes once its balance is zero. It is hidden, not deleted, so its history stays.</p>
        )}
        <div className="btnrow">
          <button className="btn blue" type="submit" disabled={busy}>{isNew ? 'Add account' : 'Save changes'}</button>
          <button className="btn ghost" type="button" onClick={onClose}>Cancel</button>
          <span style={{ marginLeft: 'auto' }}>
            {!isNew && (account.isClosed
              ? <button className="btn ghost" type="button" disabled={busy} onClick={closeOrReopen}>Reopen account</button>
              : <button className="btn ghost" type="button" disabled={busy || (group !== 'tracking' && account.balanceCents !== 0)}
                  title={group !== 'tracking' && account.balanceCents !== 0 ? 'Bring the balance to zero first' : undefined} onClick={closeOrReopen}>Close account</button>)}
          </span>
        </div>
      </form>
    </Dialog>
  );
}
