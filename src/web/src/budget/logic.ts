// Pure budget-page logic. Engine figures come from the API; this only adds up
// and words what the page shows.
import { formatMoney } from '../money';
import { monthName } from '../dates';
import type { BudgetBuffer, BudgetCategory, BudgetGroup, BudgetMonth, PeriodPart, BudgetPay, Cents, LoanFrequency, Priority, Schedule, ScheduledItem } from '../api/types';

/** Leaf categories (the ones money is allocated to) in display order. */
export function leaves(groups: BudgetGroup[]): BudgetCategory[] {
  return groups.flatMap((g) => g.categories.flatMap((c) => (c.items.length ? c.items : [c])));
}

/** The budget without hidden categories and line items (a hidden category hides its line items too). */
export function visibleGroups(groups: BudgetGroup[]): BudgetGroup[] {
  return groups.map((g) => ({
    ...g,
    categories: g.categories.filter((c) => !c.isHidden).map((c) => (c.items.length ? { ...c, items: c.items.filter((i) => !i.isHidden) } : c)),
  }));
}

/** Why the budget page has no category to show, from the budget as the server sent it (hidden ones included). */
export type EmptyReason = 'noGroups' | 'noCategories' | 'allHidden';

/** Null while any category shows. Decided from every group and category, not from what is left once hidden ones go. */
export function emptyReason(groups: BudgetGroup[]): EmptyReason | null {
  if (!groups.length) return 'noGroups';
  if (groups.every((g) => g.categories.length === 0)) return 'noCategories';
  if (visibleGroups(groups).every((g) => g.categories.length === 0)) return 'allHidden';
  return null;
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
 * The Underfunded headline: total still needed this month by the visible leaves
 * (Fund underfunded skips hidden ones), and how much of it Unallocated can cover.
 * `underfundedCents` is a month figure at every scale (SPEC 4.9).
 */
export function underfundedSummary(groups: BudgetGroup[], unallocatedCents: Cents): { totalCents: Cents; canFundCents: Cents } {
  const totalCents = leaves(visibleGroups(groups)).reduce((t, c) => t + Math.max(0, c.figures.underfundedCents), 0);
  return { totalCents, canFundCents: Math.min(totalCents, Math.max(0, unallocatedCents)) };
}

/**
 * Money can be allocated to any leaf, payment categories included: allocating to
 * a card's payment category is how card debt from before the budget is paid down.
 */
export function canAllocate(c: BudgetCategory): boolean {
  return c.items.length === 0;
}

function divRound(num: bigint, den: bigint): bigint {
  const neg = num < 0n;
  const a = neg ? -num : num;
  let q = a / den;
  if ((a % den) * 2n >= den) q += 1n;
  return neg ? -q : q;
}

/** "12.3%", worked in integers. Empty when there is no pay to compare with. */
export function shareOfPay(planCents: Cents, payCents: Cents): string {
  if (payCents <= 0) return '';
  const tenths = Number(divRound(BigInt(planCents) * 1000n, BigInt(payCents)));
  const sign = tenths < 0 ? '-' : '';
  const a = Math.abs(tenths);
  return `${sign}${Math.floor(a / 10)}.${a % 10}%`;
}

/** The soonest pay with a next date. */
export function nextPay(pays: BudgetPay[]): (BudgetPay & { nextDate: string }) | undefined {
  return pays.filter((p): p is BudgetPay & { nextDate: string } => p.nextDate !== null).sort((a, b) => a.nextDate.localeCompare(b.nextDate))[0];
}

/**
 * The confirmation after Fund underfunded: how much went where and, when
 * Unallocated ran out, which categories are still short and by how much (up to
 * three named, then "and N more").
 */
export function fundMessage(
  r: { allocatedCents: Cents; funded: { categoryId: string }[]; leftShort: { categoryId: string; amountCents: Cents }[] },
  nameOf: (id: string) => string,
): string {
  const n = r.funded.length;
  let text = r.allocatedCents
    ? `Allocated ${formatMoney(r.allocatedCents)} across ${n} ${n === 1 ? 'category' : 'categories'}.`
    : 'Nothing left in Unallocated to give.';
  if (r.leftShort.length) {
    const named = r.leftShort.slice(0, 3).map((s) => `${nameOf(s.categoryId)} by ${formatMoney(s.amountCents)}`);
    const more = r.leftShort.length - named.length;
    const list = named.length > 1 ? `${named.slice(0, -1).join(', ')} and ${named[named.length - 1] ?? ''}` : named[0] ?? '';
    text += ` Still short: ${list}${more ? `, and ${more} more` : ''}.`;
  }
  return text;
}

/** Uncategorised spending as a positive amount waiting for a category. The server reports the bucket's balance, negative when spent. */
export const uncategorisedSpend = (uncategorisedCents: Cents): Cents => Math.max(0, -uncategorisedCents);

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

/**
 * Why a choice of need falls short of a loan's own repayment (brief 5.6). The owner may still save it, for a
 * loan from family say, but is shown these first. Empty when the choice covers the repayment at Critical.
 */
export function loanNeedWarnings(
  choice: { kind: 'none' | 'weekly' | 'fortnightly' | 'monthly' | 'bill'; amountCents: Cents; active: boolean; priority: Priority; scheduleChanged?: boolean },
  repaymentCents: Cents,
): string[] {
  const repayment = formatMoney(repaymentCents);
  const out: string[] = [];
  if (choice.kind === 'none') out.push(`Nothing will be set aside for this loan. Its repayment is ${repayment}.`);
  else if (choice.kind !== 'bill') out.push(`A weekly, fortnightly or monthly amount replaces the loan's repayment of ${repayment}, so its due dates are no longer tracked.`);
  else if (!choice.active) out.push(`An inactive need asks for nothing. The loan's repayment is ${repayment}.`);
  else if (choice.scheduleChanged) out.push(`This schedule is not the loan's own. Check it still covers the repayment of ${repayment}.`);
  else if (choice.amountCents < repaymentCents) out.push(`${formatMoney(choice.amountCents)} is less than the loan's repayment of ${repayment}.`);
  if (choice.kind !== 'none' && choice.priority !== 'critical')
    out.push('A loan repayment is normally Critical. At a lower priority it is funded after the Critical categories when money is short.');
  return out;
}

/** True if the schedule is the plain one a loan repaid at this frequency has: every week, every 2 weeks, or one day each month. */
export function isLoansOwnSchedule(s: Schedule, frequency: LoanFrequency): boolean {
  if ((s.offsetDays ?? 0) !== 0 || (s.weekendRule ?? 'none') !== 'none') return false;
  if (frequency === 'monthly') return s.pattern === 'monthlyOnDay' && (s.everyN ?? 1) === 1;
  return s.pattern === 'everyNWeeks' && (s.everyN ?? 1) === (frequency === 'weekly' ? 1 : 2);
}

/** One quick funding choice: the label, the amount shown beside it, and the allocation it would set. */
export interface FundingChoice { key: string; label: string; showCents: Cents; setTo: Cents; enabled: boolean }

/**
 * The quick funding choices of a leaf category, from the server's figures (brief 5.4). `shortfall` (Fund shortfall: the need met and Available not
 * below zero) sits under the Now and Plan boxes, which fund the period on screen; `earlier` copies an earlier month's figure into this month;
 * `takeBack` lowers this month's allocation.
 * A choice that would change nothing is not enabled.
 */
export function fundingChoices(c: BudgetCategory): { shortfall: FundingChoice | null; earlier: FundingChoice[]; takeBack: FundingChoice[] } {
  const f = c.funding;
  const { allocatedCents: allocated, availableCents: available } = c.figures;
  const choice = (key: string, label: string, showCents: Cents, setTo: Cents): FundingChoice => ({ key, label, showCents, setTo, enabled: setTo !== allocated });
  if (!f) return { shortfall: null, earlier: [], takeBack: [] };
  const copy = (key: string, label: string, cents: Cents | null) => (cents === null ? [] : [choice(key, label, cents, cents)]);
  // Never below zero: money carried in from earlier months stays unless the owner types a lower figure.
  const left = Math.min(Math.max(0, available), Math.max(0, allocated));
  return {
    // The server's figure; shown only when it adds something, even when that matches what the Now box adds.
    shortfall: f.toCoverShortfallCents > allocated ? choice('shortfall', 'Fund shortfall', f.toCoverShortfallCents - allocated, f.toCoverShortfallCents) : null,
    earlier: [
      ...copy('lastAllocated', 'Allocated last month', f.lastMonthAllocatedCents),
      ...copy('lastSpent', 'Spent last month', f.lastMonthSpentCents),
      ...copy('averageAllocated', 'Average allocated', f.averageAllocatedCents),
      ...copy('averageSpent', 'Average spent', f.averageSpentCents),
    ],
    takeBack: [
      // With no need there is nothing to trim back to.
      ...(c.need ? [choice('trim', 'Trim back to Needed', f.overfundedCents, allocated - f.overfundedCents)] : []),
      choice('left', 'Take back what is left', left, allocated - left),
      choice('clear', "Clear this month's allocation", allocated, 0),
    ],
  };
}

/** The monthly buffer as the read sends it when it is in effect for this category (SPEC 4.9), or null. */
export function bufferInEffect(data: BudgetMonth, c: BudgetCategory): BudgetBuffer | null {
  const b = data.buffer;
  return b && b.inEffect && b.categoryId === c.id ? b : null;
}

/** "$50.00 to December, $25.00 to January": the months a period's funding adds to, from the server's parts. */
export const partsText = (parts: PeriodPart[]): string => parts.map((p) => `${formatMoney(p.addCents)} to ${monthName(p.month)}`).join(', ');
