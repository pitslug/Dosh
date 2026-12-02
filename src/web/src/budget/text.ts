// The words the budget page puts beside the figures.
import type { Account, BudgetBill, BudgetBuffer, BudgetCategory, Cents, IsoMonth, NeedMode, ScheduledItem, Weekday } from '../api/types';
import { BUFFER_TEXT } from '../labels';
import { countWeekday, dayMonth, monthName, parseIso, weekdayPlural } from '../dates';
import { formatMoney } from '../money';
import { aboutDollars, scheduleText, splitRepayment } from './logic';

export interface TextContext {
  month: IsoMonth;
  weeksInMonth: number;
  weekCountWeekday: Weekday;
  scheduled: Map<string, ScheduledItem>;
  accounts: Account[];
  /** The month read's monthly buffer (SPEC 4.9), if any. */
  buffer?: BudgetBuffer | null;
}

const billOf = (c: BudgetCategory, ctx: TextContext): ScheduledItem | undefined =>
  c.need?.kind === 'bill' && c.need.scheduledItemId ? ctx.scheduled.get(c.need.scheduledItemId) : undefined;

const PERIODS_A_YEAR = { weekly: 52, fortnightly: 26, monthly: 12 } as const;

/** "$400 a week", "$420.00 every 3 months", "4 line items". */
export function cadenceText(c: BudgetCategory, ctx: TextContext): string {
  if (c.items.length) return c.items.length === 1 ? '1 line item' : `${c.items.length} line items`;
  const need = c.need;
  if (!need) return c.kind === 'cardPayment' ? 'Fills from card spending' : 'No need set';
  if (need.kind === 'buffer') {
    // In a long month, what Release would take back; otherwise what the buffer is for.
    const release = ctx.buffer?.categoryId === c.id ? ctx.buffer.releaseCents ?? 0 : 0;
    return release > 0 ? BUFFER_TEXT.releasesSub(formatMoney(release), monthName(ctx.month)) : BUFFER_TEXT.shortSub;
  }
  if (need.kind === 'weekly') return `${formatMoney(need.amountCents, true)} a week`;
  if (need.kind === 'fortnightly') return `${formatMoney(need.amountCents, true)} a fortnight`;
  if (need.kind === 'monthly') return `${formatMoney(need.amountCents, true)} a month`;
  const bill = billOf(c, ctx);
  return bill ? `${formatMoney(need.amountCents)} ${scheduleText(bill)}` : `${formatMoney(need.amountCents)} by a date`;
}

/** "Due 19 January": the viewed month's due date from the server (SPEC 4.15), or nothing. */
export const dueText = (c: BudgetCategory): string => (c.bill?.dueDate ? `Due ${dayMonth(c.bill.dueDate)}` : '');

/**
 * The explain panel's sentence for a need by a date, built only from the server's fields (SPEC 4.15): "$280.00 of $420.00
 * assigned towards 19 January; 2 months left, this one included." No arithmetic here.
 */
export function assignedText(bill: BudgetBill, month: IsoMonth): string {
  if (!bill.nextDue) return 'Not active.';
  if (bill.dueDate === null || bill.assignedCents === null || bill.targetCents === null || bill.monthsLeft === null || bill.dueCount === null) {
    return `Nothing is asked for in ${monthName(month)}: its first cycle has not begun.`;
  }
  const towards = bill.dueCount > 1 ? `${bill.dueCount} dates in ${monthName(bill.dueDate.slice(0, 7))}` : dayMonth(bill.dueDate);
  const left = bill.monthsLeft === 1 ? '1 month' : `${bill.monthsLeft} months`;
  return `${formatMoney(bill.assignedCents)} of ${formatMoney(bill.targetCents)} assigned towards ${towards}; ${left} left, this one included.`;
}

function nextMonth(month: IsoMonth): { first: Date; after: Date; name: string } {
  const first = parseIso(month + '-01');
  const next = new Date(first.getFullYear(), first.getMonth() + 1, 1);
  const after = new Date(first.getFullYear(), first.getMonth() + 2, 1);
  return { first: next, after, name: monthName(`${next.getFullYear()}-${String(next.getMonth() + 1).padStart(2, '0')}`) };
}

function rateText(bps: number): string {
  const frac = String(bps % 100).padStart(2, '0').replace(/0+$/, '');
  return `${Math.floor(bps / 100)}${frac ? '.' + frac : ''}%`;
}

/**
 * What the need's mode does to this month's figure, from server figures only:
 * the left-over is the month's figure less the server's Needed, shown only when
 * it is positive and the mode is top up.
 */
function modeText(mode: NeedMode | null, figureCents: Cents, monthNeededCents: Cents): string {
  if (mode === 'setAside') return 'All of it is set aside again, whatever was left over.';
  const leftOver = figureCents - monthNeededCents;
  if (leftOver <= 0) return 'Money left over from last month counts towards it.';
  if (monthNeededCents === 0) return 'Enough was left over from last month, so it needs nothing more.';
  return `${formatMoney(leftOver)} was left over, so ${formatMoney(monthNeededCents)} tops it up.`;
}

/**
 * The explain panel's paragraph: why this category needs what it needs.
 * `monthNeededCents` is the category's Needed for the whole month.
 */
export function whyText(c: BudgetCategory, ctx: TextContext, monthNeededCents: Cents): string {
  const month = monthName(ctx.month);
  if (c.items.length) return `Adds up its ${c.items.length} line items. Money is allocated to the line items, not here.`;

  if (c.kind === 'loanPayment' || c.kind === 'cardPayment') {
    const owner = ctx.accounts.find((a) => a.paymentCategoryId === c.id);
    const ownerText = owner ? `Owned by the ${owner.name} account.` : 'Owned by its account.';
    if (c.kind === 'cardPayment') return `${ownerText} Fills itself when you spend on the card from a funded category.`;
    const loan = owner?.loan;
    if (!owner || !loan || loan.rateBasisPoints === null) return ownerText;
    const offset = loan.offsetAccountId ? ctx.accounts.find((a) => a.id === loan.offsetAccountId) : undefined;
    const owing = -owner.balanceCents - Math.max(0, offset?.balanceCents ?? 0);
    const split = splitRepayment(owing, loan.rateBasisPoints, PERIODS_A_YEAR[loan.frequency], loan.repaymentCents);
    return `${ownerText} Splits into about ${aboutDollars(split.interestCents)} interest and ${aboutDollars(split.principalCents)} principal at ${rateText(loan.rateBasisPoints)}${offset ? `, after the ${offset.name} balance` : ''}.`;
  }

  const need = c.need;
  if (!need) return 'No need is set for this category, so it asks for nothing.';
  if (need.kind === 'buffer') return BUFFER_TEXT.about;
  if (need.kind === 'weekly') {
    const next = nextMonth(ctx.month);
    const nextWeeks = countWeekday(next.first, next.after, ctx.weekCountWeekday);
    const days = weekdayPlural(ctx.weekCountWeekday);
    const figure = need.amountCents * ctx.weeksInMonth;
    return `${formatMoney(need.amountCents, true)} a week × ${ctx.weeksInMonth} ${days} in ${month} = ${formatMoney(figure, true)}. ` +
      modeText(need.mode, figure, monthNeededCents) +
      ` ${next.name} has ${nextWeeks} ${days}, so its weekly figure will be ${formatMoney(need.amountCents * nextWeeks, true)}.`;
  }
  if (need.kind === 'fortnightly') {
    // Half the amount for each week, a half cent rounded up, as the server works it (SPEC 2.2). Cents are shown when
    // there are any, since the rounding is part of the figure.
    const half = (weeks: number) => Math.ceil((need.amountCents * weeks) / 2);
    const money = (cents: Cents) => formatMoney(cents, cents % 100 === 0);
    const next = nextMonth(ctx.month);
    const nextWeeks = countWeekday(next.first, next.after, ctx.weekCountWeekday);
    const days = weekdayPlural(ctx.weekCountWeekday);
    const figure = half(ctx.weeksInMonth);
    return `Half of ${money(need.amountCents)} a fortnight × ${ctx.weeksInMonth} ${days} in ${month} = ${money(figure)}. ` +
      modeText(need.mode, figure, monthNeededCents) +
      ` ${next.name} has ${nextWeeks} ${days}, so its figure will be ${money(half(nextWeeks))}.`;
  }
  if (need.kind === 'monthly') return `${formatMoney(need.amountCents, true)} every month. ` + modeText(need.mode, need.amountCents, monthNeededCents);

  return c.bill ? assignedText(c.bill, ctx.month) : 'Not active.';
}
