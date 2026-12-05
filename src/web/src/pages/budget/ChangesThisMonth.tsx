import type { IsoMonth, MoveLine } from '../../api/types';
import { shortDate } from '../../dates';
import { L, MOVES_TEXT } from '../../labels';
import { formatMoney } from '../../money';
import { useCategoryMoves } from '../../queries';

/** "+$40.00" or "−$40.00": the server's difference, signed. */
const signed = (cents: number) => (cents > 0 ? '+' : '') + formatMoney(cents);

/** The other side of a move: a category by its current name, Unallocated (no id), or one deleted since (an id, no name). */
const otherName = (line: MoveLine) =>
  line.otherCategoryId === null ? L.unallocated : line.otherCategoryName ?? MOVES_TEXT.deleted;

/** The older line (more changes than one read shows): what the changes not shown add up to. */
const olderWords = (total: string) => `${total} from older changes not shown`;

/** A line's words, from its kind and the server's figures. */
function moveWords(line: MoveLine): string {
  if (line.line === 'gap') return MOVES_TEXT.gap(formatMoney(line.beforeCents), formatMoney(line.afterCents));
  if (line.line === 'opening') return MOVES_TEXT.opening(formatMoney(line.afterCents));
  if (line.line === 'older') return olderWords(formatMoney(line.afterCents));
  switch (line.kind) {
    case 'set': return MOVES_TEXT.set(formatMoney(line.afterCents));
    case 'movedOut': return MOVES_TEXT.movedOut(otherName(line));
    case 'movedIn': return MOVES_TEXT.movedIn(otherName(line));
    // From a category it names the category (or one deleted since); from Unallocated it names nothing.
    case 'fundedUnderfunded': return line.otherCategoryId === null ? MOVES_TEXT.funded : MOVES_TEXT.fundedFrom(line.otherCategoryName ?? MOVES_TEXT.deleted);
    case 'fundedOthers': return MOVES_TEXT.fundedOthers;
    case 'returnedOnHide': return MOVES_TEXT.returnedOnHide;
    case 'movedWithSpending': return MOVES_TEXT.movedWithSpending(line.otherCategoryId === null ? null : line.otherCategoryName ?? MOVES_TEXT.deleted);
    case 'fundedPeriod': return MOVES_TEXT.funded;
    case 'fundedUntilPay': return line.otherCategoryId === null ? MOVES_TEXT.fundedUntilPay : MOVES_TEXT.fundedUntilPayFrom(line.otherCategoryName ?? MOVES_TEXT.deleted);
    case 'undone': return MOVES_TEXT.undone;
    case 'redone': return MOVES_TEXT.redone;
    default: return '';
  }
}

/**
 * "Changes this month" on a category's panel (owner, 3 December 2026): what was done to this month's allocation, newest
 * first, with the server's lines where the list cannot explain a change. The month and budget are those of the figures on
 * screen. Nothing from another category or month is shown while this one loads.
 */
export function ChangesThisMonth({ budgetId, month, categoryId }: { budgetId: string; month: IsoMonth; categoryId: string }) {
  const { data, error } = useCategoryMoves(budgetId, month, categoryId);
  return (
    <>
      <h3 className="minihead">{MOVES_TEXT.heading}</h3>
      {error ? <p role="alert">{error.message}</p>
        : !data ? null
        : !data.lines.length ? <p className="sub">{MOVES_TEXT.empty}</p>
        : (
          <ul className="changes" aria-label={MOVES_TEXT.heading}>
            {data.lines.map((line, i) => (
              <li key={line.id ?? `${line.line}-${i}`} className={line.line === 'change' ? undefined : 'gap'}>
                <span className="when">{line.at ? shortDate(new Date(line.at)) : ''}</span>
                <span className="what">{moveWords(line)}</span>
                <span className="num">{signed(line.deltaCents)}</span>
              </li>
            ))}
          </ul>
        )}
    </>
  );
}
