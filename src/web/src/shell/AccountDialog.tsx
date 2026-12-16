import { useEffect, useRef, useState, type FormEvent, type KeyboardEvent, type ReactNode } from 'react';
import { useNavigate } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api, ApiError, errorText } from '../api';
import type { Account, AccountGroup, BankLinkMoved, BankLinkRequest, CreateAccountRequest, LoanFrequency, LoanTermsRequest, TrackingKind, UpdateAccountRequest } from '../api/types';
import { ACCOUNT_GROUP_LABEL, ACCOUNT_KIND_OPTIONS, LOAN_FREQUENCY_LABEL } from '../labels';
import { formatMoney, parseAmountEntry } from '../money';
import { keys, refreshAfterWrite, useAccounts, useBankAccounts, useMe } from '../queries';
import { accountPath } from '../budgets/paths';
import { useBudgetId } from '../budgets/scope';
import { today } from '../clock';
import { longDate, toIso } from '../dates';
import { Dialog } from '../ui/Dialog';
import { InfoTip } from '../ui/InfoTip';
import { loanFields, loanTermsBody, openingCents, type LoanFields } from './accountForm';
import { LoanDetails } from '../loan/LoanDetails';
import { loanLine } from '../loan/rates';
import { useToast } from '../ui/Toast';
import { BankFeedBox, type FeedReturn } from './BankFeedBox';
import { canPull, choiceKey, FEED_NONE, FEED_OWN, firstOfMonth, takesBankFeed } from '../bankFeed/logic';
import { movedOrder } from '../budget/reorder';

/**
 * Adding goes to the budget named in the navigation bar (from GET /budgets, the data on screen); editing goes to the
 * account's own budget, from the server's answer (SPEC 4.10).
 */
export type DialogTarget = { mode: 'add'; budgetId: string; kind?: 'cash' | 'credit' } | { mode: 'edit'; id: string };

type Kind = (typeof ACCOUNT_KIND_OPTIONS)[number]['value'];
const TRACKING: readonly string[] = ['property', 'super', 'investment', 'other'];
const groupOf = (k: Kind): AccountGroup => (TRACKING.includes(k) ? 'tracking' : (k as AccountGroup));
const kindOf = (a: Account): Kind => (a.group === 'tracking' ? a.trackingKind ?? 'property' : a.group);

interface Form extends LoanFields {
  name: string; kind: Kind; amount: string; asAt: string;
  inCredit: boolean;
}

function initialForm(account: Account | undefined, kind?: 'cash' | 'credit'): Form {
  return {
    name: account?.name ?? '', kind: account ? kindOf(account) : kind ?? 'cash', amount: '', asAt: toIso(today()),
    ...loanFields(null), inCredit: false,
  };
}

function Input({ id, label, value, onChange, type = 'text', placeholder, inputMode }: {
  id: string; label: string; value: string; onChange: (v: string) => void; type?: string; placeholder?: string; inputMode?: 'decimal';
}) {
  return (
    <div className="field sm">
      <label htmlFor={id}>{label}</label>
      <input id={id} type={type} value={value} placeholder={placeholder} inputMode={inputMode} onChange={(e) => onChange(e.target.value)} />
    </div>
  );
}
const Two = ({ children }: { children: ReactNode }) => <div className="two">{children}</div>;
/** How long after a connected return an empty bank accounts list is read again. */
const WAIT_FOR_ACCOUNTS_MS = 30_000;
/** The toast after moving a start date earlier, worded only from the server's answer. */
const movedText = (moved: BankLinkMoved): string => moved.added === 0
  ? `No transactions to bring in from ${longDate(moved.link.startDate)}.`
  : `${moved.added} ${moved.added === 1 ? 'transaction' : 'transactions'} brought in from ${longDate(moved.link.startDate)}.`;

/**
 * `feedReturn`: what a return from openfeed said, when this dialog was reopened by it (docs/SPEC.md 4.18, "Connect").
 */
export function AccountDialog({ target, onClose, feedReturn }: { target: DialogTarget; onClose: () => void; feedReturn?: FeedReturn }) {
  const scope = useBudgetId();
  const { data: accounts = [] } = useAccounts(scope);
  const account = target.mode === 'edit' ? accounts.find((a) => a.id === target.id) : undefined;
  const budgetId = account?.budgetId ?? (target.mode === 'add' ? target.budgetId : '');
  const b = api.forBudget(budgetId);
  const addKind = target.mode === 'add' ? target.kind : undefined;
  const [f, setF] = useState<Form>(() => initialForm(account, addKind));
  const [initial] = useState<Form>(() => initialForm(account, addKind));
  const isAdmin = useMe().data?.isAdmin ?? false;
  // The Bank feed box's choice and start date (docs/SPEC.md 4.18), saved with the rest of the form.
  // Untouched (null), it is the account's own link when it has one.
  const [pickedFeed, setFeedPick] = useState<string | null>(null);
  const feedPick = pickedFeed ?? (account?.bankFeed ? FEED_OWN : FEED_NONE);
  // A loan that has rows starts from today: an earlier start would bring in what its balance already counts (SPEC 4.22).
  const [feedStart, setFeedStart] = useState(() => (account?.group === 'loan' && account.hasTransactions ? toIso(today()) : firstOfMonth(today())));
  // A linked account's own start date, which Save moves earlier when it was changed (docs/SPEC.md 4.18).
  const [ownStart, setOwnStart] = useState(() => account?.bankFeed?.startDate ?? '');
  const [feedError, setFeedError] = useState('');
  // The bank accounts are read live from openfeed, so only when wanted: at once for a new account or on return from
  // openfeed, otherwise once the Bank account box is used. Renaming an account reads nothing.
  const [wantList, setWantList] = useState(() => target.mode === 'add' || !!feedReturn);
  // Back from a connect, openfeed may not list the new grant's accounts at once: while the list is empty it is read again,
  // for up to 30 seconds from the return (docs/SPEC.md 4.18 "Web client").
  const [waitingForBank, setWaitingForBank] = useState(() => !!feedReturn?.connected);
  useEffect(() => {
    if (!waitingForBank) return;
    const t = setTimeout(() => setWaitingForBank(false), WAIT_FOR_ACCOUNTS_MS);
    return () => clearTimeout(t);
  }, [waitingForBank]);
  const [busy, setBusy] = useState(false);
  // The Order line's write (docs/SPEC.md 4.32): on its way until the accounts are read again; a refusal in the server's words.
  const [ordering, setOrdering] = useState(false);
  const orderingNow = useRef(false);
  const [orderError, setOrderError] = useState('');
  const [loanOpen, setLoanOpen] = useState(false);
  const qc = useQueryClient();
  const toast = useToast();
  const navigate = useNavigate();
  // A save that answers after the dialog has gone (the person switched budget meanwhile) must not move the page.
  const mounted = useRef(true);
  useEffect(() => { mounted.current = true; return () => { mounted.current = false; }; }, []);
  const set = <K extends keyof Form>(k: K) => (v: Form[K]) => setF((prev) => ({ ...prev, [k]: v }));

  const group = groupOf(f.kind);
  // Admins only, open accounts that take a feed; a loan only once it exists (docs/SPEC.md 4.18, 4.22).
  const takesFeed = isAdmin && takesBankFeed(group) && !(target.mode === 'add' && group === 'loan') && !account?.isClosed && !(target.mode === 'edit' && !account);
  const listsChoices = takesFeed && (!account?.bankFeed || account.bankFeed.state === 'noLongerShared');
  const { data: choices, error: listError } = useBankAccounts(budgetId || scope, listsChoices && wantList, waitingForBank);
  const waiting = waitingForBank && !listError && choices?.length === 0;
  const chosen = takesFeed ? choices?.find((c) => choiceKey(c) === feedPick) : undefined;

  if (target.mode === 'edit' && !account) return null;
  const isNew = !account;
  const locked = !!account?.hasTransactions;
  const bankLink: BankLinkRequest | null = chosen ? { connectionId: chosen.connectionId, bankAccountId: chosen.bankAccountId, startDate: feedStart } : null;
  /** A refusal from the bank feed shows in its box; anything else as a toast. */
  const refused = (e: unknown) => {
    if (e instanceof ApiError && e.code?.startsWith('bank_feed_') && takesFeed) setFeedError(e.message);
    else toast(errorText(e));
  };
  const refresh = (a: Account) =>
    refreshAfterWrite(qc, a.budgetId, [keys.accounts(a.budgetId), keys.categories(a.budgetId), keys.budgetAll(a.budgetId), keys.registerAll(a.budgetId), keys.bankFeedAll(a.budgetId),
      keys.reportsAll(a.budgetId)]);

  /**
   * The terms of an account becoming a loan: none for another kind, or for one that is a loan already, whose terms are
   * edited in Loan details (docs/SPEC.md 4.25).
   */
  function loanTerms(): LoanTermsRequest | null | 'invalid' {
    return group !== 'loan' || account?.group === 'loan' ? null : loanTermsBody(initial, f, false);
  }

  async function run(action: () => Promise<Account>, done: (a: Account) => string) {
    setBusy(true);
    try {
      const a = await action();
      // Through the shared refresh after a write, registers included: a new account's starting balance, or a closed
      // account's rows, change All accounts. A bank feed's link and its rows too.
      await refresh(a);
      toast(done(a));
      onClose();
      if (isNew && mounted.current) navigate(accountPath(a.budgetId, a.id));
    } catch (e) {
      refused(e);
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
    if (isNew && bankLink) {
      // The account and its feed in one write; the starting balance comes from the bank, so no figure is sent.
      const body: CreateAccountRequest = { name, group, openingCents: 0, asAt: f.asAt || toIso(today()), bankLink };
      void run(() => b.createAccount(body), (a) => `${a.name} added with its bank feed`);
    } else if (isNew) {
      const cents = parseAmountEntry(f.amount || '0', 0);
      if (cents === null) return toast('Could not read that amount');
      if (!f.asAt) return toast('Enter the date the figure is as at');
      const body: CreateAccountRequest = { name, group, openingCents: openingCents(group, cents, f.inCredit), asAt: f.asAt, ...(trackingKind ? { trackingKind } : {}), ...(loan ? { loan } : {}) };
      void run(() => b.createAccount(body), (a) => `${a.name} added`);
    } else {
      const body: UpdateAccountRequest = { name };
      if (!locked && groupOf(kindOf(account)) !== group) body.group = group;
      if (!locked && trackingKind) body.trackingKind = trackingKind;
      if (loan) body.loan = loan;
      void saveEdit(account, body);
    }
  }

  /**
   * An edit with the bank feed's change, in the order that lets them land together: first stop the feed (None, or a link no
   * longer shared being replaced; the server keeps a linked account's kind), then the account's own change, then the new
   * link. When a later step is refused after an earlier one landed, the box says what landed, the views refresh, and the
   * dialog stays open with the choice, so Save can be pressed again.
   */
  async function saveEdit(acc: Account, body: UpdateAccountRequest) {
    setBusy(true);
    setFeedError('');
    const stopping = takesFeed && !!acc.bankFeed && feedPick !== FEED_OWN;
    // The link's start date, moved earlier after the account's own change when the box was changed.
    const moving = takesFeed && !!acc.bankFeed && feedPick === FEED_OWN && canPull(acc.bankFeed) && !!ownStart && ownStart !== acc.bankFeed.startDate;
    let stopped = false;
    let saved: Account | null = null;
    try {
      if (stopping) { await b.unlinkBank(acc.id); stopped = true; }
      saved = await b.updateAccount(acc.id, body);
      if (takesFeed && bankLink) await b.linkBank(acc.id, bankLink);
      const moved = moving ? await b.moveBankStart(acc.id, { startDate: ownStart }) : null;
      await refresh(saved);
      toast(moved ? movedText(moved) : `${saved.name} saved`);
      onClose();
    } catch (e) {
      if (!stopped && !saved) { refused(e); return; }
      await refresh(saved ?? acc);
      const detail = errorText(e);
      // A refusal says what did not happen; no answer at all (a dropped connection) only that it may not have: the refresh
      // shows where it stands.
      const answered = e instanceof ApiError;
      setFeedError(saved && stopped ? `${saved.name} saved and its bank feed stopped, but the new bank account ${answered ? 'was not linked' : 'may not have been linked'}: ${detail}`
        : saved && moving ? `${saved.name} saved, but the start date ${answered ? 'was not moved' : 'may not have moved'}: ${detail}`
        : saved && !answered ? `${saved.name} saved, but the new bank account may not have been linked: ${detail}`
        : saved ? `${saved.name} saved, but the bank feed was not changed: ${detail}`
        : `The bank feed was stopped, but ${acc.name} was not saved: ${detail}`);
    } finally {
      setBusy(false);
    }
  }

  /**
   * Move up or Move down (docs/SPEC.md 4.32): saves at once, apart from Save, with the group's open accounts in the order the
   * side panel shows them (the accounts read on screen) and this one moved one place. Nothing while a move is on its way or
   * when it cannot move; the button keeps the focus (it is only ever aria-disabled).
   */
  async function moveAccount(acc: Account, dir: -1 | 1) {
    if (orderingNow.current) return;
    const list = accounts.filter((a) => !a.isClosed && a.group === acc.group);
    const ids = movedOrder(list, list.findIndex((a) => a.id === acc.id), dir);
    if (!ids) return;
    orderingNow.current = true;
    setOrdering(true);
    setOrderError('');
    try {
      await b.orderAccounts({ group: acc.group, ids });
    } catch (e) {
      if (mounted.current) setOrderError(errorText(e));
    } finally {
      // The side panel and the reports' account lists follow the new order once read again.
      await refreshAfterWrite(qc, acc.budgetId, [keys.accounts(acc.budgetId), keys.reportsAll(acc.budgetId)]);
      orderingNow.current = false;
      if (mounted.current) setOrdering(false);
    }
  }
  /** A held key's repeat moves nothing. */
  const noRepeat = (e: KeyboardEvent<HTMLButtonElement>) => { if (e.repeat && (e.key === 'Enter' || e.key === ' ')) e.preventDefault(); };

  function closeOrReopen() {
    if (!account) return;
    void run(() => (account.isClosed ? b.reopenAccount(account.id) : b.closeAccount(account.id)), (a) => `${a.name} ${a.isClosed ? 'closed' : 'reopened'}`);
  }

  const orderList = account && !account.isClosed ? accounts.filter((a) => !a.isClosed && a.group === account.group) : [];
  const orderPlace = account ? orderList.findIndex((a) => a.id === account.id) : -1;
  const amountLabel = group === 'cash' ? 'Balance today' : group === 'credit' ? (f.inCredit ? 'Amount in credit' : 'Amount owing') : group === 'loan' ? 'Amount owing today' : 'Value today';
  const offsets = accounts.filter((a) => a.group === 'cash' && !a.isClosed);

  return (
    <>
    <Dialog label={isNew ? 'Add an account' : `Edit ${account.name}`} onClose={onClose} returnFocusQuietly={!isNew}>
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

        {isNew && bankLink ? null : isNew ? (
          <>
            <Two>
              <Input id="af-amount" label={amountLabel} value={f.amount} onChange={set('amount')} placeholder="0.00" inputMode="decimal" />
              <Input id="af-asAt" label="As at" type="date" value={f.asAt} onChange={set('asAt')} />
            </Two>
            {group === 'credit' && (
              <label className="check"><input type="checkbox" checked={f.inCredit} onChange={(e) => set('inCredit')(e.target.checked)} /> The card is in credit (the bank owes you)</label>
            )}
            <p className="note">{group === 'tracking'
              ? 'Saved as the first valuation. Never part of the budget.'
              : 'Saved as a starting transaction on that date.'}</p>
          </>
        ) : (
          <p className="note">{group === 'tracking'
            ? `Valued at ${formatMoney(account.balanceCents)}. Add a new valuation from the account page.`
            : <>Balance {formatMoney(account.balanceCents)}. <InfoTip label="About the balance"><span>It comes from the account's transactions, so it is not edited here.</span></InfoTip> If it is wrong, reconcile the account.</>}</p>
        )}

        {group === 'credit' && isNew && <p className="note">Creates a payment category in the budget, named after the card.</p>}
        {group === 'loan' && account?.group === 'loan' && (
          <div className="ldline"><span>{loanLine(account.loan)}</span><button type="button" className="btn ghost sm" onClick={() => setLoanOpen(true)}>Loan details</button></div>
        )}
        {group === 'loan' && account?.group !== 'loan' && (
          <>
            <Two>
              <Input id="af-rate" label="Interest rate, % a year" value={f.rate} onChange={set('rate')} placeholder="0.00" inputMode="decimal" />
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
              <Input id="af-nextDue" label="Next repayment" type="date" value={f.nextDue} onChange={set('nextDue')} />
              <div className="field sm">
                <label htmlFor="af-offset">Linked offset account</label>
                <select id="af-offset" value={f.offset} onChange={(e) => set('offset')(e.target.value)}>
                  <option value="">None</option>
                  {offsets.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
                </select>
              </div>
            </Two>
            <p className="note">Creates a payment category in the budget.</p>
          </>
        )}

        {account && orderPlace >= 0 && (
          <>
            <div className="ldline">
              <span id="af-order">Order: {orderPlace + 1} of {orderList.length} in {ACCOUNT_GROUP_LABEL[account.group]}</span>
              <div>
                <button type="button" className="btn ghost sm" aria-describedby="af-order" aria-disabled={ordering || orderPlace === 0 || undefined}
                  onKeyDown={noRepeat} onClick={() => void moveAccount(account, -1)}>Move up</button>
                {' '}
                <button type="button" className="btn ghost sm" aria-describedby="af-order" aria-disabled={ordering || orderPlace === orderList.length - 1 || undefined}
                  onKeyDown={noRepeat} onClick={() => void moveAccount(account, 1)}>Move down</button>
              </div>
            </div>
            {orderError && <p className="err" role="alert">{orderError}</p>}
          </>
        )}
        {takesFeed && (
          <BankFeedBox budgetId={budgetId} choices={choices} listError={listError} onWantList={() => setWantList(true)} account={account} isNew={isNew} target={account ? { mode: 'edit', id: account.id } : { mode: 'add', kind: group === 'credit' ? 'credit' : 'cash' }}
            pick={feedPick} onPick={setFeedPick} start={feedStart} onStart={setFeedStart} error={feedError} onError={setFeedError}
            feedReturn={feedReturn} chosen={chosen} waiting={waiting} ownStart={ownStart} onOwnStart={setOwnStart} />
        )}

        {!isNew && group !== 'tracking' && account.balanceCents !== 0 && !account.isClosed && (
          <p className="note">Close account needs a zero balance.</p>
        )}
        <div className="btnrow">
          <button className="btn blue" type="submit" disabled={busy}>{isNew ? 'Add account' : 'Save changes'}</button>
          <button className="btn ghost" type="button" onClick={onClose}>Cancel</button>
          <span style={{ marginLeft: 'auto' }}>
            {!isNew && (account.isClosed
              ? <button className="btn ghost" type="button" disabled={busy} onClick={closeOrReopen}>Reopen account</button>
              : <button className="btn ghost" type="button" disabled={busy || (group !== 'tracking' && account.balanceCents !== 0)}
                  onClick={closeOrReopen}>Close account</button>)}
          </span>
        </div>
      </form>
    </Dialog>
    {loanOpen && account && <LoanDetails account={account} onClose={() => setLoanOpen(false)} />}
    </>
  );
}
