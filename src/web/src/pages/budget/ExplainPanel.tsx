import { Link } from 'react-router-dom';
import type { BudgetCategory, BudgetMonth } from '../../api/types';
import { cadenceText, dueText, whyText, type TextContext } from '../../budget/text';
import { monthName, shortDate } from '../../dates';
import { L, PRIORITY_LINE, STATUS_TEXT } from '../../labels';
import { formatMoney } from '../../money';
import { useCategoryTransactions } from '../../queries';
import { accountPath } from '../../budgets/paths';
import { AllocCell } from './AllocCell';
import { FundingOptions } from './FundingOptions';
import { MoveFigure } from './MoveBox';
import type { Allocate } from './useAllocate';
import { PILL } from './ListLayout';
import type { BudgetView } from './useBudgetView';
import type { Mover } from './useMove';

function LatestSpending({ budgetId, categoryId, ctx }: { budgetId: string; categoryId: string; ctx: TextContext }) {
  const { data, error } = useCategoryTransactions(budgetId, categoryId);
  if (error) return <p role="alert">{error.message}</p>;
  if (!data) return null;
  if (!data.length) return <p className="sub">Nothing spent from it yet.</p>;
  const accountName = (id: string) => ctx.accounts.find((a) => a.id === id)?.name ?? '';
  return (
    <ul className="mini">
      {data.map((t) => (
        <li key={t.id}>
          <Link to={accountPath(t.budgetId, t.accountId)} title={accountName(t.accountId)}>{shortDate(t.date)}, {t.payeeName ?? accountName(t.accountId)}</Link>
          <span className={t.amountCents < 0 ? undefined : 'pos'}>{formatMoney(t.amountCents)}</span>
        </li>
      ))}
    </ul>
  );
}

/** The side panel that explains the selected category (brief 9). Every figure is the server's. */
export function ExplainPanel({ category: c, data, view, ctx, allocate, mover, onEditNeed }: {
  category: BudgetCategory; data: BudgetMonth; view: BudgetView; ctx: TextContext; allocate: Allocate; mover: Mover; onEditNeed: () => void;
}) {
  const f = c.figures;
  const month = monthName(data.month);
  const due = dueText(c);
  const toPay = data.weeksToPay;
  // Week-paced needs (an amount each week or each fortnight) show what Available gives each week until pay.
  const weekly = (c.need?.kind === 'weekly' || c.need?.kind === 'fortnightly') && f.availableCents > 0 && toPay && toPay.weeks > 0;
  // From the budget as sent: a category whose line items are all hidden shows none here but is still a parent.
  const leaf = allocate.mayAllocate(c);

  return (
    <aside className="pane pad detail" aria-live="polite" aria-label={`About ${c.name}`}>
      <h2>{c.name}</h2>
      <p className="sub">{cadenceText(c, ctx)}{due ? '. ' + due : ''}</p>
      <span className={'pill ' + PILL[f.status]} style={{ textAlign: 'left' }}>{STATUS_TEXT[f.status]}</span>
      <div className="pair">
        <div className="n"><small>{L.now}, this {view.scale}</small><b>{formatMoney(f.neededCents, true)}</b><small>{L.actual}</small></div>
        <div className="p"><small>{L.plan}, a {view.scale}</small><b>{formatMoney(f.planCents, true)}</b><small>{L.averaged}</small></div>
      </div>
      {leaf && <FundingOptions category={c} allocate={allocate} />}
      <p className="why">{whyText(c, ctx, f.monthNeededCents)}</p>
      {leaf && <p className="sub prioline">{PRIORITY_LINE[c.priority]}</p>}
      <dl>
        <dt>{L.allocated} in {month}{leaf && <small className="hint" style={{ marginTop: 0 }}>Click it and type +23.15 to add</small>}</dt>
        <dd><AllocCell category={c} where="detail" allocate={allocate} /></dd>
        <dt>{L.needed} in {month}</dt><dd>{formatMoney(f.monthNeededCents)}</dd>
        <dt>{L.spent} in {month}</dt><dd>{formatMoney(-f.activityCents)}</dd>
        <dt>{L.available}</dt>
        <dd className={f.availableCents < 0 ? 'neg' : undefined}><MoveFigure category={c} mover={mover} className="edit move">{formatMoney(f.availableCents)}</MoveFigure></dd>
        {f.cashOverspentCents > 0 && <><dt>Overspent in cash</dt><dd className="neg">{formatMoney(f.cashOverspentCents)}</dd></>}
        {f.creditOverspentCents > 0 && <><dt>Overspent on a card</dt><dd className="neg">{formatMoney(f.creditOverspentCents)}</dd></>}
        {weekly && toPay && (
          <><dt>A week until pay ({toPay.weeks} {toPay.weeks === 1 ? 'week' : 'weeks'})</dt><dd>{formatMoney(Math.floor(f.availableCents / toPay.weeks))}</dd></>
        )}
        {f.fundedWeeks !== null && <><dt>{L.fundedFor}</dt><dd>{f.fundedWeeks} {f.fundedWeeks === 1 ? 'week' : 'weeks'}</dd></>}
      </dl>
      {leaf && (
        <>
          <h3 className="minihead">Latest spending</h3>
          <LatestSpending budgetId={data.budgetId} categoryId={c.id} ctx={ctx} />
        </>
      )}
      <div className="btnrow">
        {leaf && mover.target && (
          <button type="button" className="btn ghost" aria-haspopup="dialog" onClick={(e) => mover.toggle(c, e.currentTarget)}>
            {f.availableCents < 0 ? 'Cover overspending' : 'Move money'}
          </button>
        )}
        {/* A card's payment category fills itself from card spending, so it has no need to set. */}
        {leaf && c.kind !== 'cardPayment' && <button type="button" className="btn ghost" onClick={onEditNeed}>Set what this needs</button>}
      </div>
    </aside>
  );
}
