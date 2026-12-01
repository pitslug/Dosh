import type { BudgetCategory } from '../../api/types';
import { canAllocate, fundingChoices } from '../../budget/logic';
import { L } from '../../labels';
import { formatMoney } from '../../money';
import type { Allocate } from './useAllocate';

/**
 * Quick ways to fund the selected category (brief 5.4). Funding up to Needed is always in view; the rest sit in a
 * collapsed menu. Every figure is the server's, and each choice is an ordinary allocation (`Allocate.setTo`).
 */
export function FundingOptions({ category: c, allocate }: { category: BudgetCategory; allocate: Allocate }) {
  if (!c.funding || !canAllocate(c)) return null;
  const { toNeeded, shortfall, earlier, takeBack } = fundingChoices(c);
  const ready = allocate.target !== null;
  const row = (o: { key: string; label: string; showCents: number; setTo: number; enabled: boolean }) => (
    <li key={o.key}>
      <button type="button" disabled={!ready || !o.enabled} onClick={() => allocate.setTo(c, o.setTo)}>
        <span>{o.label}</span>{' '}<span>{formatMoney(o.showCents)}</span>
      </button>
    </li>
  );
  return (
    <div className="fund">
      {toNeeded && (
        <button type="button" className="btn blue" disabled={!ready || !toNeeded.enabled} onClick={() => allocate.setTo(c, toNeeded.setTo)}
          title={`Covers what this needs for the month`}>
          {toNeeded.enabled ? `Fund to ${L.needed}: ${formatMoney(toNeeded.showCents)}` : `Funded to ${L.needed}`}
        </button>
      )}
      {shortfall && (
        <button type="button" className="btn blue" disabled={!ready} onClick={() => allocate.setTo(c, shortfall.setTo)}
          title="Meets this month's need and brings Available up to zero">
          {`${shortfall.label}: ${formatMoney(shortfall.showCents)}`}
        </button>
      )}
      <details className="fundmore">
        <summary>More funding options</summary>
        {earlier.length > 0 ? (
          <>
            <ul aria-label="Set this month's allocation from earlier months">{earlier.map(row)}</ul>
            <small className="hint">
              {c.funding.averageMonths === 1 ? 'Averages cover the one month before this.' : `Averages cover the ${c.funding.averageMonths} months before this.`}
            </small>
          </>
        ) : <small className="hint">No earlier months to copy from yet.</small>}
        <ul aria-label="Take money back">{takeBack.map(row)}</ul>
      </details>
    </div>
  );
}
