// Pure budget-page logic. Engine figures come from the API; this only adds up
// and words what the page shows.
import { formatMoney } from '../money';
import { HIDE_TEXT } from '../labels';
import type { BudgetBuffer, BudgetCategory, BudgetGroup, BudgetMonth, BudgetPay, Cents, LoanFrequency, NeedChoice, Priority, ScheduledItem } from '../api/types';

/** Leaf categories (the ones money is allocated to) in display order. */
export function leaves(groups: BudgetGroup[]): BudgetCategory[] {
  return groups.flatMap((g) => g.categories.flatMap((c) => (c.items.length ? c.items : [c])));
}

/** Whether a leaf's row in the month is not zero, from the server's figures (Allocated, Activity or Available). */
function monthNotZero(c: BudgetCategory): boolean {
  const f = c.figures;
  return f.allocatedCents !== 0 || f.activityCents !== 0 || f.availableCents !== 0;
}

/**
 * The budget as the page shows it: hidden categories and line items left out (a hidden category hides its line items too),
 * except that a hidden one still shows while its month is not zero, so spending that lands after it was hidden is never
 * out of sight (owner, 3 December 2026). A hidden category holding line items shows with only those of its line items
 * whose month is not zero, and not at all when none is. A row kept this way keeps its own `isHidden`; a line item kept under
 * a hidden category is hidden through its parent. Nothing else changes: the server leaves hidden categories out of Fund it
 * and of spare money, so a row shown here is not funded by Fund it.
 */
export function visibleGroups(groups: BudgetGroup[]): BudgetGroup[] {
  const keep = (c: BudgetCategory, hidden: boolean) => !hidden || monthNotZero(c);
  return groups.map((g) => ({
    ...g,
    categories: g.categories.flatMap((c) => {
      if (!c.items.length) return keep(c, c.isHidden) ? [c] : [];
      const items = c.items.filter((i) => keep(i, c.isHidden || i.isHidden));
      // A hidden category shows only for a line item whose month is not zero.
      if (c.isHidden && !items.length) return [];
      return [{ ...c, items }];
    }),
  }));
}

/**
 * What Hide does first with a category (owner, 3 December 2026), judged from the server's figures for the month on screen:
 * `now`, hide at once (Available zero); `return`, ask to return `cents` (the server's `funding.returnableCents`: what can
 * come out without overspending a later month, which may be less than Available) to Unallocated and then hide it;
 * `needed`, returning any of what it holds would overspend a later month, so nothing can be returned and it is not hidden;
 * `overspent`, say to cover `cents` first; `items`, a category holding line items while any of them holds money or is
 * overspent (each is hidden, and asked about, on its own; their sum is not judged, since money in one does not cover
 * another). A payment category and the monthly buffer (`isBuffer`, flagged whether or not in effect) go straight to the
 * server, which refuses or allows their hide by its own rules (SPEC 4.8, 4.9); asking first would move their money for a
 * hide that may then be refused. This is a question before sending, never a refusal of a rule the server holds.
 */
export type HideAsk = { kind: 'now' }
  /** Return `cents` (the server's `returnableCents`, at most `availableCents`) to Unallocated, then hide. */
  | { kind: 'return'; cents: Cents; availableCents: Cents }
  /** It holds money, but returning any would overspend a later month: nothing can be returned, so it is not hidden. */
  | { kind: 'needed'; availableCents: Cents }
  | { kind: 'overspent'; cents: Cents } | { kind: 'items' }
  /** A line item already hidden still holds money (`cents` above zero) or is overspent (below): it is named, since asking to hide it means nothing. */
  | { kind: 'hiddenItem'; name: string; cents: Cents };
export function hideAsk(c: BudgetCategory, isBuffer: boolean): HideAsk {
  if (c.kind !== 'normal' || isBuffer) return { kind: 'now' };
  if (c.items.length) {
    const held = c.items.filter((i) => i.figures.availableCents !== 0);
    const hidden = held.find((i) => i.isHidden);
    if (hidden) return { kind: 'hiddenItem', name: hidden.name, cents: hidden.figures.availableCents };
    return held.length ? { kind: 'items' } : { kind: 'now' };
  }
  const a = c.figures.availableCents;
  if (a < 0) return { kind: 'overspent', cents: -a };
  if (a === 0) return { kind: 'now' };
  // Only what can come out without overspending a later month may be returned (the server's figure, never the month's Available alone), so
  // returning it never overspends a later month and then hides that.
  const returnable = Math.min(a, Math.max(0, c.funding?.returnableCents ?? 0));
  return returnable > 0 ? { kind: 'return', cents: returnable, availableCents: a } : { kind: 'needed', availableCents: a };
}

/** Whether a category is hidden, by itself or through the category holding it. */
export function isHiddenIn(groups: BudgetGroup[], id: string): boolean {
  for (const g of groups) for (const c of g.categories) {
    if (c.id === id) return c.isHidden;
    const item = c.items.find((i) => i.id === id);
    if (item) return c.isHidden || item.isHidden;
  }
  return false;
}

/** The words of Hide's question or answer for a category, by what `hideAsk` found. */
export function hideWords(name: string, ask: Exclude<HideAsk, { kind: 'now' }>): string {
  switch (ask.kind) {
    case 'return': return ask.cents === ask.availableCents ? HIDE_TEXT.holds(name, formatMoney(ask.cents))
      : HIDE_TEXT.holdsPart(name, formatMoney(ask.availableCents), formatMoney(ask.cents));
    case 'needed': return HIDE_TEXT.needed(name, formatMoney(ask.availableCents));
    case 'overspent': return HIDE_TEXT.overspent(name, formatMoney(ask.cents));
    case 'items': return HIDE_TEXT.items(name);
    case 'hiddenItem': return HIDE_TEXT.hiddenItem(ask.name, name, formatMoney(Math.abs(ask.cents)), ask.cents > 0);
  }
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
  /** The category the money came from (SPEC 4.6, `fromCategoryId`); none for Unallocated. */
  source?: string,
): string {
  const n = r.funded.length;
  // Chosen from the whole answer, never a zero amount alone: nothing funded with nothing left short means there was
  // nothing to fund (another device funded it first), which is not Unallocated running out.
  let text = r.allocatedCents
    ? `Allocated ${formatMoney(r.allocatedCents)} across ${n} ${n === 1 ? 'category' : 'categories'}${source ? ` from ${source}` : ''}.`
    : !r.leftShort.length ? 'Nothing was underfunded.'
    : source ? `Nothing spare in ${source} to give.` : 'Nothing left in Unallocated to give.';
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

const PER: Record<LoanFrequency, string> = { weekly: 'a week', fortnightly: 'a fortnight', monthly: 'a month' };

/**
 * Why a choice of need falls short of a loan's own repayment (brief 5.6). The owner may still save it, for a
 * loan from family say, but is shown these first. Empty when the choice covers the repayment at Critical. Whether it covers
 * the loan's yearly repayments is the server's word (`covers`, the preview's `coversLoan` for the body being saved): nothing
 * is compared here.
 */
export function loanNeedWarnings(
  choice: { kind: NeedChoice; active: boolean; priority: Priority; covers: boolean | null },
  loan: { repaymentCents: Cents; frequency: LoanFrequency },
): string[] {
  const repayment = formatMoney(loan.repaymentCents);
  const short = `Over a year this asks for less than the loan's repayments of ${repayment} ${PER[loan.frequency]}.`;
  const out: string[] = [];
  if (choice.kind === 'none') out.push(`Nothing will be set aside for this loan. Its repayment is ${repayment}.`);
  else if (choice.kind === 'byDate' && !choice.active) out.push(`An inactive need asks for nothing. The loan's repayment is ${repayment}.`);
  else {
    if (choice.kind !== 'byDate') out.push(`A weekly, fortnightly or monthly amount replaces the loan's repayment of ${repayment}, so its due dates are no longer tracked.`);
    if (choice.covers === false) out.push(short);
  }
  if (choice.kind !== 'none' && choice.priority !== 'critical')
    out.push('A loan repayment is normally Critical. At a lower priority it is funded after the Critical categories when money is short.');
  return out;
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
      ...(c.need ? [choice('trim', "Trim back to this month's Needed", f.overfundedCents, allocated - f.overfundedCents)] : []),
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

