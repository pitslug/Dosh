import type { KeyboardEvent } from 'react';
import type { BudgetCategory } from '../../api/types';
import { FUND_BOX, L } from '../../labels';
import { formatMoney } from '../../money';

/** A held key repeats; a repeat never presses a funding box again. */
function holdRepeat(e: KeyboardEvent<HTMLButtonElement>) {
  if (e.repeat && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); e.stopPropagation(); }
}

/**
 * One funding box (mockups/buffer.html, state weekly): the figure shown, and pressing it adds what the server says it
 * adds. When it adds nothing, or the month on screen cannot be written to, it is `aria-disabled` and does nothing, so
 * focus stays on it. `heldCovers`: when it adds nothing, the money held covers it with nothing allocated this month, so
 * it reads Covered; the Funded tick is only for a month whose allocation proves funding happened.
 */
function FundBox({ cls, label, figure, adds, what, ready, onFund, heldCovers = false }: {
  cls: 'n' | 'p'; label: string; figure: number; adds: number; what: string; ready: boolean; onFund: () => void; heldCovers?: boolean;
}) {
  const met = adds <= 0;
  const covered = met && heldCovers;
  const name = `${what}: ${formatMoney(figure)}` + (covered ? ', covered' : met ? ', funded' : adds !== figure ? `, adds ${formatMoney(adds)}` : '');
  const off = met || !ready;
  return (
    <button type="button" className={cls} aria-label={name} title={name} aria-disabled={off || undefined}
      onKeyDown={holdRepeat} onClick={() => { if (!off) onFund(); }}>
      <small>{label}</small><b>{formatMoney(figure)}</b>
      <span className="act" aria-hidden="true">{covered ? FUND_BOX.covered : met ? FUND_BOX.done : FUND_BOX.cue}</span>
    </button>
  );
}

/**
 * The Now and Plan boxes at the top of a category's panel (owner, 2 December 2026). The table is the month only (owner,
 * 3 December 2026). For a leaf with a need they are the funding buttons: Now funds the month to Needed, and Plan funds it
 * to Plan, but only for a weekly or fortnightly need (for any other, Plan and Needed funding are the same thing). Every
 * figure is the server's. Both read Covered when they add nothing and nothing is allocated this month, or less (owner,
 * 3 December 2026 for Plan, 4 December 2026 for Now); the Funded tick only when an allocation did it.
 */
export function FundingPair({ category: c, ready, onFund }: {
  category: BudgetCategory; ready: boolean; onFund: ((to: 'needed' | 'plan') => void) | null;
}) {
  const f = c.figures;
  const funding = onFund && c.need && c.funding ? c.funding : null;
  const weekPaced = c.need?.kind === 'weekly' || c.need?.kind === 'fortnightly';
  return (
    <>
      <div className="pair">
        {funding && onFund ? (
          <FundBox cls="n" label={FUND_BOX.nowLabel} figure={f.monthNeededCents} adds={funding.periodAddCents}
            what={FUND_BOX.nowWhat} ready={ready} onFund={() => onFund('needed')} heldCovers={f.allocatedCents <= 0} />
        ) : (
          <div className="n"><small>{FUND_BOX.nowLabel}</small><b>{formatMoney(f.monthNeededCents, true)}</b><small>{L.actual}</small></div>
        )}
        {funding && onFund && weekPaced ? (
          // The box shows what pressing it gives (owner, 3 December 2026): the server's planFundCents, the Plan rounded up
          // for funding; the Plan column keeps planCents. It reads Covered when money held covers Plan with nothing
          // allocated this month or less (owner, 3 December 2026): it claims money held, never a press. A press that only
          // put back what was moved out can leave the allocation below zero, so the box reads Covered after it too.
          <FundBox cls="p" label={FUND_BOX.planLabel} figure={funding.planFundCents} adds={funding.planAddCents}
            what={FUND_BOX.planWhat} ready={ready} onFund={() => onFund('plan')} heldCovers={f.allocatedCents <= 0} />
        ) : (
          <div className="p"><small>{FUND_BOX.planLabel}</small><b>{formatMoney(f.planCents, true)}</b><small>{L.averaged}</small></div>
        )}
      </div>
      {funding && weekPaced && <small className="hint">{FUND_BOX.planHint(c.name)}</small>}
    </>
  );
}
