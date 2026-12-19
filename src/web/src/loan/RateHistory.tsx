import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, errorText, type BudgetApi } from '../api';
import type { Account, LoanRate } from '../api/types';
import { ignoreHeldEnter } from '../bankFeed/logic';
import { today } from '../clock';
import { shortDateYear, toIso } from '../dates';
import { parseRateBasisPoints } from '../money';
import { keys, refreshAfterWrite, useLoanRates } from '../queries';
import { useMayEdit } from '../budgets/access';
import { Dialog } from '../ui/Dialog';
import { useToast } from '../ui/Toast';
import { FRAME, rateChart, rateText } from './rates';

/**
 * A loan's rates over time (docs/SPEC.md 4.25; mockups/loan-details.html): the stepped line, every rate newest first with
 * Remove, and a row to add one. Each change is saved at once. Someone who may not change the budget has the line and the list alone
 * (SPEC 4.39).
 */
export function RateHistory({ account, onClose }: { account: Account; onClose: () => void }) {
  const { id, budgetId } = account;
  const { data: rates, error } = useLoanRates(budgetId, id);
  const qc = useQueryClient();
  const toast = useToast();
  const mayEdit = useMayEdit();
  const [rate, setRate] = useState('');
  const [from, setFrom] = useState('');
  // Said on the buttons rather than disabling them, which would lose the focus; the ref also stops a second press at once.
  const [busy, setBusy] = useState(false);
  const sending = useRef(false);
  const rateBox = useRef<HTMLInputElement>(null);
  // The box to add one, not the first Remove, which the window would choose.
  useEffect(() => { rateBox.current?.focus(); }, []);

  async function write(send: (b: BudgetApi) => Promise<LoanRate[]>, done?: () => void, removing?: string) {
    if (sending.current) return;
    sending.current = true;
    setBusy(true);
    const stale = [keys.loanRates(budgetId, id), keys.accounts(budgetId)];
    let list: LoanRate[] | undefined;
    try {
      list = await send(api.forBudget(budgetId));
    } catch (e) {
      toast(errorText(e));
    } finally {
      // Before the refresh, so a press made while it runs is never dropped.
      sending.current = false;
      setBusy(false);
    }
    if (list) {
      done?.();
      // The control pressed may have gone with its rate.
      rateBox.current?.focus();
      await refreshAfterWrite(qc, budgetId, stale, () => qc.setQueryData(keys.loanRates(budgetId, id), list));
      return;
    }
    // Refused, perhaps because the list on screen is out of date.
    await refreshAfterWrite(qc, budgetId, stale);
    const now = qc.getQueryData<LoanRate[]>(keys.loanRates(budgetId, id));
    if (removing && now && !now.some((r) => r.id === removing)) rateBox.current?.focus();
  }

  function add(e: FormEvent) {
    e.preventDefault();
    const rateBasisPoints = parseRateBasisPoints(rate);
    if (rateBasisPoints === null || !from) return toast('Enter a rate and the date it starts');
    void write((b) => b.addLoanRate(id, { fromDate: from, rateBasisPoints }), () => { setRate(''); setFrom(''); });
  }

  return (
    <Dialog label={`${account.name} rate history`} className="ld" onClose={onClose}>
      <h2>{account.name} rate history</h2>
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
                  {mayEdit && <td><button type="button" className="linkbtn" aria-disabled={busy || undefined} aria-label={`Remove ${rateText(r.rateBasisPoints)} ${start}`} onKeyDown={ignoreHeldEnter}
                    onClick={() => void write((b) => b.removeLoanRate(id, r.id), undefined, r.id)}>Remove</button></td>}
                </tr>
              );
            })}
          </tbody>
        </table>
      )}
      {mayEdit && <form className="rateadd" onSubmit={add} onKeyDown={ignoreHeldEnter}>
        <div className="field sm money">
          <label htmlFor="r-rate">Add a rate</label>
          <input ref={rateBox} id="r-rate" inputMode="decimal" placeholder="0.00" value={rate} onChange={(e) => setRate(e.target.value)} />
          <span className="unit">% a year</span>
        </div>
        <div className="field sm">
          <label htmlFor="r-from">From</label>
          <input id="r-from" type="date" value={from} onChange={(e) => setFrom(e.target.value)} />
        </div>
        <button className="btn ghost" type="submit" aria-disabled={busy || undefined}>Add</button>
      </form>}
      <div className="btnrow"><button type="button" className={mayEdit ? 'btn blue' : 'btn'} onClick={onClose}>Done</button></div>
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
  const runsOn = !!c.mark && c.mark.x < L + 80;
  const first = rateText(c.first.rateBasisPoints), start = shortDateYear(c.first.fromDate);
  return (
    <div className="ratechart" ref={wrap}>
      <svg viewBox={`0 0 ${W} ${H}`} role="img"
        aria-label={c.now ? `Interest rate from ${first} on ${start} to ${rateText(c.now.rateBasisPoints)} now` : `Interest rate ${first} from ${start}`}>
        {c.grid.map((g) => (
          <g key={g.label}><line x1={L} x2={W - R} y1={g.y} y2={g.y} stroke="var(--line)" /><text x={L - 8} y={g.y + 4} textAnchor="end">{g.label}</text></g>
        ))}
        {c.years.map((year) => <text key={year.label} x={year.x} y={H - 4} textAnchor="middle">{year.label}</text>)}
        <path d={c.path} fill="none" stroke="var(--now)" strokeWidth={2} strokeLinejoin="round" />
        <text className="val" x={c.start.x + 4} y={c.start.y - 8}>{first}</text>
        {c.mark && c.now && (
          <>
            <circle cx={c.mark.x} cy={c.mark.y} r={5} fill="var(--now)" stroke="var(--surface)" strokeWidth={2} />
            <text className="val" x={c.mark.x + (runsOn ? -4 : 4)} y={c.mark.y + 20} textAnchor={runsOn ? 'start' : 'end'}>{rateText(c.now.rateBasisPoints)} now</text>
          </>
        )}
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
