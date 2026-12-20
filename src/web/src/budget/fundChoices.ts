// Where Fund takes its money from, and what it says afterwards (SPEC 4.6): the website's Fund box and the phone app's (4.41).
import type { BudgetCategory, BudgetMonth, FundUnderfundedResult, FundUntilPayResult } from '../api/types';
import { dayText } from '../dates';
import { fullCategoryName } from '../register/lists';
import { formatMoney } from '../money';
import { fundMessage, stillShortText } from './logic';

/**
 * The words after Fund underfunded or Fund it from a category (SPEC 4.6): `fundMessage`'s, except that when nothing was
 * funded, nothing is left short and the server says the source is itself short (`sourceUnderfundedCents`), they say so
 * rather than that nothing was underfunded: the source is never a target, so it can be the only short category.
 */
export function fundAnswerMessage(
  r: Pick<FundUnderfundedResult, 'allocatedCents' | 'funded' | 'leftShort' | 'sourceUnderfundedCents'>, nameOf: (id: string) => string, source?: string,
): string {
  const short = r.sourceUnderfundedCents ?? 0;
  if (source && short > 0 && !r.allocatedCents && !r.leftShort.length) {
    return `${source} is short by ${formatMoney(short)} itself, so it has nothing spare.`;
  }
  return fundMessage(r, nameOf, source);
}

/**
 * The words after Fund until next pay (SPEC 4.6), composed from the whole answer's fields: what was allocated, across how
 * many categories, from where and through which day; nothing to give when the purse ran out; nothing to fund when nothing
 * was funded and nothing is left short; then what is still short.
 */
export function untilPayMessage(
  r: Pick<FundUntilPayResult, 'allocatedCents' | 'funded' | 'leftShort' | 'through'>, nameOf: (id: string) => string, source?: string,
): string {
  if (!r.allocatedCents && !r.leftShort.length) return 'Nothing to fund until next pay.';
  const n = r.funded.length;
  const from = source ? ` from ${source}` : '';
  const until = r.through ? `, through ${dayText(r.through)}` : '';
  const text = r.allocatedCents
    ? `Allocated ${formatMoney(r.allocatedCents)} across ${n} ${n === 1 ? 'category' : 'categories'}${from}${until}.`
    : source ? `Nothing spare in ${source} to give.` : 'Nothing left in Unallocated to give.';
  return text + stillShortText(r.leftShort, nameOf);
}

/**
 * Where the money for Fund comes from (SPEC 4.6): Unallocated as far as it goes, a category's spare money, or all of it,
 * below zero. A category's key is `c:` and its id.
 */
export type FundKey = 'unallocated' | 'all' | `c:${string}`;
export interface FundChoice { key: FundKey; words: string; belowZero: boolean; source?: FundSource }

/** A category with spare money (`funding.spareCents` above zero), by its full name. */
export interface FundSource { id: string; name: string; fullName: string; spareCents: number }

/** What the person chose: below zero or not, and the category the money comes from, if any. */
export interface FundPick { belowZero: boolean; source?: FundSource }

/**
 * The choices, from the server's figures: From Unallocated only while it would fund something, then each category with
 * spare money in the order given, then All of it last.
 */
export function fundChoicesFor(fromUnallocatedCents: number, sources: FundSource[]): FundChoice[] {
  return [
    ...(fromUnallocatedCents > 0 ? [{ key: 'unallocated' as const, words: `From Unallocated: funds ${formatMoney(fromUnallocatedCents)}`, belowZero: false }] : []),
    ...sources.map((s) => ({ key: `c:${s.id}` as const, words: `From ${s.fullName}: ${formatMoney(s.spareCents)} spare`, belowZero: false, source: s })),
    { key: 'all', words: 'All of it: takes Unallocated below zero', belowZero: true },
  ];
}

/**
 * Every leaf the server says has spare money (`funding.spareCents` above zero), in display order. It is handed the
 * budget as shown (`visibleGroups`, hidden categories left out), and the server also gives a hidden leaf a spare of zero
 * and a category with line items no funding at all. The figures are the server's; nothing is summed.
 */
export function fundSources(data: Pick<BudgetMonth, 'groups'>): FundSource[] {
  const sources: FundSource[] = [];
  for (const g of data.groups) {
    for (const c of g.categories) {
      const leaves: [BudgetCategory, string | undefined][] = c.items.length ? c.items.map((i) => [i, c.name]) : [[c, undefined]];
      for (const [leaf, parent] of leaves) {
        const spareCents = leaf.funding?.spareCents ?? 0;
        if (spareCents > 0) sources.push({ id: leaf.id, name: leaf.name, fullName: fullCategoryName(g.name, leaf.name, parent, leaf.kind), spareCents });
      }
    }
  }
  return sources;
}
