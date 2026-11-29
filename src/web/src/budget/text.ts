// The words the budget page puts beside the figures.
import type { Account, BudgetCategory, Cents, IsoMonth, NeedMode, ScheduledItem, Weekday } from '../api/types';
import { countWeekday, dayText, longDate, monthName, parseIso, weekdayPlural } from '../dates';
import { formatMoney } from '../money';
import { aboutDollars, scheduleText, splitRepayment } from './logic';

export interface TextContext {
  month: IsoMonth;
  weeksInMonth: number;
  weekCountWeekday: Weekday;
  scheduled: Map<string, ScheduledItem>;
  accounts: Account[];
}

const billOf = (c: BudgetCategory, ctx: TextContext): ScheduledItem | undefined =>
  c.need?.kind === 'bill' && c.need.scheduledItemId ? ctx.scheduled.get(c.need.scheduledItemId) : undefined;

const PERIODS_A_YEAR = { weekly: 52, fortnightly: 26, monthly: 12 } as const;

/** "$400 a week", "$420.00 every 3 months", "4 line items". */
export function cadenceText(c: BudgetCategory, ctx: TextContext): string {
  if (c.items.length) return c.items.length === 1 ? '1 line item' : `${c.items.length} line items`;
  const need = c.need;
  if (!need) return c.kind === 'cardPayment' ? 'Fills from card spending' : 'No need set';
  if (need.kind === 'weekly') return `${formatMoney(need.amountCents, true)} a week`;
  if (need.kind === 'monthly') return `${formatMoney(need.amountCents, true)} a month`;
  const bill = billOf(c, ctx);
  return bill ? `${formatMoney(need.amountCents)} ${scheduleText(bill)}` : `${formatMoney(need.amountCents)} bill`;
}

/** "Due Mon 22 Dec", or nothing. */
export const dueText = (c: BudgetCategory): string => (c.dueDate ? `Due ${dayText(c.dueDate)}` : '');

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
  if (need.kind === 'weekly') {
    const next = nextMonth(ctx.month);
    const nextWeeks = countWeekday(next.first, next.after, ctx.weekCountWeekday);
    const days = weekdayPlural(ctx.weekCountWeekday);
    const figure = need.amountCents * ctx.weeksInMonth;
    return `${formatMoney(need.amountCents, true)} a week × ${ctx.weeksInMonth} ${days} in ${month} = ${formatMoney(figure, true)}. ` +
      modeText(need.mode, figure, monthNeededCents) +
      ` ${next.name} has ${nextWeeks} ${days}, so its weekly figure will be ${formatMoney(need.amountCents * nextWeeks, true)}.`;
  }
  if (need.kind === 'monthly') return `${formatMoney(need.amountCents, true)} every month. ` + modeText(need.mode, need.amountCents, monthNeededCents);

  const bill = billOf(c, ctx);
  const amount = need.amountCents;
  const due = c.bill?.nextDue ?? c.dueDate;
  const everyN = !bill || bill.schedule.pattern === 'everyNWeeks' || bill.schedule.pattern === 'twiceMonthly' ? 0 : bill.schedule.everyN ?? 1;
  if (everyN > 1 && due) {
    return `${formatMoney(amount)} is due ${longDate(due)}. ${formatMoney(Math.max(0, c.figures.availableCents))} is already set aside, so ${formatMoney(monthNeededCents)} a month gets it there on time.`;
  }
  if (due && due.slice(0, 7) < ctx.month) return `${formatMoney(amount)} was due ${longDate(due)} and has not been paid, so ${month} needs ${formatMoney(monthNeededCents)}.`;
  return `${formatMoney(monthNeededCents)} of ${formatMoney(amount)} payments ${monthNeededCents === amount ? 'falls' : 'is still needed'} in ${month}.`;
}
