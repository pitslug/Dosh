// Pure budget-page logic. Engine figures come from the API; this only adds up
// and words what the page shows.
import { countWeekday, parseIso } from '../dates';
import { formatMoney } from '../money';
import type { BudgetCategory, BudgetGroup, BudgetPay, Cents, Scale, ScheduledItem, Weekday } from '../api/types';

/** Leaf categories (the ones money is allocated to) in display order. */
export function leaves(groups: BudgetGroup[]): BudgetCategory[] {
  return groups.flatMap((g) => g.categories.flatMap((c) => (c.items.length ? c.items : [c])));
}

export function findCategory(groups: BudgetGroup[], id: string): BudgetCategory | undefined {
  for (const g of groups) for (const c of g.categories) {
    if (c.id === id) return c;
    const item = c.items.find((i) => i.id === id);
    if (item) return item;
  }
  return undefined;
}

/**
 * The Underfunded headline: total still needed this month, and how much of it
 * Unallocated can cover. `groups` must be month-scale figures.
 */
export function underfundedSummary(groups: BudgetGroup[], unallocatedCents: Cents): { totalCents: Cents; canFundCents: Cents } {
  const totalCents = leaves(groups).reduce((t, c) => t + Math.max(0, c.figures.underfundedCents), 0);
  return { totalCents, canFundCents: Math.min(totalCents, Math.max(0, unallocatedCents)) };
}

/** Money can be allocated to a leaf. A payment category with no need fills itself and is not typed into. */
export function canAllocate(c: BudgetCategory): boolean {
  if (c.items.length) return false;
  return !(c.kind !== 'normal' && c.need === null);
}

const DIVISOR: Record<Scale, bigint> = { week: 52n, fortnight: 26n, month: 12n, year: 1n };

/** Occurrences a year of a schedule, as an exact fraction (SPEC 2.1). */
export function occurrencesPerYear(item: ScheduledItem): { n: bigint; d: bigint } {
  const every = BigInt(Math.max(1, item.schedule.everyN ?? 1));
  switch (item.schedule.pattern) {
    case 'everyNWeeks': return { n: 52n, d: every };
    case 'twiceMonthly': return { n: 24n, d: 1n };
    default: return { n: 12n, d: every };
  }
}

function divRound(num: bigint, den: bigint): bigint {
  const neg = num < 0n;
  const a = neg ? -num : num;
  let q = a / den;
  if ((a % den) * 2n >= den) q += 1n;
  return neg ? -q : q;
}

/**
 * Pay at the Plan scale: each active pay annualised then divided by 52, 26, 12
 * or 1, rounded half away from zero (SPEC 2.3, "Pay uses the same sum").
 */
export function planPayCents(items: ScheduledItem[], scale: Scale): Cents {
  return items
    .filter((i) => i.kind === 'pay' && i.isActive)
    .reduce((t, i) => {
      const per = occurrencesPerYear(i);
      return t + Number(divRound(BigInt(i.amountCents) * per.n, per.d * DIVISOR[scale]));
    }, 0);
}

/** "12.3%", worked in integers. Empty when there is no pay to compare with. */
export function shareOfPay(planCents: Cents, payCents: Cents): string {
  if (payCents <= 0) return '';
  const tenths = Number(divRound(BigInt(planCents) * 1000n, BigInt(payCents)));
  const sign = tenths < 0 ? '-' : '';
  const a = Math.abs(tenths);
  return `${sign}${Math.floor(a / 10)}.${a % 10}%`;
}

/**
 * The pay the Now figures count weeks towards: the largest pay, the earliest if
 * two are equal. Weeks are counted as the budget's week-count weekday falling
 * from today up to (not including) the pay date.
 */
export function weeksToMainPay(pays: BudgetPay[], today: Date, weekday: Weekday): { name: string; weeks: number } | null {
  const main = [...pays].sort((a, b) => b.amountCents - a.amountCents || a.nextDate.localeCompare(b.nextDate))[0];
  if (!main) return null;
  return { name: main.name, weeks: countWeekday(today, parseIso(main.nextDate), weekday) };
}

export function nextPay(pays: BudgetPay[]): BudgetPay | undefined {
  return [...pays].sort((a, b) => a.nextDate.localeCompare(b.nextDate))[0];
}

/**
 * Interest and principal of one repayment (SPEC 2.5):
 * interest = owing x rate / (10000 x periods a year), half away from zero.
 */
export function splitRepayment(owingCents: Cents, rateBasisPoints: number, periodsPerYear: number, repaymentCents: Cents): { interestCents: Cents; principalCents: Cents } {
  const interest = Number(divRound(BigInt(Math.max(0, owingCents)) * BigInt(rateBasisPoints), 10000n * BigInt(periodsPerYear)));
  return { interestCents: interest, principalCents: repaymentCents - interest };
}

/** "$1,890": a figure rounded to the nearest whole dollar, for "about" statements. */
export function aboutDollars(cents: Cents): string {
  return formatMoney(Number(divRound(BigInt(cents), 100n)) * 100, true);
}

const EVERY_MONTHS: Record<number, string> = { 1: 'every month', 2: 'every 2 months', 3: 'every 3 months', 6: 'every 6 months', 12: 'every year' };

/** How a bill's schedule reads after its amount: "every 3 months", "every fortnight". */
export function scheduleText(item: ScheduledItem): string {
  const n = item.schedule.everyN ?? 1;
  switch (item.schedule.pattern) {
    case 'everyNWeeks': return n === 1 ? 'every week' : n === 2 ? 'every fortnight' : `every ${n} weeks`;
    case 'twiceMonthly': return 'twice a month';
    default: return EVERY_MONTHS[n] ?? `every ${n} months`;
  }
}
