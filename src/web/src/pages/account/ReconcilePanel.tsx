import { useEffect, useRef, useState } from 'react';
import { api, ApiError } from '../../api';
import type { Account } from '../../api/types';
import { centsToEntry, formatMoney, parseAmountEntry } from '../../money';
import { useInvalidateMoney } from '../../queries';
import { useToast } from '../../ui/Toast';
import { UNDO_TEXT } from '../../labels';
import { registerUndoPage } from '../../register/undo';
import { useUndoHistory } from '../../shell/UndoProvider';

export type ReconcileStep = 'ask' | 'enter' | 'dig' | 'done';

/**
 * Reconcile runs as a panel above the register (brief 5.3): ask whether the bank
 * shows the cleared balance; if not, take the bank's figure and either go
 * looking in the list (the difference updates live, and the account reconciles
 * the moment the two agree) or add a balancing transaction.
 */
export function ReconcilePanel({ account, step, setStep, unclearedCount }: {
  account: Account; step: ReconcileStep | null; setStep: (s: ReconcileStep | null) => void; unclearedCount: number;
}) {
  const [bank, setBank] = useState<number | null>(null);
  const [entry, setEntry] = useState('');
  const busy = useRef(false);
  const toast = useToast();
  const invalidate = useInvalidateMoney();
  const history = useUndoHistory();
  const inputRef = useRef<HTMLInputElement>(null);
  const cleared = account.clearedBalanceCents;
  const name = account.name;

  async function reconcile(bankCents: number, addBalancing: boolean) {
    if (busy.current) return;
    busy.current = true;
    try {
      const r = await history.track(registerUndoPage(account.budgetId, account.id),
        () => api.forBudget(account.budgetId).reconcileAccount(account.id, { bankBalanceCents: bankCents, addBalancingTransaction: addBalancing }),
        (answer) => ({ id: answer.undoStepId, label: addBalancing ? UNDO_TEXT.reconciledBalancing(name) : UNDO_TEXT.reconciled(name) }));
      await invalidate(account.budgetId);
      if (r.reconciled) {
        setStep('done');
        toast(addBalancing ? 'Balanced and reconciled' : `${name} is reconciled`);
      } else {
        toast(`Still out by ${formatMoney(Math.abs(r.differenceCents))}`);
      }
    } catch (e) {
      toast(e instanceof ApiError ? e.message : 'Could not reconcile. Try again.');
    } finally {
      busy.current = false;
    }
  }

  // Going looking: as soon as the cleared balance reaches the bank's figure, the account is reconciled.
  useEffect(() => {
    if (step === 'dig' && bank !== null && bank === cleared) void reconcile(bank, false);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [step, bank, cleared]);

  useEffect(() => { if (step === 'enter') inputRef.current?.focus(); }, [step]);

  if (!step) return null;

  function compare() {
    const v = parseAmountEntry(entry, 0);
    if (v === null) return toast('Enter the balance from your bank');
    setBank(v);
    setStep('dig');
  }
  const close = () => { setStep(null); setBank(null); setEntry(''); };

  let body;
  if (step === 'ask') {
    body = (
      <>
        <h2>Does the bank show <b>{formatMoney(cleared)}</b> for {name}?</h2>
        <p>That is your cleared balance. If the bank agrees, the account is reconciled.</p>
        <div className="btnrow">
          <button type="button" className="btn" onClick={() => void reconcile(cleared, false)}>Yes, it matches</button>
          <button type="button" className="btn ghost" onClick={() => setStep('enter')}>No, it is different</button>
          <button type="button" className="btn ghost" onClick={close}>Not now</button>
        </div>
      </>
    );
  } else if (step === 'enter') {
    body = (
      <>
        <h2>What does the bank show?</h2>
        <p>Your cleared total is {formatMoney(cleared)}.</p>
        <div className="field">
          <label htmlFor="sb">Bank balance for {name}</label>
          <input id="sb" ref={inputRef} inputMode="decimal" placeholder="0.00" value={entry}
            onChange={(e) => setEntry(e.target.value)} onKeyDown={(e) => { if (e.key === 'Enter') compare(); }} />
        </div>
        <div className="btnrow">
          <button type="button" className="btn" onClick={compare}>Compare</button>
          <button type="button" className="btn ghost" onClick={() => setStep('ask')}>Back</button>
        </div>
      </>
    );
  } else if (step === 'dig' && bank !== null && bank !== cleared) {
    body = (
      <>
        <h2>You are out by <b style={{ color: 'var(--short)' }}>{formatMoney(Math.abs(bank - cleared))}</b></h2>
        <p>The bank shows {formatMoney(bank)}, which is {bank < cleared ? 'less' : 'more'} than your cleared total of {formatMoney(cleared)}.
          Go looking in the list below: clear what the bank shows, unclear what it does not, and this figure updates. Or skip the search and balance it.</p>
        <div className="btnrow">
          <button type="button" className="btn" onClick={() => void reconcile(bank, true)}>Add a balancing transaction of {formatMoney(bank - cleared)}</button>
          <button type="button" className="btn ghost" onClick={() => { setEntry(centsToEntry(bank)); setStep('enter'); }}>Change the bank balance</button>
          <button type="button" className="btn ghost" onClick={close}>Stop for now</button>
        </div>
      </>
    );
  } else if (step === 'dig') {
    body = <><h2>That is it. Both show <b>{formatMoney(cleared)}</b>.</h2><p>Reconciling now.</p></>;
  } else {
    body = (
      <>
        <h2>{name} is reconciled at <b>{formatMoney(cleared)}</b></h2>
        <p>Everything the bank has shown is settled and carries a padlock. {unclearedCount} {unclearedCount === 1 ? 'transaction' : 'transactions'} the bank has not shown yet stay open for next time.</p>
        <div className="btnrow"><button type="button" className="btn" onClick={close}>Done</button></div>
      </>
    );
  }
  return <section className="pane ask" aria-live="polite" aria-label="Reconcile">{body}</section>;
}
