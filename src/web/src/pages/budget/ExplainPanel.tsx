import type { MouseEvent, ReactNode } from 'react';
import { Link } from 'react-router-dom';
import type { BudgetCategory, BudgetMonth } from '../../api/types';
import { bufferInEffect, isSnoozed, maySnooze, pillClass } from '../../budget/logic';
import { cadenceText, dueText, snoozeNote, whyText, type TextContext } from '../../budget/text';
import { monthName, shortDate } from '../../dates';
import { BUFFER_TEXT, L, PRIORITY_ABOUT_LABEL, PRIORITY_LINE, SNOOZE_TEXT, STATUS_TEXT, WHOLE_BUDGET_TEXT } from '../../labels';
import { formatMoney } from '../../money';
import { useCategoryTransactions } from '../../queries';
import { holdRepeat } from '../../ui/heldKeys';
import { InfoTip } from '../../ui/InfoTip';
import { accountPath } from '../../budgets/paths';
import { useMayEdit } from '../../budgets/access';
import { AllocCell } from './AllocCell';
import { BufferPanel } from './BufferPanel';
import { ChangesThisMonth } from './ChangesThisMonth';
import { FundingOptions } from './FundingOptions';
import { FundingPair } from './FundingPair';
import { MoveFigure } from './MoveBox';
import type { Allocate } from './useAllocate';
import type { BudgetView } from './useBudgetView';
import type { Mover } from './useMove';
import { useFundPeriod } from './useFundPeriod';
import { useSnooze } from './useSnooze';

function LatestSpending({ budgetId, categoryId, ctx }: { budgetId: string; categoryId: string; ctx: TextContext }) {
  const { data, error } = useCategoryTransactions(budgetId, categoryId);
  if (error) return <p role="alert">{error.message}</p>;
  if (!data) return null;
  if (!data.length) return <p className="sub">None yet.</p>;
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
  category: BudgetCategory; data: BudgetMonth; view: BudgetView; ctx: TextContext; allocate: Allocate; mover: Mover; onEditNeed: (e: MouseEvent<HTMLButtonElement>) => void;
  /** Whole budget, at the top: clears the choice (SPEC 4.46). */
  onWhole: () => void;
}) {
  const back = <button type="button" className="linkbtn backall" onKeyDown={holdRepeat} onClick={props.onWhole}>{WHOLE_BUDGET_TEXT.back}</button>;
  const buffer = bufferInEffect(props.data, props.category);
  if (buffer) return <BufferPanel category={props.category} buffer={buffer} data={props.data} allocate={props.allocate} mover={props.mover} back={back} />;
  return <CategoryPanel {...props} back={back} />;
}

function CategoryPanel({ category: c, data, ctx, allocate, mover, onEditNeed, back }: {
  category: BudgetCategory; data: BudgetMonth; view: BudgetView; ctx: TextContext; allocate: Allocate; mover: Mover; onEditNeed: (e: MouseEvent<HTMLButtonElement>) => void; back: ReactNode;
}) {
  const fund = useFundPeriod(allocate.target);
  const snooze = useSnooze(allocate.target);
  const mayEdit = useMayEdit();
  const f = c.figures;
  const month = monthName(data.month);
  const due = dueText(c);
  const toPay = data.weeksToPay;
  // Week-paced needs (an amount each week or each fortnight) show what Available gives each week until pay.
  const weekly = (c.need?.kind === 'weekly' || c.need?.kind === 'fortnightly') && f.availableCents > 0 && toPay && toPay.weeks > 0;
  // From the budget as sent: a category whose line items are all hidden shows none here but is still a parent. A hidden
  // category is never here: the page shows none (owner, 4 December 2026).
  const leaf = allocate.mayAllocate(c);
  // Now and Plan are plain figures, and there is nothing to fund with, for someone who may not change the budget (SPEC 4.39).
  const fundable = leaf && mayEdit;
  const pill = pillClass(c);
  const note = isSnoozed(c) ? snoozeNote(c, data.month) : '';
  const why = whyText(c, ctx, f.monthNeededCents);
  // Important, the default, has no line; what each priority means sits behind the i.
  const priority = leaf ? PRIORITY_LINE[c.priority] : null;

  return (
    <aside className="pane pad detail" id="category-panel" aria-live="polite" aria-label={`About ${c.name}`}>
      {back}
      <h2>{c.name}</h2>
      <p className="sub">{cadenceText(c, ctx)}{due ? '. ' + due : ''}</p>
      <div>
        <span className={'pill ' + pill} style={{ textAlign: 'left' }}>{pill === 'snoozed' ? SNOOZE_TEXT.status(month) : STATUS_TEXT[f.status]}</span>
        {fundable && maySnooze(data, c) && (
          <button type="button" className="linkbtn" style={{ marginLeft: 8 }} onKeyDown={holdRepeat} onClick={() => snooze(c)}>{isSnoozed(c) ? SNOOZE_TEXT.unsnooze : SNOOZE_TEXT.snooze}</button>
        )}
        {note && <small className="hint" style={{ display: 'block', marginTop: 6 }}>{note}</small>}
      </div>
      <FundingPair category={c} ready={allocate.target !== null} onFund={fundable ? (to) => fund(c, to) : null} />
      {fundable && <FundingOptions category={c} allocate={allocate} stillShortCents={data.fund.underfundedCents} />}
      {/* The nominated buffer when it is not in effect: why, in plain words, with no figures and no buttons. */}
      {data.buffer && !data.buffer.inEffect && data.buffer.notInEffect && data.buffer.categoryId === c.id && (
        <p className="why" role="note">{BUFFER_TEXT.notInEffect(data.buffer.notInEffect, c.name, mayEdit)}</p>
      )}
      {why && <p className="why">{why}</p>}
      {priority && (
        <p className="sub prioline">
          {priority.name}<InfoTip label={PRIORITY_ABOUT_LABEL}><span>{priority.about}</span></InfoTip>
        </p>
      )}
      <h3 className="minihead">{month}</h3>
      <dl>
        <dt>{L.allocated}</dt>
        <dd><AllocCell category={c} where="detail" allocate={allocate} /></dd>
        <dt>{L.needed}</dt><dd>{formatMoney(f.monthNeededCents)}</dd>
        <dt>{L.spent}</dt><dd>{formatMoney(-f.activityCents)}</dd>
        <dt>{L.available}</dt>
        <dd className={f.availableCents < 0 ? 'neg' : undefined}><MoveFigure category={c} mover={mover} mayEdit={mayEdit} className="edit move">{formatMoney(f.availableCents)}</MoveFigure></dd>
        {f.cashOverspentCents > 0 && <><dt>Overspent in cash</dt><dd className="neg">{formatMoney(f.cashOverspentCents)}</dd></>}
        {f.creditOverspentCents > 0 && <><dt>Overspent on a card</dt><dd className="neg">{formatMoney(f.creditOverspentCents)}</dd></>}
        {weekly && toPay && (
          <><dt>Each week until pay ({toPay.weeks} {toPay.weeks === 1 ? 'week' : 'weeks'})</dt><dd>{formatMoney(Math.floor(f.availableCents / toPay.weeks))}</dd></>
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
        {fundable && c.kind !== 'cardPayment' && <button type="button" className="btn ghost" onClick={onEditNeed}>Set Needs</button>}
      </div>
    </aside>
  );
}
