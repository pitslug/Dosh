import { Fragment, useRef } from 'react';
import type { BudgetMonth, Cents, Id, IsoMonth, WholeBudgetFigures, WholeBudgetLevel, WholeBudgetLevelName } from '../../api/types';
import { useMayEdit } from '../../budgets/access';
import { monthName, monthTitle, shortMonth } from '../../dates';
import { FUND_TOOLTIP, L, UNTIL_PAY_TOOLTIP, WHOLE_BUDGET_TEXT } from '../../labels';
import { formatMoney } from '../../money';
import { InfoTip } from '../../ui/InfoTip';
import { useOpenWindow } from '../../windows/BudgetWindows';
import { holdRepeat } from '../../ui/heldKeys';
import type { FundPress } from './useFundPress';

/** Three figures of a line. A figure the server gives no value for is a dash. */
function Cells({ f }: { f: WholeBudgetFigures }) {
  const cell = (cents: Cents | null, key: string) => (cents === null
    ? <td key={key} className="num" aria-label="No figure">–</td>
    : <td key={key} className={'num' + (cents < 0 ? ' neg' : '')}>{formatMoney(cents, true)}</td>);
  return <>{cell(f.monthCents, 'month')}{cell(f.planCents, 'plan')}{cell(f.averageCents, 'average')}</>;
}

/** A level's line, which opens to its categories; a category's name chooses it. Hidden categories and Uncategorised are plain words. */
function Level({ level, name, className, open, onToggle, onPick }: {
  level: WholeBudgetLevel; name: string; className: string; open: boolean; onToggle: () => void; onPick: (id: Id) => void;
}) {
  return (
    <>
      <tr className={className}>
        <th scope="row"><button type="button" aria-expanded={open} onKeyDown={holdRepeat} onClick={onToggle}><span aria-hidden="true">{open ? '▾' : '▸'}</span> {name}</button></th>
        <Cells f={level} />
      </tr>
      {open && level.items.map((i) => (
        <tr key={i.categoryId ?? i.name} className="item">
          <th scope="row">{i.categoryId === null ? i.name : <button type="button" onKeyDown={holdRepeat} onClick={() => onPick(i.categoryId as Id)}>{i.name}</button>}</th>
          <Cells f={i} />
        </tr>
      ))}
    </>
  );
}

/** Which levels a person has opened or closed. One they have not touched is closed, but for Flexible while the plan is over: the first place to cut. */
export type OpenLevels = Partial<Record<WholeBudgetLevelName, boolean>>;

/**
 * The whole budget (owner, 27 December 2026; SPEC 4.46), in the right-hand panel while no category is chosen: what you make, what
 * you spend by priority, what you save and what is left, as the viewed month, the plan and the average of the last whole months;
 * then the month's own state and the headline's two Fund buttons. Every figure and count is the server's, in whole dollars that
 * already add up: nothing here is summed.
 */
export function WholeBudgetPanel({ data, month, until, currentMonth, open, onOpen, onPick }: {
  data: BudgetMonth; month: FundPress; until: FundPress; currentMonth: IsoMonth;
  open: OpenLevels; onOpen: (level: WholeBudgetLevelName, open: boolean) => void; onPick: (id: Id) => void;
}) {
  const w = data.wholeBudget;
  const mayEdit = useMayEdit();
  const heading = useRef<HTMLHeadingElement>(null);
  // A press that funds everything takes its button away: the focus goes to the panel's heading.
  const goneTo = () => heading.current;
  const planOver = (w.leftOver.planCents ?? 0) < 0;
  const isOpen = (level: WholeBudgetLevelName) => open[level] ?? (level === 'flexible' && planOver);
  const status = w.overspentCount ? 'over' : w.shortCount ? 'short' : 'ok';
  const words = w.overspentCount ? WHOLE_BUDGET_TEXT.overspent(w.overspentCount) : w.shortCount ? WHOLE_BUDGET_TEXT.short(w.shortCount) : WHOLE_BUDGET_TEXT.met;
  const isCurrent = data.month === currentMonth;
  const line = (level: WholeBudgetLevel, className: string) => (
    <Level level={level} name={WHOLE_BUDGET_TEXT.level[level.level]} className={className} open={isOpen(level.level)}
      onToggle={() => onOpen(level.level, !isOpen(level.level))} onPick={onPick} />
  );
  return (
    <aside className="pane pad detail" id="category-panel" aria-label="About the whole budget">
      <h2 ref={heading} tabIndex={-1} data-panel-focus="">Whole budget</h2>
      <div className="makesbox">
        <table className="makes">
          <thead>
            <tr>
              <th scope="col">A month
                <InfoTip label="About these figures">
                  <span>{isCurrent ? WHOLE_BUDGET_TEXT.aboutSoFar : WHOLE_BUDGET_TEXT.aboutMonth(shortMonth(data.month), monthTitle(data.month))}</span>
                  <span>{WHOLE_BUDGET_TEXT.aboutPlan}</span>
                  <span>{WHOLE_BUDGET_TEXT.aboutAverage(w.averageMonths)}</span>
                </InfoTip>
              </th>
              <th scope="col" className="num">{isCurrent ? 'So far' : shortMonth(data.month)}</th>
              <th scope="col" className="num">{L.plan}</th>
              <th scope="col" className="num">Average</th>
            </tr>
          </thead>
          <tbody>
            <tr className="tot"><th scope="row">You make</th><Cells f={w.make} /></tr>
            <tr className="tot"><th scope="row">You spend</th><Cells f={w.spend} /></tr>
            {w.levels.map((level) => <Fragment key={level.level}>{line(level, 'lvl')}</Fragment>)}
            {w.save && line(w.save, 'tot')}
            <tr className="tot"><th scope="row">Left over</th><Cells f={w.leftOver} /></tr>
          </tbody>
        </table>
      </div>
      {w.make.planCents === null && <p className="sub">No pay set up.{' '}<SetUpPay /></p>}
      {planOver && <p className="breakeven">{WHOLE_BUDGET_TEXT.planOver(formatMoney(-(w.leftOver.planCents ?? 0), true))}</p>}
      <h3 className="bufh">{monthName(data.month)}</h3>
      <span className={'pill ' + status} style={{ textAlign: 'left' }}>{words}</span>
      {mayEdit && (month.totalCents > 0 || until.totalCents > 0) && (
        <div className="fund" style={{ marginTop: 10 }}>
          {month.totalCents > 0 && <button {...month.button('panel', goneTo)} className="btn blue" title={FUND_TOOLTIP}>{WHOLE_BUDGET_TEXT.fund(isCurrent ? null : monthName(data.month), formatMoney(month.totalCents))}</button>}
          {until.totalCents > 0 && <button {...until.button('panel', goneTo)} className="btn ghost" title={UNTIL_PAY_TOOLTIP}>{WHOLE_BUDGET_TEXT.fundUntilPay(formatMoney(until.totalCents))}</button>}
        </div>
      )}
    </aside>
  );
}

/** Opens the Income window over the page, as the headline's own link does. */
function SetUpPay() {
  const openWindow = useOpenWindow();
  if (!useMayEdit()) return null;
  return <button type="button" className="linkbtn" aria-haspopup="dialog" onClick={(e) => openWindow({ kind: 'income', back: e.currentTarget })}>{L.setUpPay}</button>;
}
