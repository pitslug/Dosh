import { Link } from 'react-router-dom';
import type { BudgetCategory, BudgetMonth } from '../../api/types';
import { canAllocate } from '../../budget/logic';
import { cadenceText, dueText, whyText, type TextContext } from '../../budget/text';
import { dayText, monthName, shortDate } from '../../dates';
import { COMING_LATER, L, PRIORITY_LINE, STATUS_TEXT } from '../../labels';
import { formatMoney } from '../../money';
import { useCategoryTransactions } from '../../queries';
import { accountPath } from '../../budgets/paths';
import { AllocCell } from './AllocCell';
import { FundingOptions } from './FundingOptions';
import type { Allocate } from './useAllocate';
import { PILL } from './ListLayout';
import type { BudgetView } from './useBudgetView';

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
export function ExplainPanel({ category: c, data, view, ctx, allocate, onEditNeed }: {
  category: BudgetCategory; data: BudgetMonth; view: BudgetView; ctx: TextContext; allocate: Allocate; onEditNeed: () => void;
}) {
  const f = c.figures;
  const month = monthName(data.month);
  const due = dueText(c);
  const toPay = data.weeksToPay;
  const weekly = c.need?.kind === 'weekly' && f.availableCents > 0 && toPay && toPay.weeks > 0;
  const leaf = c.items.length === 0;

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
        <dt>{L.allocated} in {month}{canAllocate(c) && <small className="hint" style={{ marginTop: 0 }}>Click it and type +23.15 to add</small>}</dt>
        <dd><AllocCell category={c} where="detail" allocate={allocate} /></dd>
        <dt>{L.needed} in {month}</dt><dd>{formatMoney(f.monthNeededCents)}</dd>
        <dt>{L.spent} in {month}</dt><dd>{formatMoney(-f.activityCents)}</dd>
        <dt>{L.available}</dt><dd className={f.availableCents < 0 ? 'neg' : undefined}>{formatMoney(f.availableCents)}</dd>
        {f.cashOverspentCents > 0 && <><dt>Overspent in cash</dt><dd className="neg">{formatMoney(f.cashOverspentCents)}</dd></>}
        {f.creditOverspentCents > 0 && <><dt>Overspent on a card</dt><dd className="neg">{formatMoney(f.creditOverspentCents)}</dd></>}
        {weekly && toPay && (
          <><dt>A week until pay ({toPay.weeks} {toPay.weeks === 1 ? 'week' : 'weeks'})</dt><dd>{formatMoney(Math.floor(f.availableCents / toPay.weeks))}</dd></>
        )}
        {f.fundedWeeks !== null && <><dt>{L.fundedFor}</dt><dd>{f.fundedWeeks} {f.fundedWeeks === 1 ? 'week' : 'weeks'}</dd></>}
        {c.bill && (
          <>
            {/* The server's display figure (SPEC 4.9, 4.15): null when the first occurrence is unpaid, though later ones may be paid. */}
            <dt>Paid up to</dt><dd>{c.bill.paidThrough ? dayText(c.bill.paidThrough) : 'None'}</dd>
            <dt>Next due</dt><dd>{c.bill.nextDue ? dayText(c.bill.nextDue) : 'Not active'}</dd>
          </>
        )}
      </dl>
      {leaf && (
        <>
          <h3 className="minihead">Latest spending</h3>
          <LatestSpending budgetId={data.budgetId} categoryId={c.id} ctx={ctx} />
        </>
      )}
      <div className="btnrow">
        <button type="button" className="btn ghost" disabled title={COMING_LATER}>Move money</button>
        {/* A card's payment category fills itself from card spending, so it has no need to set. */}
        {leaf && c.kind !== 'cardPayment' && <button type="button" className="btn ghost" onClick={onEditNeed}>Set what this needs</button>}
      </div>
    </aside>
  );
}
