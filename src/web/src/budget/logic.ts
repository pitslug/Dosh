// Pure budget-page logic. Engine figures come from the API; this only adds up
// and words what the page shows.
import { formatMoney } from '../money';
import { GROUP_TEXT, HIDE_TEXT } from '../labels';
import type { BudgetBuffer, BudgetCategory, BudgetGroup, BudgetMonth, BudgetPay, Cents, Figures, LoanFrequency, NeedChoice, Priority, SavingsPriority, ScheduledItem } from '../api/types';

/** Money put away, critical or flexible (SPEC 4.46). */
export const isSavings = (priority: Priority): priority is SavingsPriority => priority === 'savings' || priority === 'criticalSavings';

/** Leaf categories (the ones money is allocated to) in display order. */
export function leaves(groups: BudgetGroup[]): BudgetCategory[] {
  return groups.flatMap((g) => g.categories.flatMap((c) => (c.items.length ? c.items : [c])));
}

/**
 * The budget as the page shows it: hidden categories and line items left out (a hidden category hides its line items too).
 * Hidden ones have no rows on the budget page (owner, 4 December 2026): they are listed under Hidden (`hiddenList`) and
 * shown again from there. The server's group and parent figures already add up only what is shown. A group whose categories
 * are all hidden is left out (its categories are in the Hidden list under its name); a group with no categories at all stays,
 * so it can be filled or deleted from its panel (owner, 4 December 2026).
 */
export function visibleGroups(groups: BudgetGroup[]): BudgetGroup[] {
  return groups.flatMap((g) => {
    const categories = g.categories.flatMap((c) => (c.isHidden ? [] : [c.items.length ? { ...c, items: c.items.filter((i) => !i.isHidden) } : c]));
    return g.categories.length > 0 && categories.length === 0 ? [] : [{ ...g, categories }];
  });
}

/** Whether a category is hidden, by itself or through the category holding it (the budget as the server sent it). */
export function isHiddenIn(groups: BudgetGroup[], id: string): boolean {
  for (const g of groups) for (const c of g.categories) {
    if (c.id === id) return c.isHidden;
    const item = c.items.find((i) => i.id === id);
    if (item) return c.isHidden || item.isHidden;
  }
  return false;
}

/** One entry of the Hidden list: a hidden category (or line item) and the Available beside it, the server's figure. */
export interface HiddenEntry { id: string; name: string; availableCents: Cents }
/** Hidden entries under the name of the group each came from; a shown category's hidden line items under its name. */
export interface HiddenGroup { id: string; name: string; rows: ({ kind: 'entry'; entry: HiddenEntry } | { kind: 'parent'; id: string; name: string; items: HiddenEntry[] })[] }

/**
 * What the Hidden list shows (owner, 4 December 2026; mockups/hidden.html), from the budget as the server sent it: each group
 * with a hidden category, or a shown category with a hidden line item, in budget order. A hidden category holding line items
 * is one entry (its line items are hidden with it), its Available the server's figure for it.
 */
export function hiddenList(groups: BudgetGroup[]): HiddenGroup[] {
  const entry = (c: BudgetCategory): HiddenEntry => ({ id: c.id, name: c.name, availableCents: c.figures.availableCents });
  return groups.map((g): HiddenGroup => ({
    id: g.id, name: g.name,
    rows: g.categories.flatMap((c): HiddenGroup['rows'] => c.isHidden ? [{ kind: 'entry', entry: entry(c) }]
      : c.items.some((i) => i.isHidden) ? [{ kind: 'parent', id: c.id, name: c.name, items: c.items.filter((i) => i.isHidden).map(entry) }] : []),
  })).filter((g) => g.rows.length > 0);
}

/** Every entry of the Hidden list, in its order. */
export function hiddenEntries(groups: BudgetGroup[]): HiddenEntry[] {
  return hiddenList(groups).flatMap((g) => g.rows.flatMap((r) => (r.kind === 'entry' ? [r.entry] : r.items)));
}

/**
 * What Hide does first with a category (owner, 3 and 4 December 2026), judged from the server's figures for the month on
 * screen: `now`, hide at once (Available zero and nothing allocated later); `return`, ask whether to return what it holds
 * (`cents`, its Available) and its later months' allocations (`laterCents`, the server's `funding.laterAllocatedCents`) to
 * Unallocated and hide it, one write that clears it out; `overspent`, say to cover `cents` first; `items`, a category holding
 * line items while any of them holds money, is overspent or has anything allocated later (each is hidden, and asked about,
 * on its own; their sum is not judged, since money in one does not cover another). A payment category and the monthly
 * buffer (`isBuffer`, flagged whether or not in effect) go straight to the server, which refuses or allows their hide by its
 * own rules (SPEC 4.8, 4.9). This is a question before sending, never a refusal of a rule the server holds.
 */
export type HideAsk = { kind: 'now' }
  /** Return `cents` (Available, zero or more) and `laterCents` (later months' allocations) to Unallocated, then hide. */
  | { kind: 'return'; cents: Cents; laterCents: Cents; hasLater: boolean }
  | { kind: 'overspent'; cents: Cents } | { kind: 'items' }
  /**
   * A line item already hidden still holds money (`cents` above zero), is overspent (below), or holds nothing this month but
   * has allocations in later months (zero): it is named, since asking to hide it means nothing.
   */
  | { kind: 'hiddenItem'; name: string; cents: Cents };
/** Whether a leaf has any allocation in a later month, the server's per-row judgement (a sum of zero still counts). */
const hasLater = (c: BudgetCategory) => c.funding?.hasLaterAllocations ?? false;
export function hideAsk(c: BudgetCategory, isBuffer: boolean): HideAsk {
  if (c.kind !== 'normal' || isBuffer) return { kind: 'now' };
  if (c.items.length) {
    // Per line item, and a later allocation per row, never by sums (owner, 4 December 2026).
    const held = c.items.filter((i) => i.figures.availableCents !== 0 || hasLater(i));
    const hidden = held.find((i) => i.isHidden);
    if (hidden) return { kind: 'hiddenItem', name: hidden.name, cents: hidden.figures.availableCents };
    return held.length ? { kind: 'items' } : { kind: 'now' };
  }
  const a = c.figures.availableCents, later = c.funding?.laterAllocatedCents ?? 0;
  if (a < 0) return { kind: 'overspent', cents: -a };
  return a === 0 && !hasLater(c) ? { kind: 'now' } : { kind: 'return', cents: a, laterCents: later, hasLater: hasLater(c) };
}

/** The words of Hide's question or answer for a category, by what `hideAsk` found: one sentence, and for a return a second about later months (or null). */
export function hideWords(name: string, ask: Exclude<HideAsk, { kind: 'now' }>): { main: string; later: string | null } {
  switch (ask.kind) {
    case 'return': return {
      main: ask.cents ? HIDE_TEXT.holds(name, formatMoney(ask.cents)) : HIDE_TEXT.holdsNothing(name),
      // The later figure is signed: below zero, clearing those months takes money from Unallocated.
      later: !ask.hasLater ? null : ask.laterCents > 0 ? HIDE_TEXT.later(formatMoney(ask.laterCents))
        : ask.laterCents < 0 ? HIDE_TEXT.laterTakes(formatMoney(-ask.laterCents)) : HIDE_TEXT.laterNetZero,
    };
    case 'overspent': return { main: HIDE_TEXT.overspent(name, formatMoney(ask.cents)), later: null };
    case 'items': return { main: HIDE_TEXT.items(name), later: null };
    case 'hiddenItem': return {
      main: ask.cents === 0 ? HIDE_TEXT.hiddenItemLater(ask.name, name) : HIDE_TEXT.hiddenItem(ask.name, name, formatMoney(Math.abs(ask.cents)), ask.cents > 0),
      later: null,
    };
  }
}

/**
 * What a hide's answer did to Unallocated, in words ("Returned … to Unallocated. "), or '' when it moved nothing. `laterCents`
 * is signed: below zero, clearing the later months took that much from Unallocated, and the words say so.
 */
export function hideReturnedWords(returnedCents: Cents, laterCents: Cents): string {
  if (laterCents < 0) return HIDE_TEXT.laterTook(returnedCents ? formatMoney(returnedCents) : null, formatMoney(-laterCents));
  return returnedCents || laterCents ? HIDE_TEXT.returned(formatMoney(returnedCents), laterCents ? formatMoney(laterCents) : null) : '';
}

/**
 * What Hide does first with a whole group (owner, 4 December 2026; the group panel), judged from the server's figures for the
 * month on screen, with the same money rules as hiding one category: `overspent`, name every shown leaf that is overspent and
 * send nothing; `return`, ask whether to return what the group's shown categories hold (`cents`, the read's
 * `returnOnHideCents`) and their later months' allocations (`laterCents`, the read's `laterAllocatedCents`) to Unallocated and
 * hide them all in one write; `now`, hide at once. Payment categories, the monthly buffer and a hidden line item holding money
 * are the server's to refuse, in its words. A question before sending, never a rule the client holds.
 */
export type GroupHideAsk = { kind: 'now' }
  | { kind: 'return'; cents: Cents; laterCents: Cents; hasLater: boolean }
  | { kind: 'overspent'; categories: { name: string; cents: Cents }[] };
export function groupHideAsk(g: BudgetGroup): GroupHideAsk {
  const shown = g.categories.filter((c) => !c.isHidden).flatMap((c) => (c.items.length ? c.items.filter((i) => !i.isHidden) : [c]))
    .filter((c) => c.kind === 'normal');
  const over = shown.filter((c) => c.figures.availableCents < 0).map((c) => ({ name: c.name, cents: -c.figures.availableCents }));
  if (over.length) return { kind: 'overspent', categories: over };
  return g.returnOnHideCents === 0 && !g.hasLaterAllocations ? { kind: 'now' }
    : { kind: 'return', cents: g.returnOnHideCents, laterCents: g.laterAllocatedCents, hasLater: g.hasLaterAllocations };
}

/** The words of a group's Hide question, by what `groupHideAsk` found: one sentence, and for a return a second about later months (or null). */
export function groupHideWords(name: string, ask: Exclude<GroupHideAsk, { kind: 'now' }>): { main: string; later: string | null } {
  if (ask.kind === 'return') return hideWords(name, ask);
  const [first] = ask.categories;
  if (ask.categories.length === 1 && first) return { main: HIDE_TEXT.overspent(first.name, formatMoney(first.cents)), later: null };
  const names = ask.categories.map((c) => c.name);
  return { main: GROUP_TEXT.overspentMany(`${names.slice(0, -1).join(', ')} and ${names[names.length - 1]}`), later: null };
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
  const text = r.allocatedCents
    ? `Allocated ${formatMoney(r.allocatedCents)} across ${n} ${n === 1 ? 'category' : 'categories'}${source ? ` from ${source}` : ''}.`
    : !r.leftShort.length ? 'Nothing was underfunded.'
    : source ? `Nothing spare in ${source} to give.` : 'Nothing left in Unallocated to give.';
  return text + stillShortText(r.leftShort, nameOf);
}

/** " Still short: A by $x, B by $y and C by $z, and n more." for a funding answer's `leftShort`; empty when nothing is. */
export function stillShortText(leftShort: { categoryId: string; amountCents: Cents }[], nameOf: (id: string) => string): string {
  if (!leftShort.length) return '';
  const named = leftShort.slice(0, 3).map((s) => `${nameOf(s.categoryId)} by ${formatMoney(s.amountCents)}`);
  const more = leftShort.length - named.length;
  const list = named.length > 1 ? `${named.slice(0, -1).join(', ')} and ${named[named.length - 1] ?? ''}` : named[0] ?? '';
  return ` Still short: ${list}${more ? `, and ${more} more` : ''}.`;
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
    out.push('A loan repayment is normally Critical; at a lower priority it is funded later when money is short.');
  return out;
}

/** One quick funding choice: the label, the amount shown beside it, and the allocation it would set. */
export interface FundingChoice { key: string; label: string; showCents: Cents; setTo: Cents; enabled: boolean }

/**
 * The quick funding choices of a leaf category, from the server's figures (brief 5.4). `shortfall` (Fund shortfall: the need met and Available not
 * below zero) sits under the Now and Plan boxes, which fund the period on screen; `earlier` copies an earlier month's figure into this month;
 * `takeBack` lowers this month's allocation, to the allocation the server gives for each (`trimToCents`, `takeBackToCents`; SPEC 4.6): the
 * client works none of them out. A choice that would change nothing is not enabled.
 */
export function fundingChoices(c: BudgetCategory): { shortfall: FundingChoice | null; earlier: FundingChoice[]; takeBack: FundingChoice[] } {
  const f = c.funding;
  const { allocatedCents: allocated } = c.figures;
  const choice = (key: string, label: string, showCents: Cents, setTo: Cents): FundingChoice => ({ key, label, showCents, setTo, enabled: setTo !== allocated });
  if (!f) return { shortfall: null, earlier: [], takeBack: [] };
  const copy = (key: string, label: string, cents: Cents | null) => (cents === null ? [] : [choice(key, label, cents, cents)]);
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
      // With no need there is nothing to trim back to: the server sends no target.
      ...(f.trimToCents === null ? [] : [choice('trim', 'Trim to Needed', f.overfundedCents, f.trimToCents)]),
      // Never below zero, so money carried in stays (the server's figures).
      choice('left', 'Take back what is left', f.takeBackCents, f.takeBackToCents),
      choice('clear', 'Clear allocation', allocated, 0),
    ],
  };
}

/** The monthly buffer as the read sends it when it is in effect for this category (SPEC 4.9), or null. */
export function bufferInEffect(data: BudgetMonth, c: BudgetCategory): BudgetBuffer | null {
  const b = data.buffer;
  return b && b.inEffect && b.categoryId === c.id ? b : null;
}

export const PILL = { covered: 'ok', short: 'short', overspent: 'over' } as const;
type Drawn = { figures: Pick<Figures, 'availableCents' | 'status' | 'snoozedCents'>; items: readonly unknown[] };
/** Whether a category's own need is snoozed for the month and asks for something (SPEC 4.47); never a category holding line items. */
export const isSnoozed = (c: Drawn): boolean => c.items.length === 0 && c.figures.snoozedCents > 0;
/** A category's colour: its status, or grey while its need is snoozed. Overspent says so either way. */
export const pillClass = (c: Drawn): string => (isSnoozed(c) && c.figures.status === 'covered' ? 'snoozed' : PILL[c.figures.status]);
/** The Available box's colour: the category's, except that one holding exactly nothing with nothing wrong is an outline. */
export const availableClass = (c: Drawn): string => {
  const pill = pillClass(c);
  return c.figures.availableCents === 0 && pill === 'ok' ? 'zero' : pill;
};
/**
 * Whether Snooze (or Unsnooze) is offered: a category without line items that is short this month, or is snoozed. Not the
 * monthly buffer in effect, which is never snoozed.
 */
export const maySnooze = (data: BudgetMonth, c: BudgetCategory): boolean =>
  c.items.length === 0 && !bufferInEffect(data, c) && (c.figures.underfundedCents > 0 || isSnoozed(c));
