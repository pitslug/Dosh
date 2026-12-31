// The words the budget page puts beside the figures.
import type { Account, BudgetBill, BudgetBuffer, BudgetCategory, Cents, IsoMonth, NeedMode, ScheduledItem, Weekday } from '../api/types';
import { BUFFER_TEXT } from '../labels';
import { dayMonth, monthName, weekdayPlural } from '../dates';
import { formatMoney } from '../money';
import { aboutDollars, isSavings, scheduleText, splitRepayment } from './logic';

export interface TextContext {
  month: IsoMonth;
  weeksInMonth: number;
  weekCountWeekday: Weekday;
  scheduled: Map<string, ScheduledItem>;
  accounts: Account[];
  /** The month read's monthly buffer (SPEC 4.9), if any. */
  buffer?: BudgetBuffer | null;
  /** False for someone who may not change the budget (SPEC 4.39): the words then leave out what to do. */
  mayEdit: boolean;
  /** Whether a savings category's need reads as saving (SPEC 4.46). The Android app leaves it out: it reads no priority (contract.json). */
  savings?: boolean;
}

const billOf = (c: BudgetCategory, ctx: TextContext): ScheduledItem | undefined =>
  c.need?.kind === 'bill' && c.need.scheduledItemId ? ctx.scheduled.get(c.need.scheduledItemId) : undefined;

const PERIODS_A_YEAR = { weekly: 52, fortnightly: 26, monthly: 12 } as const;

/** A need's amount in words: whole dollars when it is whole, cents when it has any, so $25.20 never reads as $25. */
const needMoney = (cents: Cents): string => formatMoney(cents, cents % 100 === 0);

/** "$400 a week", "$25.20 a week", "$420.00 every 3 months", "4 line items". */
export function cadenceText(c: BudgetCategory, ctx: TextContext): string {
  if (c.items.length) return c.items.length === 1 ? '1 line item' : `${c.items.length} line items`;
  const need = c.need;
  // Savings (SPEC 4.46): what is put away and how often.
  const saves = !!ctx.savings && isSavings(c.priority);
  if (!need) return c.kind === 'cardPayment' ? 'Fills from card spending' : saves ? 'Savings' : 'No need set';
  if (need.kind === 'buffer') {
    // In a long month, what Release would take back; otherwise what the buffer is for.
    const release = ctx.buffer?.categoryId === c.id ? ctx.buffer.releaseCents ?? 0 : 0;
    return release > 0 ? BUFFER_TEXT.releasesSub(formatMoney(release), monthName(ctx.month)) : BUFFER_TEXT.shortSub;
  }
  const saving = saves ? 'Saving ' : '';
  if (need.kind === 'weekly') return `${saving}${needMoney(need.amountCents)} a week`;
  if (need.kind === 'fortnightly') return `${saving}${needMoney(need.amountCents)} a fortnight`;
  if (need.kind === 'monthly') return `${saving}${needMoney(need.amountCents)} a month`;
  const bill = billOf(c, ctx);
  return bill ? `${formatMoney(need.amountCents)} ${scheduleText(bill)}` : `${formatMoney(need.amountCents)} by a date`;
}

/** "Due 19 January": the viewed month's due date from the server (SPEC 4.15), or nothing. */
export const dueText = (c: BudgetCategory): string => (c.bill?.dueDate ? `Due ${dayMonth(c.bill.dueDate)}` : '');

/**
 * What a snooze does not change for a need by a date (SPEC 4.47); nothing for any other need. Nothing either once the
 * month's date has passed (`dueDate` before the need's next date, or no next date left): nothing is ever overdue.
 */
export function snoozeNote(c: BudgetCategory, month: IsoMonth): string {
  const { dueDate = null, nextDue = null } = c.bill ?? {};
  if (!dueDate) return '';
  if (!dueDate.startsWith(month)) return 'The months left will ask for more.';
  return nextDue !== null && dueDate >= nextDue ? `It is still due ${dayMonth(dueDate)}.` : '';
}

/**
 * The explain panel's sentence for a need by a date, built only from the server's fields (SPEC 4.15): "$280.00 of $420.00
 * counted towards 19 January; 2 months left, this one included." No arithmetic here.
 */
export function assignedText(bill: BudgetBill, month: IsoMonth): string {
  if (!bill.nextDue) return 'Not active.';
  if (bill.dueDate === null || bill.assignedCents === null || bill.targetCents === null || bill.monthsLeft === null || bill.dueCount === null) {
    return `Nothing is asked for in ${monthName(month)}: its first cycle has not begun.`;
  }
  const towards = bill.dueCount > 1 ? `${bill.dueCount} dates in ${monthName(bill.dueDate.slice(0, 7))}` : dayMonth(bill.dueDate);
  const left = bill.monthsLeft === 1 ? '1 month' : `${bill.monthsLeft} months`;
  return `${formatMoney(bill.assignedCents)} of ${formatMoney(bill.targetCents)} counted towards ${towards}; ${left} left, this one included.`;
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
  // Said only when it changes the figure: one short line, not a paragraph (owner, 3 December 2026).
  if (mode === 'setAside') return '';
  const leftOver = figureCents - monthNeededCents;
  if (leftOver <= 0) return '';
  if (monthNeededCents === 0) return ' Enough was left over, so it needs nothing more.';
  return ` ${formatMoney(leftOver)} was left over, so it needs ${formatMoney(monthNeededCents)}.`;
}

/**
 * The explain panel's paragraph: why this category needs what it needs.
 * `monthNeededCents` is the category's Needed for the whole month.
 */
export function whyText(c: BudgetCategory, ctx: TextContext, monthNeededCents: Cents): string {
  if (c.items.length) return ctx.mayEdit ? 'Total of its line items. Allocate to them, not here.' : 'Total of its line items.';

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
  // No need: the line above the panel already says so ("No need set"), so there is no paragraph.
  if (!need) return '';
  if (need.kind === 'buffer') return BUFFER_TEXT.about;
  // The month figure is the server's (`monthFigureCents`, SPEC 4.6), with its rounding; the weeks are the read's own count.
  // Without one, the sentence says no figure and nothing about money left over, never $0.
  const figure = need.monthFigureCents ?? null;
  const equals = figure === null ? '.' : ` = ${needMoney(figure)}.`;
  const left = figure === null ? '' : modeText(need.mode, figure, monthNeededCents);
  if (need.kind === 'weekly') return `${needMoney(need.amountCents)} a week × ${ctx.weeksInMonth} ${weekdayPlural(ctx.weekCountWeekday)}${equals}` + left;
  // Half the amount for each week, a half cent rounded up by the server (SPEC 2.2). Cents are shown when there are any,
  // since the rounding is part of the figure.
  if (need.kind === 'fortnightly') return `Half of ${needMoney(need.amountCents)} a fortnight × ${ctx.weeksInMonth} ${weekdayPlural(ctx.weekCountWeekday)}${equals}` + left;
  if (need.kind === 'monthly') return `${needMoney(need.amountCents)} every month.` + left;

  return c.bill ? assignedText(c.bill, ctx.month) : 'Not active.';
}
