import type { KeyboardEvent } from 'react';
import type { BudgetCategory, BudgetMonth, PeriodPart } from '../../api/types';
import { partsText } from '../../budget/logic';
import { FUND_BOX, L } from '../../labels';
import { formatMoney } from '../../money';


/** A held key repeats; a repeat never presses a funding box again. */
function holdRepeat(e: KeyboardEvent<HTMLButtonElement>) {
  if (e.repeat && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); e.stopPropagation(); }
}

/**
 * One funding box (mockups/buffer.html, state weekly): the figure shown, and pressing it adds what the server says it
 * adds. When it adds nothing, or the month on screen cannot be written to, it is `aria-disabled` and does nothing, so
 * focus stays on it.
 */
function FundBox({ cls, label, figure, adds, parts, what, ready, onFund }: {
  cls: 'n' | 'p'; label: string; figure: number; adds: number; parts: PeriodPart[]; what: string; ready: boolean; onFund: () => void;
}) {
  const met = adds <= 0;
  // A period that crosses the month's end says which months, in the name as well as the title.
  const name = `${what}: ${formatMoney(figure)}` + (met ? ', funded' : adds !== figure ? `, adds ${formatMoney(adds)}` : '')
    + (!met && parts.length > 1 ? ` (${partsText(parts)})` : '');
  const off = met || !ready;
  return (
    <button type="button" className={cls} aria-label={name} title={parts.length > 1 ? partsText(parts) : name} aria-disabled={off || undefined}
      onKeyDown={holdRepeat} onClick={() => { if (!off) onFund(); }}>
      <small>{label}</small><b>{formatMoney(figure)}</b><span className="act" aria-hidden="true">{met ? FUND_BOX.done : FUND_BOX.cue}</span>
    </button>
  );
}

/**
 * The Now and Plan boxes at the top of a category's panel (owner, 2 December 2026). For a leaf with a need they are the
 * funding buttons: Now funds the period on screen to Needed (this week, this fortnight, or this month at Month and Year),
 * and Plan funds it to Plan, but only for a weekly or fortnightly need (for any other, Plan and Needed funding are the
 * same thing). Every figure is the server's; the scale is the read's, never the address's.
 */
export function FundingPair({ category: c, data, ready, onFund }: {
  category: BudgetCategory; data: BudgetMonth; ready: boolean; onFund: ((to: 'needed' | 'plan') => void) | null;
}) {
  const f = c.figures;
  const scale = data.scale;
  const funding = onFund && c.need && c.funding ? c.funding : null;
  const weekPaced = c.need?.kind === 'weekly' || c.need?.kind === 'fortnightly';
  // At Week and Fortnight the Now figure is what funding the period adds; at Month and Year the box funds the month.
  const nowFigure = scale === 'week' || scale === 'fortnight' ? f.neededCents : f.monthNeededCents;
  return (
    <>
      <div className="pair">
        {funding && onFund ? (
          <FundBox cls="n" label={FUND_BOX.nowLabel(scale)} figure={nowFigure} adds={funding.periodAddCents} parts={funding.periodParts}
            what={FUND_BOX.nowWhat(scale)} ready={ready} onFund={() => onFund('needed')} />
        ) : (
          <div className="n"><small>{L.now}, this {scale}</small><b>{formatMoney(f.neededCents, true)}</b><small>{L.actual}</small></div>
        )}
        {/* At Year the read's Plan figure is the year's, and there is no month Plan figure to fund to: a plain figure. */}
        {funding && onFund && weekPaced && scale !== 'year' ? (
          <FundBox cls="p" label={FUND_BOX.planLabel(scale)} figure={f.planCents} adds={funding.planAddCents} parts={funding.planParts}
            what={FUND_BOX.planWhat} ready={ready} onFund={() => onFund('plan')} />
        ) : (
          <div className="p"><small>{FUND_BOX.planLabel(scale)}</small><b>{formatMoney(f.planCents, true)}</b><small>{L.averaged}</small></div>
        )}
      </div>
      {funding && weekPaced && <small className="hint">{FUND_BOX.planHint(c.name)}</small>}
    </>
  );
}
