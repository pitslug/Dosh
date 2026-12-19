import type { KeyboardEvent, ReactNode } from 'react';
import type { BudgetBuffer, BudgetCategory, BudgetMonth, IsoMonth } from '../../api/types';
import { findCategory } from '../../budget/logic';
import { monthName, monthTitle, weekdayPlural } from '../../dates';
import { BUFFER_TEXT, L } from '../../labels';
import { useMayEdit } from '../../budgets/access';
import { formatMoney } from '../../money';
import { InfoTip } from '../../ui/InfoTip';
import { AllocCell } from './AllocCell';
import { ChangesThisMonth } from './ChangesThisMonth';
import { MoveFigure } from './MoveBox';
import type { Allocate } from './useAllocate';
import type { Mover } from './useMove';

/** The quiet mark beside the buffer's name: two small arrows, put in and draw out. Its words are a description elsewhere. */
export function BufferMark() {
  return (
    <span className="bufmark" aria-hidden="true" title={BUFFER_TEXT.mark}>
      <svg viewBox="0 0 16 16" width="13" height="13">
        <path d="M5 13V3M2.5 5.5 5 3l2.5 2.5M11 3v10m-2.5-2.5L11 13l2.5-2.5" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round" />
      </svg>
    </span>
  );
}

/** "+$203.33" or "−$406.67". */
const signed = (cents: number) => `${cents < 0 ? '−' : '+'}${formatMoney(Math.abs(cents))}`;
/** "Dec 2026" */
const shortMonth = (m: IsoMonth) => `${monthName(m).slice(0, 3)} ${m.slice(0, 4)}`;

/** A held key repeats; a repeat never presses a button here again. */
function holdRepeat(e: KeyboardEvent<HTMLButtonElement>) {
  if (e.repeat && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); e.stopPropagation(); }
}

function Fold({ title, total, children }: { title: string; total: string; children: ReactNode }) {
  return (
    <details className="bufmore">
      <summary><span>{title}</span><span>{total}</span></summary>
      <div>{children}</div>
    </details>
  );
}

/**
 * The buffer's side panel (owner, 2 December 2026; mockups/buffer.html). No Now or Plan boxes and no Set Needs: the
 * month's figure, then in a short month Fund buffer (an ordinary allocation to the server's to-Needed figure) and in a
 * long month Release (an ordinary allocation of the server's `releaseSetToCents`), the folded breakdown and the months
 * ahead. Every figure is the server's; the client adds nothing up.
 */
export function BufferPanel({ category: c, buffer: b, data, allocate, mover }: {
  category: BudgetCategory; buffer: BudgetBuffer; data: BudgetMonth; allocate: Allocate; mover: Mover;
}) {
  const f = c.figures;
  const month = monthName(data.month);
  const monthCents = b.monthCents ?? 0;
  const long = monthCents < 0;
  const ready = allocate.target !== null;
  const mayEdit = useMayEdit();
  const nameOf = (id: string) => findCategory(data.groups, id)?.name ?? '';

  // Fund buffer adds what is still underfunded, by setting the allocation to the server's to-Needed figure.
  const toFund = f.underfundedCents;
  const release = b.releaseCents ?? 0;
  const holds = b.holdsCents ?? 0;
  // The cap binds when releasing all that is offered would leave the allocation above its target (BufferFor), SPEC 2.2.
  const capped = b.releaseSetToCents !== null && b.releaseSetToCents > monthCents;
  // What still to release cannot be read from the server's fields without a subtraction, so the line names A alone.
  const releaseLine = release > 0
    ? (capped ? `${BUFFER_TEXT.onlyNow(formatMoney(release))} ${holds > release ? BUFFER_TEXT.laterNeedRest : BUFFER_TEXT.allItHolds}` : '')
    : holds <= 0 ? BUFFER_TEXT.nothingToSpare : capped ? BUFFER_TEXT.laterNeedAll : BUFFER_TEXT.nothingMore;
  const top = long ? (
    <>
      <div className="buffig draw">
        <small>{BUFFER_TEXT.draws(month)}</small><b>{formatMoney(Math.abs(monthCents))}</b>
        <small>{BUFFER_TEXT.drawsWhy(data.weeksInMonth, weekdayPlural(data.weekCountWeekday))}</small>
      </div>
      {mayEdit && <div className="fund">
        <button type="button" className="btn blue" aria-disabled={!release || !ready || undefined} onKeyDown={holdRepeat}
          onClick={() => { if (release && ready && b.releaseSetToCents !== null) allocate.setTo(c, b.releaseSetToCents); }}>
          {release ? BUFFER_TEXT.release(formatMoney(release)) : BUFFER_TEXT.nothingToRelease}
        </button>
        {/* Words true whether it was released or there was nothing to spare: the read cannot tell the two apart. */}
        {releaseLine && <small className="hint">{releaseLine}</small>}
        <small className="hint">{BUFFER_TEXT.releaseHint}</small>
      </div>}
    </>
  ) : (
    <>
      <div className="buffig">
        <small>{BUFFER_TEXT.putsIn(month)}</small><b>{formatMoney(monthCents)}</b><small>{BUFFER_TEXT.putsInWhy(b.parts.length)}</small>
      </div>
      {mayEdit && <div className="fund">
        <button type="button" className="btn blue" aria-disabled={!toFund || !ready || undefined} onKeyDown={holdRepeat}
          onClick={() => { if (toFund && ready && c.funding) allocate.setTo(c, c.funding.toNeededCents); }}>
          {toFund ? BUFFER_TEXT.fund(formatMoney(toFund)) : f.monthNeededCents > 0 ? BUFFER_TEXT.funded : BUFFER_TEXT.nothingToFund}
        </button>
      </div>}
    </>
  );

  const first = b.outlook[0], last = b.outlook[b.outlook.length - 1];
  return (
    <aside className="pane pad detail" id="category-panel" aria-live="polite" aria-label={`About ${c.name}`}>
      <h2>{c.name}<BufferMark /><InfoTip label={BUFFER_TEXT.aboutLabel}><span>{BUFFER_TEXT.about}</span></InfoTip></h2>
      {top}
      <Fold title={long ? BUFFER_TEXT.goesTo : BUFFER_TEXT.comesFrom} total={formatMoney(Math.abs(monthCents))}>
        <table className="buftab">
          <thead><tr><th>{L.category}</th><th className="num">{L.plan}</th><th className="num">This month</th><th className="num">Difference</th></tr></thead>
          <tbody>
            {b.parts.map((p) => (
              <tr key={p.categoryId}><td>{nameOf(p.categoryId)}</td><td className="num">{formatMoney(p.planCents)}</td><td className="num">{formatMoney(p.baseCents)}</td><td className="num">{formatMoney(p.differenceCents)}</td></tr>
            ))}
          </tbody>
        </table>
      </Fold>
      {first && last && (
        <div>
          <h3 className="bufh">{BUFFER_TEXT.monthsAhead}</h3>
          <small className="hint" style={{ marginTop: 2 }}>{BUFFER_TEXT.assumption(monthTitle(first.month), monthTitle(last.month))}</small>
          <table className="buftab run">
            <thead><tr><th>Month</th><th className="num">In or out</th><th className="num">Holds after</th></tr></thead>
            <tbody>
              <tr className="put"><td>Now</td><td></td><td className="num">{formatMoney(b.holdsCents ?? 0)}</td></tr>
              {b.outlook.map((o) => (
                <tr key={o.month} className={o.isLong ? 'long' : 'put'}>
                  <td>{shortMonth(o.month)}</td><td className="num">{signed(o.changeCents)}</td>
                  <td className={'num' + (o.holdsAfterCents < 0 ? ' neg' : '')}>{formatMoney(o.holdsAfterCents)}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {b.lowestCents !== null && b.lowestMonth !== null && (b.lowestCents >= 0
            ? <p className="verdict ok">{BUFFER_TEXT.neverBelow(formatMoney(b.lowestCents), monthTitle(b.lowestMonth))}</p>
            : <p className="verdict short">{BUFFER_TEXT.shortBy(formatMoney(-b.lowestCents), monthTitle(b.lowestMonth))}</p>)}
        </div>
      )}
      <dl>
        <dt>{L.allocated} in {month}</dt>
        <dd><AllocCell category={c} where="detail" allocate={allocate} /></dd>
        <dt>{L.available}</dt>
        <dd className={f.availableCents < 0 ? 'neg' : undefined}><MoveFigure category={c} mover={mover} mayEdit={mayEdit} className="edit move">{formatMoney(f.availableCents)}</MoveFigure></dd>
      </dl>
      {allocate.mayAllocate(c) && <ChangesThisMonth budgetId={data.budgetId} month={data.month} categoryId={c.id} />}
    </aside>
  );
}
