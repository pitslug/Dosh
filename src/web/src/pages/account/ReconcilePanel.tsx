import { useEffect, useRef, useState, type RefObject } from 'react';
import { api, ApiError } from '../../api';
import type { Account } from '../../api/types';
import { centsToEntry, formatMoney, parseAmountEntry } from '../../money';
import { useInvalidateMoney } from '../../queries';
import { useToast } from '../../ui/Toast';
import { UNDO_TEXT } from '../../labels';
import { registerUndoPage } from '../../register/undo';
import { useUndoHistory } from '../../shell/UndoProvider';

export type ReconcileStep = 'ask' | 'enter' | 'dig';

/**
 * Reconcile runs as a panel above the register (brief 5.3): ask whether the bank
 * shows the cleared balance; if not, take the bank's figure and either go
 * looking in the list (the difference updates live, and the account reconciles
 * the moment the two agree) or add a balancing transaction. A reconcile that succeeds closes the panel, the toast says it, and
 * the focus goes to the toolbar's Reconcile button (`reconcileButton`). One the server refuses says the server's words; refused
 * by itself (the two agreed), it goes back to the bank balance, so it never stays on "Reconciling…".
 */
export function ReconcilePanel({ account, step, setStep, reconcileButton }: {
  account: Account; step: ReconcileStep | null; setStep: (s: ReconcileStep | null) => void; reconcileButton: RefObject<HTMLButtonElement>;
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

  const close = () => { setStep(null); setBank(null); setEntry(''); };

  async function reconcile(bankCents: number, addBalancing: boolean, byItself = false) {
    if (busy.current) return;
    busy.current = true;
    try {
      const r = await history.track(registerUndoPage(account.budgetId, account.id),
        () => api.forBudget(account.budgetId).reconcileAccount(account.id, { bankBalanceCents: bankCents, addBalancingTransaction: addBalancing }),
        (answer) => ({ id: answer.undoStepId, label: addBalancing ? UNDO_TEXT.reconciledBalancing(name) : UNDO_TEXT.reconciled(name) }));
      await invalidate(account.budgetId);
      if (r.reconciled) {
        close();
        // The panel holding the focus has gone: it moves to the button that opens it.
        reconcileButton.current?.focus();
        toast(`${name} reconciled at ${formatMoney(bankCents)}`);
      } else {
        toast(`Still out by ${formatMoney(Math.abs(r.differenceCents))}`);
      }
    } catch (e) {
      toast(e instanceof ApiError ? e.message : 'Could not reconcile. Try again.');
      if (byItself) { setEntry(centsToEntry(bankCents)); setStep('enter'); }
    } finally {
      busy.current = false;
    }
  }

  // Going looking: as soon as the cleared balance reaches the bank's figure, the account is reconciled.
  useEffect(() => {
    if (step === 'dig' && bank !== null && bank === cleared) void reconcile(bank, false, true);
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

  let body;
  if (step === 'ask') {
    body = (
      <>
        <h2>Does the bank show <b>{formatMoney(cleared)}</b> cleared for {name}?</h2>
        <div className="btnrow">
          <button type="button" className="btn" onClick={() => void reconcile(cleared, false)}>Yes</button>
          <button type="button" className="btn ghost" onClick={() => setStep('enter')}>No</button>
          <button type="button" className="btn ghost" onClick={close}>Cancel</button>
        </div>
      </>
    );
  } else if (step === 'enter') {
    body = (
      <>
        <p>Cleared balance: {formatMoney(cleared)}</p>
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
        <p>Bank {formatMoney(bank)}, cleared balance {formatMoney(cleared)}. Mark rows cleared or not cleared below until they agree, or add a balancing transaction.</p>
        <div className="btnrow">
          <button type="button" className="btn" onClick={() => void reconcile(bank, true)}>Add a balancing transaction of {formatMoney(bank - cleared)}</button>
          <button type="button" className="btn ghost" onClick={() => { setEntry(centsToEntry(bank)); setStep('enter'); }}>Change the bank balance</button>
          <button type="button" className="btn ghost" onClick={close}>Cancel</button>
        </div>
      </>
    );
  } else {
    body = <h2>Both show <b>{formatMoney(cleared)}</b>. Reconciling…</h2>;
  }
  return <section className="pane ask" aria-live="polite" aria-label="Reconcile">{body}</section>;
}
