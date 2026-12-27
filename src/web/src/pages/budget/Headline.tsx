import { useRef } from 'react';
import { Link } from 'react-router-dom';
import type { BudgetMonth, IsoMonth, Mode } from '../../api/types';
import { nextPay, uncategorisedSpend } from '../../budget/logic';
import { dayText, monthName, WEEKDAY_NAME, weekdayPlural } from '../../dates';
import { DAYS_OF_CASH_TIP, FUND_TOOLTIP, L, UNTIL_PAY_TOOLTIP } from '../../labels';
import { InfoTip } from '../../ui/InfoTip';
import { MonthLine } from './MonthLine';
import type { UndoControls } from '../../shell/useUndoControls';
import { UndoButtons } from '../../ui/UndoButtons';
import { formatMoney } from '../../money';
import { budgetPath } from '../../budgets/paths';
import { useMayEdit } from '../../budgets/access';
import { useOpenWindow } from '../../windows/BudgetWindows';
import { Seg } from '../../ui/Seg';
import { LAYOUTS, type BudgetView } from './useBudgetView';
import type { FundPress } from './useFundPress';

const MODES = [['now', L.now], ['plan', L.plan]] as const satisfies readonly (readonly [Mode, string])[];

/**
 * What this month still needs. Fund it is a line of the fact, as the other facts' links are, so every fact is one height (owner,
 * 3 December 2026); its accessible name is the visible label and the tooltip only a description. Drawn whenever anything is
 * underfunded: with too little unallocated, the box asks before going below zero.
 */
function Underfunded({ fund }: { fund: FundPress }) {
  const mayEdit = useMayEdit();
  const nothingFact = useRef<HTMLDivElement>(null);
  if (!fund.totalCents) {
    return (
      <div className="fact" ref={nothingFact} tabIndex={-1}>
        <span>{L.underfunded}</span><b style={{ color: 'var(--ok)' }}>Nothing</b><span>every need is met</span>
      </div>
    );
  }
  return (
    <div className="fact">
      <span>{L.underfunded}</span><b>{formatMoney(fund.totalCents)}</b>
      {mayEdit && <button {...fund.button('headline', () => nothingFact.current)} className="linkbtn" aria-label="Fund it" title={FUND_TOOLTIP}>Fund it</button>}
      {fund.note && <small className="fundnote" role="status">{fund.note}</small>}
    </div>
  );
}

/**
 * Fund until next pay (owner, 6 December 2026; SPEC 4.9), beside Underfunded, drawn as it is: "Needed before {day}", the
 * total, and "Fund until next pay", shown whenever the server offers it (`fund.untilPay`, today's month with a pay set up);
 * with nothing to add it says so, as Underfunded does.
 */
function UntilPay({ data, fund }: { data: BudgetMonth; fund: FundPress }) {
  const mayEdit = useMayEdit();
  const fundedFact = useRef<HTMLDivElement>(null);
  const until = data.fund.untilPay;
  if (!until) return null;
  const label = <span>Needed before {dayText(until.payDate)}</span>;
  if (fund.totalCents <= 0) {
    return (
      <div className="fact untilpay" ref={fundedFact} tabIndex={-1}>
        {label}<b style={{ color: 'var(--ok)' }}>Nothing</b><span>funded until next pay</span>
      </div>
    );
  }
  return (
    <div className="fact untilpay">
      {label}<b>{formatMoney(fund.totalCents)}</b>
      {mayEdit && <button {...fund.button('headline', () => fundedFact.current)} className="linkbtn" title={UNTIL_PAY_TOOLTIP}>Fund until next pay</button>}
    </div>
  );
}

/** Spending (or money in) that has no category yet. Shown only when it is not zero. */
function Uncategorised({ budgetId, cents }: { budgetId: string; cents: number }) {
  const mayEdit = useMayEdit();
  if (!cents) return null;
  const spent = uncategorisedSpend(cents);
  return (
    <div className="fact">
      <span>{L.uncategorised}</span><b className={spent ? 'neg' : undefined}>{formatMoney(spent || cents)}</b>
      {mayEdit ? <Link to={budgetPath(budgetId, 'accounts') + '?todo=1'}>{spent ? 'Spent. Choose categories' : 'Money in. Choose categories'}</Link>
        : <span>{spent ? 'Spent' : 'Money in'}</span>}
    </div>
  );
}

/** Days of cash (SPEC 4.30), from the read's `daysOfCash`; the client works nothing out. */
function DaysOfCash({ data }: { data: BudgetMonth }) {
  const d = data.daysOfCash;
  return (
    <div className="fact">
      <span>{L.daysOfCash}<InfoTip label="About days of cash"><span>{DAYS_OF_CASH_TIP}</span></InfoTip></span>
      {d ? <><b>{d.days} {d.days === 1 ? 'day' : 'days'}</b><span>at {formatMoney(d.dailySpendCents, true)} a day</span></>
        : <><b aria-label="No figure">—</b><span>Not enough spending yet</span></>}
    </div>
  );
}

/** Now's small line beside the month (SPEC 4.30): the weeks counted, with why behind its i. Plan has none here. */
function NowLine({ data, view }: { data: BudgetMonth; view: BudgetView }) {
  if (view.mode !== 'now') return <p className="subline" />;
  const month = monthName(data.month);
  return (
    <p className="subline">
      {data.weeksInMonth} {weekdayPlural(data.weekCountWeekday)} in {month}.
      <InfoTip label="About weeks counted">
        <span>Weekly and fortnightly needs count one week of money for each {WEEKDAY_NAME[data.weekCountWeekday]}: {data.weeksInMonth} weeks in {month}.</span>
      </InfoTip>
    </p>
  );
}

/**
 * The top of the budget page (SPEC 4.30), the same on List, Runway and Board. Above, the figures in groups parted by
 * hairlines: Unallocated; what still wants funding; Funded ahead and Days of cash; Next pay. Below, the month at the left,
 * Now's line beside it, and the table's controls at the right. Plan's band is the page's (`ModeBar`), under both rows.
 */
export function Headline({ data, fundMonth, fundUntilPay, month, view, onView, currentMonth, onMonth, undo, layoutSwitch = true, modeSwitch = true }: {
  data: BudgetMonth; fundMonth: FundPress; fundUntilPay: FundPress; month: IsoMonth; view: BudgetView; onView: (patch: Partial<BudgetView>) => void;
  currentMonth: IsoMonth; onMonth: (m: IsoMonth) => void;
  /** Undo and Redo, as icons before the layout switch (SPEC 4.14, 4.30). */
  undo: UndoControls;
  /** False on a phone, which always shows the Board. */
  layoutSwitch?: boolean;
  /** False on the Runway and the Board, which always show Now and grey the switch (owner, 21 December 2026). */
  modeSwitch?: boolean;
}) {
  const mayEdit = useMayEdit();
  const u = data.unallocatedCents;
  const pay = nextPay(data.pays);
  return (
    <>
      <section className="hlbar" aria-label="Headline figures">
        <div className="hlwrap"><div className="hl">
          <div className="hlg">
            <div className={'unalloc ' + (u === 0 ? 'zero' : u < 0 ? 'negv' : 'pos')}><span>{L.unallocated}</span><b>{formatMoney(u)}</b></div>
          </div>
          <div className="hlg">
            <Underfunded fund={fundMonth} />
            <UntilPay data={data} fund={fundUntilPay} />
            <Uncategorised budgetId={data.budgetId} cents={data.uncategorisedCents} />
          </div>
          <div className="hlg">
            <div className="fact">
              <span>{L.fundedAhead}</span>
              {data.fundedAhead ? (
                <><b>{data.fundedAhead.weeks} {data.fundedAhead.weeks === 1 ? 'week' : 'weeks'}</b><span>to {dayText(data.fundedAhead.until)}</span></>
              ) : (
                // No category has a need yet, so there is nothing to count weeks against.
                <><b aria-label="No figure">–</b><span>{mayEdit ? 'set what your categories need' : 'no category has a need'}</span></>
              )}
            </div>
            <DaysOfCash data={data} />
          </div>
          <div className="hlg">
            <div className="fact">
              <span>{L.nextPay}</span>
              {/* Pay is managed in the Income window, reached from the budget menu; with none set up, a link opens it. */}
              {pay ? <><b>{formatMoney(pay.amountCents, true)}</b><span className="hide-s">{pay.name}, {dayText(pay.nextDate)}</span></>
                : <><b>None set</b><SetUpPay /></>}
            </div>
          </div>
        </div></div>
      </section>
      <section className="subbar" aria-label="Month and view">
        <MonthLine month={month} current={currentMonth} onMonth={onMonth} />
        <NowLine data={data} view={view} />
        <div className="subright">
          {undo.offered && <span className="undo-pair"><UndoButtons controls={undo} iconOnly /></span>}
          {layoutSwitch && <Seg label="Layout" options={LAYOUTS} value={view.layout} onChange={(layout) => onView({ layout })} />}
          {/* Plan belongs to the List alone (owner, 21 December 2026): on the Runway and the Board the switch stays in its
              place greyed, showing Now, so the layout switch never moves; a press there changes nothing. */}
          <Seg label="Mode" className="mode" options={MODES} value={view.mode} onChange={(mode) => onView({ mode })}
            unavailable={modeSwitch ? undefined : L.planOnList} />
        </div>
      </section>
    </>
  );
}

/** Opens the Income window over the page (owner, 2 December 2026): drawn as the fact's link, with no address of its own. */
function SetUpPay() {
  const openWindow = useOpenWindow();
  if (!useMayEdit()) return null;
  return <button type="button" className="linkbtn" aria-haspopup="dialog" onClick={(e) => openWindow({ kind: 'income', back: e.currentTarget })}>{L.setUpPay}</button>;
}
