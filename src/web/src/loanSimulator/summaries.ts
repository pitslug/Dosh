// The one line a folded group of the simulator's inputs shows (docs/SPEC.md 4.27, "The inputs' layout"). It only says back
// what was typed, money boxes formatted as money; it works out no figure.
import { formatMoney, parseAmountEntry } from '../money';
import type { SimForm } from './form';
import { PERIOD } from './words';

/** A money box's text said back as money ("$650,000.00"); null when it is empty or does not read (as the mock-up). Works out nothing. */
function typedCents(text: string): number | null {
  const t = text.trim();
  return t ? parseAmountEntry(t, 0) : null;
}
const typedMoney = (text: string): string | null => { const c = typedCents(text); return c === null ? null : formatMoney(c); };

/** Folded Loan details' line: "$650,000.00 at 6.10%, paid fortnightly". Only what was typed. */
export function detailsSummary(form: SimForm): string {
  const rate = form.rate.replace(/[\s%]+$/, '').trim();
  return `${typedMoney(form.balance) ?? 'No balance'} at ${rate ? `${rate}%` : 'no rate'}, paid ${form.freq}`;
}

/** Folded Strategy's line: "Paying $2,100.00 a fortnight, $1,500.00 into the offset each month, 1 lump sum, debt recycling on". */
export function strategySummary(form: SimForm): string {
  const per = PERIOD[form.freq], pay = typedMoney(form.repayment), lumps = form.lumps.length;
  const intoCents = typedCents(form.offsetMonthly), into = intoCents ? formatMoney(intoCents) : null;
  return [
    pay ? `Paying ${pay} a ${per}` : 'Paying the minimum',
    into ? `${into} into the offset each month` : '',
    lumps ? `${lumps} lump sum${lumps > 1 ? 's' : ''}` : '',
    form.advanced && form.drOn ? 'debt recycling on' : '',
  ].filter(Boolean).join(', ');
}
