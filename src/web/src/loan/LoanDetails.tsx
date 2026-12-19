import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../api';
import type { Account, LoanAtBank, LoanFrequency } from '../api/types';
import { bankLabel, ignoreHeldEnter } from '../bankFeed/logic';
import { today } from '../clock';
import { shortDateYear, toIso } from '../dates';
import { LOAN_FREQUENCY_LABEL } from '../labels';
import { centsToEntry, formatMoney, parseAmountEntry, parseRateBasisPoints } from '../money';
import { keys, refreshAfterWrite, useAccounts } from '../queries';
import { useMayEdit } from '../budgets/access';
import { loanFields, loanTermsBody, type LoanFields } from '../shell/accountForm';
import { Dialog } from '../ui/Dialog';
import { useToast } from '../ui/Toast';
import { RateHistory } from './RateHistory';
import { rateText } from './rates';

/**
 * A loan's terms (docs/SPEC.md 4.25; mockups/loan-details.html), opened from its page and from Edit account: a form, or for
 * someone who may not change the budget the same facts with nothing to fill in (SPEC 4.39).
 */
export function LoanDetails(props: { account: Account; onClose: () => void }) {
  return useMayEdit() ? <LoanForm {...props} /> : <LoanFacts {...props} />;
}

function LoanFacts({ account, onClose }: { account: Account; onClose: () => void }) {
  const { loan } = account;
  const { data: accounts } = useAccounts(account.budgetId);
  const [ratesOpen, setRatesOpen] = useState(false);
  const offset = accounts?.find((a) => a.id === loan?.offsetAccountId)?.name;
  const facts: [string, string][] = [
    ['Interest rate', loan?.rateBasisPoints == null ? 'Not set' : `${rateText(loan.rateBasisPoints)} a year`],
    ['Repayment', loan ? formatMoney(loan.repaymentCents) : 'Not set'],
    ['How often', loan ? LOAN_FREQUENCY_LABEL[loan.frequency] : 'Not set'],
    ['Next repayment', loan?.nextDue ? shortDateYear(loan.nextDue) : 'Not set'],
    ['Offset account', offset ?? 'None'],
  ];
  return (
    <>
      <Dialog label={`${account.name} details`} className="ld" onClose={onClose}>
        <h2>{account.name} details</h2>
        <dl className="ldfacts">{facts.map(([k, v]) => <div key={k}><dt>{k}</dt><dd>{v}</dd></div>)}</dl>
        <div className="below"><button type="button" className="linkbtn" onClick={() => setRatesOpen(true)}>Rate history</button></div>
        <div className="btnrow"><button type="button" className="btn" onClick={onClose}>Done</button></div>
      </Dialog>
      {ratesOpen && <RateHistory account={account} onClose={() => setRatesOpen(false)} />}
    </>
  );
}

/** `account` is the account on screen: a box left alone follows it, and only what was typed is kept through a refresh. */
function LoanForm({ account, onClose }: { account: Account; onClose: () => void }) {
  const { budgetId, id, loan } = account;
  const { data: accounts = [] } = useAccounts(budgetId);
  const qc = useQueryClient();
  const toast = useToast();
  const [day] = useState(() => toIso(today()));
  const [typed, setTyped] = useState<Partial<LoanFields>>({});
  const [ratesOpen, setRatesOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const [bank, setBank] = useState<LoanAtBank | null>(null);
  const [reading, setReading] = useState(false);
  const [bankError, setBankError] = useState('');
  const bankBox = useRef<HTMLFieldSetElement>(null);
  // The button that asked for the bank's figures has gone.
  useEffect(() => { if (bank) bankBox.current?.focus(); }, [bank]);
  // A save that answers after the window has gone must not close one opened since.
  const mounted = useRef(true);
  useEffect(() => { mounted.current = true; return () => { mounted.current = false; }; }, []);

  const base = loanFields(loan, day);
  const f: LoanFields = { ...base, ...typed };
  const set = (k: keyof LoanFields, v: string) => setTyped((prev) => ({ ...prev, [k]: v }));
  const rate = parseRateBasisPoints(f.rate);
  const newRate = rate !== null && rate !== (loan?.rateBasisPoints ?? null);

  async function save(e: FormEvent) {
    e.preventDefault();
    if (busy) return;
    const terms = loanTermsBody(base, f, !!loan);
    if (terms === 'invalid') return toast('Enter the rate, the repayment and the next repayment date');
    if (!terms) return onClose();
    if (newRate && !f.rateFrom) return toast('Enter the date the new rate applies from');
    setBusy(true);
    try {
      const saved = await api.forBudget(budgetId).updateAccount(id, { loan: terms, ...(newRate ? { rateFrom: f.rateFrom } : {}) });
      await refreshAfterWrite(qc, budgetId, [keys.accounts(budgetId), keys.loanRates(budgetId, id), keys.categories(budgetId), keys.scheduled(budgetId),
        keys.budgetAll(budgetId), keys.registerAll(budgetId)]);
      // The new rate may start later, or another of the history's be in force instead.
      const now = saved.loan?.rateBasisPoints ?? null;
      toast(newRate && now !== null && now !== rate ? `${saved.name} saved. Today’s rate is still ${rateText(now)}: see Rate history.` : `${saved.name} saved`);
      if (mounted.current) onClose();
    } catch (err) {
      toast(errorText(err));
    } finally {
      setBusy(false);
    }
  }

  async function readBank() {
    if (reading) return;
    setReading(true);
    setBankError('');
    try {
      setBank(await api.forBudget(budgetId).readLoanAtBank(id));
    } catch (err) {
      setBankError(errorText(err));
      // openfeed's refusal may have stopped the feed, as a pull's would.
      void refreshAfterWrite(qc, budgetId, [keys.accounts(budgetId), keys.bankFeedAll(budgetId)]);
    } finally {
      setReading(false);
    }
  }

  // The bank's figures: the words shown, what Use puts in the box, and whether the box says it already.
  const figures: { field: 'rate' | 'repay' | 'every' | 'nextDue'; label: string; shown: string; value: string; same: boolean }[] = bank ? [
    ...bank.rates.map((r) => ({
      field: 'rate' as const, label: 'Interest rate', shown: rateText(r.rateBasisPoints) + (r.kind ? ` ${r.kind}` : ''),
      value: centsToEntry(r.rateBasisPoints), same: rate === r.rateBasisPoints,
    })),
    ...(bank.minRepaymentCents === null ? [] : [{
      field: 'repay' as const, label: 'Minimum repayment', shown: formatMoney(bank.minRepaymentCents), value: centsToEntry(bank.minRepaymentCents),
      same: parseAmountEntry(f.repay, 0) === bank.minRepaymentCents,
    }]),
    ...(bank.frequency === null ? [] : [{
      field: 'every' as const, label: 'How often', shown: LOAN_FREQUENCY_LABEL[bank.frequency], value: bank.frequency, same: f.every === bank.frequency,
    }]),
    ...(bank.nextRepayment === null ? [] : [{
      field: 'nextDue' as const, label: 'Next repayment', shown: shortDateYear(bank.nextRepayment), value: bank.nextRepayment, same: f.nextDue === bank.nextRepayment,
    }]),
  ] : [];
  function use(field: keyof LoanFields, value: string) {
    set(field, value);
    // Its button becomes Same: the box it filled takes the focus.
    document.getElementById(`ld-${field}`)?.focus();
  }

  const offsets = accounts.filter((a) => a.group === 'cash' && (!a.isClosed || a.id === f.offset));
  return (
    <>
      <Dialog label={`${account.name} details`} className="ld" onClose={onClose}>
        <form onSubmit={(e) => void save(e)} onKeyDown={ignoreHeldEnter} style={{ display: 'contents' }}>
          <h2>{account.name} details</h2>
          <div className="two">
            <div className="field sm money">
              <label htmlFor="ld-rate">Interest rate</label>
              <input id="ld-rate" inputMode="decimal" placeholder="0.00" value={f.rate} onChange={(e) => set('rate', e.target.value)} />
              <span className="unit">% a year</span>
            </div>
            {newRate ? (
              <div className="field sm">
                <label htmlFor="ld-from">New rate applies from</label>
                <input id="ld-from" type="date" value={f.rateFrom} onChange={(e) => set('rateFrom', e.target.value)} />
              </div>
            ) : <div />}
          </div>
          <div className="below"><button type="button" className="linkbtn" onClick={() => setRatesOpen(true)}>Rate history</button></div>
          <div className="two">
            <div className="field sm">
              <label htmlFor="ld-repay">Repayment</label>
              <input id="ld-repay" inputMode="decimal" placeholder="0.00" value={f.repay} onChange={(e) => set('repay', e.target.value)} />
            </div>
            <div className="field sm">
              <label htmlFor="ld-every">How often</label>
              <select id="ld-every" value={f.every} onChange={(e) => set('every', e.target.value)}>
                {(Object.keys(LOAN_FREQUENCY_LABEL) as LoanFrequency[]).map((k) => <option key={k} value={k}>{LOAN_FREQUENCY_LABEL[k]}</option>)}
              </select>
            </div>
          </div>
          <div className="two">
            <div className="field sm">
              <label htmlFor="ld-nextDue">Next repayment</label>
              <input id="ld-nextDue" type="date" value={f.nextDue} onChange={(e) => set('nextDue', e.target.value)} />
            </div>
            <div className="field sm">
              <label htmlFor="ld-offset">Offset account</label>
              <select id="ld-offset" value={f.offset} onChange={(e) => set('offset', e.target.value)}>
                <option value="">None</option>
                {offsets.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
              </select>
            </div>
          </div>
          {bank && (
            <fieldset className="feedbox" ref={bankBox} tabIndex={-1}>
              <legend>From your bank</legend>
              {figures.length === 0 ? <p className="note">The bank gave no details for this loan.</p> : (
                <>
                  <table className="bankfill">
                    <tbody>
                      {figures.map((x, i) => (
                        <tr key={i}>
                          <td>{x.label}</td>
                          <td>{x.shown}</td>
                          <td>{x.same ? <span className="same">Same</span> : (
                            <button type="button" className="btn ghost sm" aria-label={`Use the bank’s ${x.label.toLowerCase()}, ${x.shown}`} onClick={() => use(x.field, x.value)}>Use</button>
                          )}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                  <p className="note">{account.bankFeed && `${bankLabel(account.bankFeed)}. `}Nothing changes until you save.</p>
                </>
              )}
            </fieldset>
          )}
          {bankError && <p className="err" role="alert">{bankError}</p>}
          <div className="btnrow">
            <button className="btn blue" type="submit" disabled={busy}>Save changes</button>
            <button className="btn ghost" type="button" onClick={onClose}>Cancel</button>
            {/* Only an admin is given the account's feed. */}
            {account.bankFeed && !bank && (
              <button className="btn ghost" type="button" style={{ marginLeft: 'auto' }} aria-disabled={reading || undefined} onClick={() => void readBank()}>
                {reading ? 'Reading…' : 'Fill in from bank'}
              </button>
            )}
          </div>
        </form>
      </Dialog>
      {ratesOpen && <RateHistory account={account} onClose={() => setRatesOpen(false)} />}
    </>
  );
}
