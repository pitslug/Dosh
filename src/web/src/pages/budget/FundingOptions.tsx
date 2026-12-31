import type { BudgetCategory } from '../../api/types';
import { fundingChoices } from '../../budget/logic';
import { REST_TEXT } from '../../labels';
import { formatMoney } from '../../money';
import { holdRepeat } from '../../ui/heldKeys';
import type { Allocate } from './useAllocate';

/**
 * Quick ways to fund the selected category (brief 5.4), under the Now and Plan boxes (which fund the period on screen):
 * Fund shortfall when it adds something, and the rest in a collapsed menu. Every figure is the server's, and each choice
 * is an ordinary allocation (`Allocate.setTo`). Flexible savings has Put what's left here first (SPEC 4.46): `aria-disabled` with
 * nothing left, so the focus stays on it after a press; `stillShortCents` is what needs still ask for, said and never a stop.
 */
export function FundingOptions({ category: c, allocate, stillShortCents }: { category: BudgetCategory; allocate: Allocate; stillShortCents: number }) {
  if (!c.funding || !allocate.mayAllocate(c)) return null;
  const { shortfall, earlier, takeBack } = fundingChoices(c);
  const ready = allocate.target !== null;
  const { restCents: rest, restToCents: restTo } = c.funding;
  const mayPut = ready && !!rest;
  const row = (o: { key: string; label: string; showCents: number; setTo: number; enabled: boolean }) => (
    <li key={o.key}>
      <button type="button" disabled={!ready || !o.enabled} onClick={() => allocate.setTo(c, o.setTo)}>
        <span>{o.label}</span>{' '}<span>{formatMoney(o.showCents)}</span>
      </button>
    </li>
  );
  return (
    <div className="fund">
      {rest !== null && restTo !== null && (
        <button type="button" className="btn blue" aria-disabled={!mayPut || undefined} onKeyDown={holdRepeat} onClick={() => { if (mayPut) allocate.setTo(c, restTo); }}>
          {REST_TEXT.put(formatMoney(rest))}
        </button>
      )}
      {!!rest && stillShortCents > 0 && <small className="hint">{REST_TEXT.stillShort(formatMoney(stillShortCents))}</small>}
      {shortfall && (
        <button type="button" className="btn blue" disabled={!ready} onClick={() => allocate.setTo(c, shortfall.setTo)}
          title="Meets this month's need and brings Available up to zero">
          {`${shortfall.label}: ${formatMoney(shortfall.showCents)}`}
        </button>
      )}
      <details className="fundmore">
        <summary>More options</summary>
        {earlier.length > 0 ? (
          <>
            <ul aria-label="Set this month's allocation from earlier months">{earlier.map(row)}</ul>
            <small className="hint">
              {c.funding.averageMonths === 1 ? 'Averages: the one month before.' : `Averages: the ${c.funding.averageMonths} months before.`}
            </small>
          </>
        ) : <small className="hint">No earlier months yet.</small>}
        <ul aria-label="Take money back">{takeBack.map(row)}</ul>
      </details>
    </div>
  );
}
