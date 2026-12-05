import type { FundUnderfundedResult, FundUntilPayResult } from '../../api/types';
import { dayText } from '../../dates';
import { fundMessage, stillShortText } from '../../budget/logic';
import { formatMoney } from '../../money';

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
    return `${source} is itself short by ${formatMoney(short)}, so it has nothing spare to give.`;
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
  if (!r.allocatedCents && !r.leftShort.length) return 'Nothing to fund until the next pay.';
  const n = r.funded.length;
  const from = source ? ` from ${source}` : '';
  const until = r.through ? `, through ${dayText(r.through)}` : '';
  const text = r.allocatedCents
    ? `Allocated ${formatMoney(r.allocatedCents)} across ${n} ${n === 1 ? 'category' : 'categories'}${from}${until}.`
    : source ? `Nothing spare in ${source} to give.` : 'Nothing left in Unallocated to give.';
  return text + stillShortText(r.leftShort, nameOf);
}
