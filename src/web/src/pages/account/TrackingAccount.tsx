import { useState, type FormEvent } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../../api';
import type { Account } from '../../api/types';
import { today } from '../../clock';
import { longDate, toIso } from '../../dates';
import { formatMoney, parseAmountEntry } from '../../money';
import { keys, refreshAfterWrite, useValuations } from '../../queries';
import { useToast } from '../../ui/Toast';

/** A tracking account: its value over time. It is never part of the budget. */
export function TrackingAccount({ account }: { account: Account }) {
  const { data: valuations, error } = useValuations(account.budgetId, account.id);
  const [date, setDate] = useState(toIso(today()));
  const [amount, setAmount] = useState('');
  const [problem, setProblem] = useState('');
  const [confirm, setConfirm] = useState<string | null>(null);
  const qc = useQueryClient();
  const toast = useToast();
  // Writes go to the account's own budget, from the server's answer (SPEC 4.10).
  const b = api.forBudget(account.budgetId);
  // A valuation moves the account's balance, and Net worth and Balance over time with it.
  const refresh = () => refreshAfterWrite(qc, account.budgetId, [keys.valuations(account.budgetId, account.id), keys.accounts(account.budgetId), keys.reportsAll(account.budgetId)]);

  async function add(e: FormEvent) {
    e.preventDefault();
    setProblem('');
    const cents = parseAmountEntry(amount, 0);
    if (cents === null) return setProblem('Could not read that value.');
    if (!date) return setProblem('Enter the date of the valuation.');
    try {
      await b.addValuation(account.id, { date, amountCents: cents });
      await refresh();
      setAmount('');
      toast(`Valued at ${formatMoney(cents)}`);
    } catch (err) {
      setProblem(errorText(err));
    }
  }

  async function remove(id: string) {
    setProblem('');
    try {
      await b.deleteValuation(id);
      await refresh();
      toast('Valuation deleted');
    } catch (err) {
      setProblem(errorText(err));
    } finally {
      setConfirm(null);
    }
  }

  return (
    <div className="col">
      <header className="acct-head">
        <div className="titlerow"><div><h1>{account.name}</h1><small>Tracking account. It is never part of the budget.</small></div></div>
        <div className="sum"><div className="fact"><span>Value</span><b>{formatMoney(account.balanceCents)}</b></div></div>
      </header>
      <section className="pane pad" aria-label="Valuations">
        <h2>Valuations</h2>
        <p className="sub">The latest valuation is the account&rsquo;s value.</p>
        {error && <p className="err" role="alert">{error.message}</p>}
        {valuations && (
          <ul className="mlist">
            {valuations.map((v, i) => (
              <li key={v.id}>
                <span><b>{formatMoney(v.amountCents)}</b><small>{longDate(v.date)}{i === 0 ? ', latest' : ''}</small></span>
                <span className="acts">
                  {confirm === v.id ? (
                    <>
                      <span role="alert">Delete this valuation?</span>
                      <button type="button" className="btn" onClick={() => void remove(v.id)}>Yes, delete</button>
                      <button type="button" className="btn ghost" onClick={() => setConfirm(null)}>Keep</button>
                    </>
                  ) : (
                    <button type="button" className="btn ghost sm" aria-label={`Delete the valuation of ${longDate(v.date)}`} onClick={() => setConfirm(v.id)}>Delete</button>
                  )}
                </span>
              </li>
            ))}
          </ul>
        )}
        <form className="valform" onSubmit={(e) => void add(e)}>
          <label>Date<input type="date" min="1900-01-01" max="2999-12-31" value={date} onChange={(e) => setDate(e.target.value)} /></label>
          <label>Value<input inputMode="decimal" placeholder="0.00" value={amount} onChange={(e) => setAmount(e.target.value)} /></label>
          <button type="submit" className="btn blue" disabled={!amount.trim()}>Add valuation</button>
        </form>
        {problem && <p className="err" role="alert" style={{ marginTop: 10 }}>{problem}</p>}
      </section>
    </div>
  );
}
