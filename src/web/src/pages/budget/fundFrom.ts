import type { FundUnderfundedResult, FundUntilPayResult } from '../../api/types';
import { dayText } from '../../dates';
import { fundMessage } from '../../budget/logic';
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
 * The words after Fund until next pay (SPEC 4.6), chosen from the whole answer: `fundMessage`'s, the period's last day added
 * to what was allocated, and nothing to fund said as such rather than as nothing underfunded.
 */
export function untilPayMessage(
  r: Pick<FundUntilPayResult, 'allocatedCents' | 'funded' | 'leftShort' | 'through'>, nameOf: (id: string) => string, source?: string,
): string {
  if (!r.allocatedCents && !r.leftShort.length) return 'Nothing to fund until the next pay.';
  const text = fundMessage(r, nameOf, source);
  return r.allocatedCents && r.through ? text.replace(/\.( Still short:|$)/, `, through ${dayText(r.through)}.$1`) : text;
}
