import type { BudgetCategory, BudgetMonth } from '../../api/types';
import { canAllocate, weeksToMainPay } from '../../budget/logic';
import { cadenceText, dueText, whyText, type TextContext } from '../../budget/text';
import { today } from '../../clock';
import { monthName } from '../../dates';
import { COMING_LATER, L, STATUS_TEXT } from '../../labels';
import { formatMoney } from '../../money';
import { AllocCell } from './AllocCell';
import type { Allocate } from './useAllocate';
import { PILL } from './ListLayout';
import type { BudgetView } from './useBudgetView';

/** The side panel that explains the selected category (brief 9). */
export function ExplainPanel({ category: c, monthCategory, data, view, ctx, allocate }: {
  category: BudgetCategory; monthCategory: BudgetCategory | undefined; data: BudgetMonth; view: BudgetView; ctx: TextContext; allocate: Allocate;
}) {
  const f = c.figures;
  const month = monthName(data.month);
  const monthNeeded = monthCategory?.figures.neededCents ?? (view.scale === 'month' ? f.neededCents : 0);
  const due = dueText(c);
  const toPay = weeksToMainPay(data.pays, today(), data.weekCountWeekday);
  const weekly = c.need?.kind === 'weekly' && f.availableCents > 0 && toPay && toPay.weeks > 0;

  return (
    <aside className="pane pad detail" aria-live="polite" aria-label={`About ${c.name}`}>
      <h2>{c.name}</h2>
      <p className="sub">{cadenceText(c, ctx)}{due ? '. ' + due : ''}</p>
      <span className={'pill ' + PILL[f.status]} style={{ textAlign: 'left' }}>{STATUS_TEXT[f.status]}</span>
      <div className="pair">
        <div className="n"><small>{L.now}, this {view.scale}</small><b>{formatMoney(f.neededCents, true)}</b><small>{L.actual}</small></div>
        <div className="p"><small>{L.plan}, a {view.scale}</small><b>{formatMoney(f.planCents, true)}</b><small>{L.averaged}</small></div>
      </div>
      <p className="why">{whyText(c, ctx, monthNeeded)}</p>
      <dl>
        <dt>{L.allocated} in {month}{canAllocate(c) && <small className="hint" style={{ marginTop: 0 }}>Click it and type +23.15 to add</small>}</dt>
        <dd><AllocCell category={c} where="detail" allocate={allocate} /></dd>
        <dt>{L.needed} in {month}</dt><dd>{formatMoney(monthNeeded)}</dd>
        <dt>{L.available} now</dt><dd className={f.availableCents < 0 ? 'neg' : undefined}>{formatMoney(f.availableCents)}</dd>
        {weekly && toPay && (
          <><dt>A week until pay ({toPay.weeks} {toPay.weeks === 1 ? 'week' : 'weeks'})</dt><dd>{formatMoney(Math.floor(f.availableCents / toPay.weeks))}</dd></>
        )}
        {f.fundedWeeks !== null && <><dt>{L.fundedFor}</dt><dd>{f.fundedWeeks} {f.fundedWeeks === 1 ? 'week' : 'weeks'}</dd></>}
      </dl>
      <div className="btnrow">
        <button type="button" className="btn ghost" disabled title={COMING_LATER}>Move money</button>
        <button type="button" className="btn ghost" disabled title={COMING_LATER}>Edit schedule</button>
      </div>
    </aside>
  );
}
