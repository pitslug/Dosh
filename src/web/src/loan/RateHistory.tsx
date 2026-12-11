import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, errorText, type BudgetApi } from '../api';
import type { Account, LoanRate } from '../api/types';
import { ignoreHeldEnter } from '../bankFeed/logic';
import { today } from '../clock';
import { shortDateYear, toIso } from '../dates';
import { parseRateBasisPoints } from '../money';
import { keys, refreshAfterWrite, useLoanRates } from '../queries';
import { Dialog } from '../ui/Dialog';
import { useToast } from '../ui/Toast';
import { FRAME, rateChart, rateText } from './rates';

/**
 * A loan's rates over time (docs/SPEC.md 4.25; mockups/loan-details.html): the stepped line, every rate newest first with
 * Remove, and a row to add one. Each change is saved at once.
 */
export function RateHistory({ account, onClose }: { account: Account; onClose: () => void }) {
  const { id, budgetId } = account;
  const { data: rates, error } = useLoanRates(budgetId, id);
  const qc = useQueryClient();
  const toast = useToast();
  const [rate, setRate] = useState('');
  const [from, setFrom] = useState('');
  const [busy, setBusy] = useState(false);
  const rateBox = useRef<HTMLInputElement>(null);
  // The box to add one, not the first Remove, which the window would choose.
  useEffect(() => { rateBox.current?.focus(); }, []);

  async function write(send: (b: BudgetApi) => Promise<LoanRate[]>, done?: () => void) {
    if (busy) return;
    setBusy(true);
    let list: LoanRate[];
    try {
      list = await send(api.forBudget(budgetId));
    } catch (e) {
      return toast(errorText(e));
    } finally {
      setBusy(false);
    }
    done?.();
    // The control pressed may have gone with its rate.
    rateBox.current?.focus();
    await refreshAfterWrite(qc, budgetId, [keys.loanRates(budgetId, id), keys.accounts(budgetId)], () => qc.setQueryData(keys.loanRates(budgetId, id), list));
  }

  function add(e: FormEvent) {
    e.preventDefault();
    const rateBasisPoints = parseRateBasisPoints(rate);
    if (rateBasisPoints === null || !from) return toast('Enter a rate and the date it starts');
    void write((b) => b.addLoanRate(id, { fromDate: from, rateBasisPoints }), () => { setRate(''); setFrom(''); });
  }

  return (
    <Dialog label={`${account.name} interest rate`} className="ld" onClose={onClose}>
      <h2>{account.name} interest rate</h2>
      {error && !rates && <p className="err" role="alert">{error.message}</p>}
      {rates && rates.length > 0 && <RateChart rates={rates} />}
      {rates && (
        <table className="ratelist">
          <tbody>
            {[...rates].reverse().map((r) => {
              const start = `from ${shortDateYear(r.fromDate)}`;
              return (
                <tr key={r.id}>
                  <td><b>{rateText(r.rateBasisPoints)}</b></td>
                  <td>{start}</td>
                  <td><button type="button" className="linkbtn" disabled={busy} aria-label={`Remove ${rateText(r.rateBasisPoints)} ${start}`} onKeyDown={ignoreHeldEnter}
                    onClick={() => void write((b) => b.removeLoanRate(id, r.id))}>Remove</button></td>
                </tr>
              );
            })}
          </tbody>
        </table>
      )}
      <form className="rateadd" onSubmit={add} onKeyDown={ignoreHeldEnter}>
        <div className="field sm money">
          <label htmlFor="r-rate">Add a rate</label>
          <input ref={rateBox} id="r-rate" inputMode="decimal" placeholder="0.00" value={rate} onChange={(e) => setRate(e.target.value)} />
          <span className="unit">% a year</span>
        </div>
        <div className="field sm">
          <label htmlFor="r-from">From</label>
          <input id="r-from" type="date" value={from} onChange={(e) => setFrom(e.target.value)} />
        </div>
        <button className="btn ghost" type="submit" disabled={busy}>Add</button>
      </form>
      <div className="btnrow"><button type="button" className="btn blue" onClick={onClose}>Done</button></div>
    </Dialog>
  );
}

/** One series, so no legend; its values are in the list under it. */
function RateChart({ rates }: { rates: LoanRate[] }) {
  const { W, H, L, R, T, B } = FRAME;
  const c = rateChart(rates, toIso(today()));
  const wrap = useRef<HTMLDivElement>(null);
  const [tip, setTip] = useState<{ rate: LoanRate; left: number; top: number } | null>(null);
  // Near the left edge the label for now runs on from its mark rather than up to it.
  const runsOn = c.mark.x < L + 80;
  return (
    <div className="ratechart" ref={wrap}>
      <svg viewBox={`0 0 ${W} ${H}`} role="img"
        aria-label={`Interest rate from ${rateText(c.first.rateBasisPoints)} on ${shortDateYear(c.first.fromDate)} to ${rateText(c.now.rateBasisPoints)} now`}>
        {c.grid.map((g) => (
          <g key={g.label}><line x1={L} x2={W - R} y1={g.y} y2={g.y} stroke="var(--line)" /><text x={L - 8} y={g.y + 4} textAnchor="end">{g.label}</text></g>
        ))}
        {c.years.map((year) => <text key={year.label} x={year.x} y={H - 4} textAnchor="middle">{year.label}</text>)}
        <path d={c.path} fill="none" stroke="var(--now)" strokeWidth={2} strokeLinejoin="round" />
        <circle cx={c.mark.x} cy={c.mark.y} r={5} fill="var(--now)" stroke="var(--surface)" strokeWidth={2} />
        <text className="val" x={c.start.x + 4} y={c.start.y - 8}>{rateText(c.first.rateBasisPoints)}</text>
        <text className="val" x={c.mark.x + (runsOn ? -4 : 4)} y={c.mark.y + 20} textAnchor={runsOn ? 'start' : 'end'}>{rateText(c.now.rateBasisPoints)} now</text>
        <rect className="hit" x={L} y={T} width={W - L - R} height={H - T - B} fill="transparent" onMouseLeave={() => setTip(null)}
          onMouseMove={(e) => {
            const hit = e.currentTarget.getBoundingClientRect(), box = wrap.current?.getBoundingClientRect();
            if (hit.width && box) setTip({ rate: c.rateAt((e.clientX - hit.left) / hit.width), left: e.clientX - box.left, top: e.clientY - box.top });
          }} />
      </svg>
      {tip && <div className="tip" style={{ left: tip.left, top: tip.top }}>{rateText(tip.rate.rateBasisPoints)} from {shortDateYear(tip.rate.fromDate)}</div>}
    </div>
  );
}
