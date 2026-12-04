import { Link } from 'react-router-dom';
import type { BudgetCategory, BudgetMonth } from '../../api/types';
import { bufferInEffect, isHiddenIn } from '../../budget/logic';
import { cadenceText, dueText, whyText, type TextContext } from '../../budget/text';
import { monthName, shortDate } from '../../dates';
import { BUFFER_TEXT, L, PRIORITY_LINE, STATUS_TEXT } from '../../labels';
import { formatMoney } from '../../money';
import { useCategoryTransactions } from '../../queries';
import { accountPath } from '../../budgets/paths';
import { AllocCell } from './AllocCell';
import { BufferPanel } from './BufferPanel';
import { ChangesThisMonth } from './ChangesThisMonth';
import { FundingOptions } from './FundingOptions';
import { FundingPair } from './FundingPair';
import { MoveFigure } from './MoveBox';
import type { Allocate } from './useAllocate';
import { PILL } from './pill';
import type { BudgetView } from './useBudgetView';
import type { Mover } from './useMove';
import { useFundPeriod } from './useFundPeriod';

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

/**
 * The side panel that explains the selected category (brief 9). Every figure is the server's. The monthly buffer, while in
 * effect, has its own panel. Money is moved from the Available figure or the row menu, not from a button here.
 */
export function ExplainPanel(props: {
  category: BudgetCategory; data: BudgetMonth; view: BudgetView; ctx: TextContext; allocate: Allocate; mover: Mover; onEditNeed: () => void;
}) {
  const buffer = bufferInEffect(props.data, props.category);
  if (buffer) return <BufferPanel category={props.category} buffer={buffer} data={props.data} allocate={props.allocate} mover={props.mover} />;
  return <CategoryPanel {...props} />;
}

function CategoryPanel({ category: c, data, ctx, allocate, mover, onEditNeed }: {
  category: BudgetCategory; data: BudgetMonth; view: BudgetView; ctx: TextContext; allocate: Allocate; mover: Mover; onEditNeed: () => void;
}) {
  const fund = useFundPeriod(allocate.target);
  const f = c.figures;
  const month = monthName(data.month);
  const due = dueText(c);
  const toPay = data.weeksToPay;
  // Week-paced needs (an amount each week or each fortnight) show what Available gives each week until pay.
  const weekly = (c.need?.kind === 'weekly' || c.need?.kind === 'fortnightly') && f.availableCents > 0 && toPay && toPay.weeks > 0;
  // From the budget as sent: a category whose line items are all hidden shows none here but is still a parent.
  const leaf = allocate.mayAllocate(c);
  // A hidden category the page still shows because its month is not zero (owner, 3 December 2026): money may come out of
  // it (Move, from its Available) or cover it, never be funded into it, so no Fund box and no quick funding. Allocated stays
  // editable: a typed allocation is the person's own choice.
  const fundable = leaf && !isHiddenIn(data.groups, c.id);

  return (
    <aside className="pane pad detail" aria-live="polite" aria-label={`About ${c.name}`}>
      <h2>{c.name}</h2>
      <p className="sub">{cadenceText(c, ctx)}{due ? '. ' + due : ''}</p>
      <span className={'pill ' + PILL[f.status]} style={{ textAlign: 'left' }}>{STATUS_TEXT[f.status]}</span>
      <FundingPair category={c} ready={allocate.target !== null} onFund={fundable ? (to) => fund(c, to) : null} />
      {fundable && <FundingOptions category={c} allocate={allocate} />}
      {/* The nominated buffer when it is not in effect: why, in plain words, with no figures and no buttons. */}
      {data.buffer && !data.buffer.inEffect && data.buffer.notInEffect && data.buffer.categoryId === c.id && (
        <p className="why" role="note">{BUFFER_TEXT.notInEffect(data.buffer.notInEffect, c.name)}</p>
      )}
      <p className="why">{whyText(c, ctx, f.monthNeededCents)}</p>
      {leaf && <p className="sub prioline">{PRIORITY_LINE[c.priority]}</p>}
      <dl>
        <dt>{L.allocated} in {month}</dt>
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
          <ChangesThisMonth budgetId={data.budgetId} month={data.month} categoryId={c.id} />
        </>
      )}
      <div className="btnrow">
        {/* A card's payment category fills itself from card spending, so it has no need to set. */}
        {leaf && c.kind !== 'cardPayment' && <button type="button" className="btn ghost" onClick={onEditNeed}>Set Needs</button>}
      </div>
    </aside>
  );
}
