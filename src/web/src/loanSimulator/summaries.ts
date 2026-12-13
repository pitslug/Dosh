// The one line a folded group of the simulator's inputs shows (docs/SPEC.md 4.27, "The inputs' layout"). It only says back
// what was typed, money boxes formatted as money; it works out no figure.
import { formatMoney, parseAmountEntry } from '../money';
import type { SimForm } from './form';
import { PERIOD } from './words';

/** A money box's text said back as money ("$650,000.00"), or as typed when it does not read; null when empty. Works out nothing. */
function typedMoney(text: string): string | null {
  const t = text.trim();
  if (!t) return null;
  const cents = parseAmountEntry(t, 0);
  return cents === null ? t : formatMoney(cents);
}

/** Folded Loan details' line: "$650,000.00 at 6.10%, paid fortnightly". Only what was typed. */
export function detailsSummary(form: SimForm): string {
  const rate = form.rate.trim();
  return `${typedMoney(form.balance) ?? 'No balance'} at ${rate ? `${rate}%` : 'no rate'}, paid ${form.freq}`;
}

/** Folded Strategy's line: "Paying $2,100.00 a fortnight, $1,500.00 into the offset each month, 1 lump sum, debt recycling on". */
export function strategySummary(form: SimForm): string {
  const per = PERIOD[form.freq], pay = typedMoney(form.repayment), into = typedMoney(form.offsetMonthly), lumps = form.lumps.length;
  return [
    pay ? `Paying ${pay} a ${per}` : 'Paying the minimum',
    into ? `${into} into the offset each month` : '',
    lumps ? `${lumps} lump sum${lumps > 1 ? 's' : ''}` : '',
    form.advanced && form.drOn ? 'debt recycling on' : '',
  ].filter(Boolean).join(', ');
}
