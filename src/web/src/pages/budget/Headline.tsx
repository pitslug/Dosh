import { useCallback, useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { Link } from 'react-router-dom';
import { api, ApiError, errorText } from '../../api';
import type { BudgetCategory, BudgetMonth, IsoMonth, Mode } from '../../api/types';
import { findCategory, nextPay, uncategorisedSpend } from '../../budget/logic';
import { fundAnswerMessage, untilPayMessage } from './fundFrom';
import { fullCategoryName } from '../../register/lists';
import { dayText, monthName, WEEKDAY_NAME, weekdayPlural } from '../../dates';
import { DAYS_OF_CASH_TIP, FUND_TOOLTIP, L, UNDO_TEXT, UNTIL_PAY_TOOLTIP } from '../../labels';
import { InfoTip } from '../../ui/InfoTip';
import { MonthLine } from './MonthLine';
import { budgetUndoPage } from '../../register/undo';
import { useUndoHistory } from '../../shell/UndoProvider';
import type { UndoControls } from '../../shell/useUndoControls';
import { UndoButtons } from '../../ui/UndoButtons';
import { formatMoney } from '../../money';
import { keys, useInvalidateMoney } from '../../queries';
import { useQueryClient } from '@tanstack/react-query';
import { budgetPath } from '../../budgets/paths';
import { useMayEdit } from '../../budgets/access';
import { useOpenWindow } from '../../windows/BudgetWindows';
import { Seg } from '../../ui/Seg';
import { useToast } from '../../ui/Toast';
import type { WriteTarget } from '../../budget/target';
import { LAYOUTS, type BudgetView } from './useBudgetView';
import { FundBox, type FundPick, type FundSource } from './FundBox';

/** A held Enter or Space on Fund it neither opens the box again nor funds again; stopping its default stops the click. */
function holdRepeat(e: KeyboardEvent<HTMLElement>) {
  if (e.repeat && (e.key === 'Enter' || e.key === ' ')) e.preventDefault();
}

const MODES = [['now', L.now], ['plan', L.plan]] as const satisfies readonly (readonly [Mode, string])[];

const targetKey = (t: WriteTarget | null) => (t ? `${t.budgetId}|${t.month}|${t.scale}|${t.mode}` : null);

/**
 * Every leaf the server says has spare money (`funding.spareCents` above zero), in display order. It is handed the
 * budget as shown (`visibleGroups`, hidden categories left out), and the server also gives a hidden leaf a spare of zero
 * and a category with line items no funding at all. The figures are the server's; nothing is summed.
 */
function fundSources(data: BudgetMonth): FundSource[] {
  const sources: FundSource[] = [];
  for (const g of data.groups) {
    for (const c of g.categories) {
      const leaves: [BudgetCategory, string | undefined][] = c.items.length ? c.items.map((i) => [i, c.name]) : [[c, undefined]];
      for (const [leaf, parent] of leaves) {
        const spareCents = leaf.funding?.spareCents ?? 0;
        if (spareCents > 0) sources.push({ id: leaf.id, name: leaf.name, fullName: fullCategoryName(g.name, leaf.name, parent, leaf.kind), spareCents });
      }
    }
  }
  return sources;
}

function Underfunded({ data, target }: { data: BudgetMonth; target: WriteTarget | null }) {
  const toast = useToast();
  const invalidate = useInvalidateMoney();
  const history = useUndoHistory();
  const mayEdit = useMayEdit();
  const [busy, setBusy] = useState(false);
  // What the last run left short stays on screen, since a toast is gone before a list can be read.
  const [note, setNote] = useState('');
  // Both figures are the server's (SPEC 4.6): the client sums and caps nothing.
  const { underfundedCents: totalCents, fromUnallocatedCents } = data.fund;
  // The open Fund box and the button that opened it (focus goes back to it), only while the write target is the one it
  // was opened on and something is still underfunded; otherwise it is gone for good, as the move box is.
  const [box, setBox] = useState<{ key: string | null; anchor: HTMLElement } | null>(null);
  const key = targetKey(target);
  const stale = box !== null && (box.key !== key || !totalCents);
  const openBox = box && !stale ? box : null;
  useEffect(() => { if (stale) setBox(null); }, [stale]);
  const closeBox = useCallback((keepFocus = false) => {
    if (!keepFocus) box?.anchor.focus();
    setBox(null);
  }, [box]);
  // A press that funds everything takes Fund it away with the focus on it: the focus then goes to this fact, which now
  // says nothing is underfunded, rather than to the page. Only when the focus was lost; never taken from elsewhere.
  const nothingFact = useRef<HTMLDivElement>(null);
  // Set when a run's refresh has landed showing nothing underfunded; acted on once the figures on screen say so too.
  const qc = useQueryClient();
  const [refocus, setRefocus] = useState(false);
  useEffect(() => {
    if (!refocus || totalCents) return;
    setRefocus(false);
    const lost = !document.activeElement || document.activeElement === document.body;
    if (lost) nothingFact.current?.focus();
  }, [refocus, totalCents]);
  if (!totalCents) {
    return (
      <div className="fact" ref={nothingFact} tabIndex={-1}>
        <span>{L.underfunded}</span><b style={{ color: 'var(--ok)' }}>Nothing</b><span>every need is met</span>
      </div>
    );
  }
  const label = 'Fund it';
  function press(anchor: HTMLElement) {
    if (!target || busy) return;
    setRefocus(false);
    if (openBox) return closeBox();
    // Unallocated covers it all: funded at once, as before. Otherwise the box asks.
    if (fromUnallocatedCents === totalCents) void fund({ belowZero: false });
    else setBox({ key, anchor });
  }
  async function fund({ belowZero, source }: FundPick) {
    if (!target) return;
    setBusy(true);
    setNote('');
    try {
      const { budgetId, month, scale, mode } = target;
      const forBudget = api.forBudget(budgetId);
      // One step for the whole call, named by the server's count of categories it funded and the source (SPEC 4.14).
      const r = await history.track(budgetUndoPage(budgetId),
        () => (source ? forBudget.fundUnderfunded(month, undefined, scale, mode, belowZero, source.id) : forBudget.fundUnderfunded(month, undefined, scale, mode, belowZero)),
        (answer) => ({ id: answer.undoStepId, label: UNDO_TEXT.funded(answer.funded.length, monthName(month), source?.name) }));
      const message = fundAnswerMessage(r, (id) => findCategory(r.month.groups, id)?.name ?? 'a category', source?.name);
      await invalidate(target.budgetId);
      // Judged on the refresh that has just landed in the cache (the screen draws it next), never on the write's answer:
      // if an undo or another change left something underfunded, nothing waits to take the focus later.
      const landed = qc.getQueryData<BudgetMonth>(keys.budget(budgetId, month, scale, mode));
      setRefocus(landed?.fund.underfundedCents === 0);
      // An undo of this very step, accepted while the refresh was on its way, has had its say: these words would follow
      // it and describe a funding that is no longer there.
      if (r.undoStepId && history.wasUndone(r.undoStepId)) return;
      toast(message);
      if (r.leftShort.length) setNote(message);
    } catch (e) {
      toast(errorText(e));
    } finally {
      setBusy(false);
    }
  }
  return (
    <div className="fact">
      <span>{L.underfunded}</span><b>{formatMoney(totalCents)}</b>
      {/* A line of the fact, as the other facts' links are, so every fact is one height (owner, 3 December 2026). The
          accessible name is the visible label; the tooltip is only a description. A button whenever anything is
          underfunded: with too little unallocated, the box asks before going below zero. aria-disabled while a run is
          in flight, so the focus the box gives back stays on it. */}
      {mayEdit && <button type="button" className="linkbtn" aria-disabled={busy || !target || undefined}
        aria-haspopup="dialog" aria-expanded={!!openBox} onKeyDown={holdRepeat}
        // The second click of a double click would close the box the first opened (or fund again): ignored.
        onClick={(e) => { if (e.detail > 1) return; press(e.currentTarget); }}
        aria-label={label} title={FUND_TOOLTIP}>{label}</button>}
      {openBox && (
        <FundBox totalCents={totalCents} fromUnallocatedCents={fromUnallocatedCents} sources={fundSources(data)} anchor={openBox.anchor}
          onClose={closeBox} onConfirm={(pick) => { closeBox(); void fund(pick); }} />
      )}
      {note && <small className="fundnote" role="status">{note}</small>}
    </div>
  );
}

/**
 * Fund until next pay (owner, 6 December 2026; SPEC 4.9), beside Underfunded, drawn as it is: "Needed before {day}", the
 * total, and "Fund until next pay", shown whenever the server offers it (`fund.untilPay`, today's month with a pay set up);
 * with nothing to add it says so, as Underfunded does. Fund behaves as Fund it does: at once when Unallocated covers it
 * all, otherwise the same purse box with this period's figures. Every figure is the server's; the toast and the undo label
 * come from the answer.
 */
function UntilPay({ data, target }: { data: BudgetMonth; target: WriteTarget | null }) {
  const toast = useToast();
  const invalidate = useInvalidateMoney();
  const history = useUndoHistory();
  const mayEdit = useMayEdit();
  const [busy, setBusy] = useState(false);
  const until = data.fund.untilPay;
  const [box, setBox] = useState<{ key: string | null; anchor: HTMLElement } | null>(null);
  const key = targetKey(target);
  const stale = box !== null && (box.key !== key || !until?.totalCents);
  const openBox = box && !stale ? box : null;
  useEffect(() => { if (stale) setBox(null); }, [stale]);
  const closeBox = useCallback((keepFocus = false) => {
    if (!keepFocus) box?.anchor.focus();
    setBox(null);
  }, [box]);
  // As Underfunded: a press that funds everything takes Fund away with the focus on it, so the focus goes to this fact, now
  // saying it is funded; only when the focus was lost, never taken from elsewhere.
  const fundedFact = useRef<HTMLDivElement>(null);
  const qc = useQueryClient();
  const funded = !!until && until.totalCents <= 0;
  const [refocus, setRefocus] = useState(false);
  useEffect(() => {
    if (!refocus || !funded) return;
    setRefocus(false);
    const lost = !document.activeElement || document.activeElement === document.body;
    if (lost) fundedFact.current?.focus();
  }, [refocus, funded]);
  if (!until) return null;
  const label = <span>Needed before {dayText(until.payDate)}</span>;
  if (funded) {
    return (
      <div className="fact untilpay" ref={fundedFact} tabIndex={-1}>
        {label}<b style={{ color: 'var(--ok)' }}>Nothing</b><span>funded until next pay</span>
      </div>
    );
  }
  const { totalCents, fromUnallocatedCents } = until;
  function press(anchor: HTMLElement) {
    if (!target || busy) return;
    if (openBox) return closeBox();
    if (fromUnallocatedCents === totalCents) void fund({ belowZero: false });
    else setBox({ key, anchor });
  }
  async function fund({ belowZero, source }: FundPick) {
    if (!target) return;
    setBusy(true);
    setRefocus(false);
    try {
      const { budgetId, month, mode } = target;
      const forBudget = api.forBudget(budgetId);
      // One step for the whole call, named by the server's count of categories it funded and the source (SPEC 4.14).
      const r = await history.track(budgetUndoPage(budgetId),
        () => (source ? forBudget.fundUntilPay(month, mode, belowZero, source.id) : forBudget.fundUntilPay(month, mode, belowZero)),
        (answer) => ({ id: answer.undoStepId, label: UNDO_TEXT.fundedUntilPay(answer.funded.length, source?.name) }));
      const message = untilPayMessage(r, (id) => findCategory(r.month.groups, id)?.name ?? 'a category', source?.name);
      await invalidate(budgetId);
      // Judged on the refresh that has just landed, as Underfunded does, so no flag waits to take the focus later.
      const landed = qc.getQueryData<BudgetMonth>(keys.budget(budgetId, month, target.scale, mode));
      setRefocus(landed?.fund.untilPay?.totalCents === 0);
      if (r.undoStepId && history.wasUndone(r.undoStepId)) return;
      toast(message);
    } catch (e) {
      toast(errorText(e));
      // A refusal (no pay any more, another month, a clash) means the offer on screen is stale: read the budget again.
      if (e instanceof ApiError && e.status === 409) await invalidate(target.budgetId);
    } finally {
      setBusy(false);
    }
  }
  return (
    <div className="fact untilpay">
      {label}<b>{formatMoney(totalCents)}</b>
      {mayEdit && <button type="button" className="linkbtn" aria-disabled={busy || !target || undefined}
        aria-haspopup="dialog" aria-expanded={!!openBox} onKeyDown={holdRepeat}
        onClick={(e) => { if (e.detail > 1) return; press(e.currentTarget); }}
        title={UNTIL_PAY_TOOLTIP}>Fund until next pay</button>}
      {openBox && (
        <FundBox totalCents={totalCents} fromUnallocatedCents={fromUnallocatedCents} sources={fundSources(data)} anchor={openBox.anchor}
          heading={`Fund ${formatMoney(totalCents)} until next pay`}
          onClose={closeBox} onConfirm={(pick) => { closeBox(); void fund(pick); }} />
      )}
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
export function Headline({ data, target, month, view, onView, currentMonth, onMonth, undo, layoutSwitch = true }: {
  data: BudgetMonth; target: WriteTarget | null; month: IsoMonth; view: BudgetView; onView: (patch: Partial<BudgetView>) => void;
  currentMonth: IsoMonth; onMonth: (m: IsoMonth) => void;
  /** Undo and Redo, as icons before the layout switch (SPEC 4.14, 4.30). */
  undo: UndoControls;
  /** False on a phone, which always shows the Board. */
  layoutSwitch?: boolean;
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
            <Underfunded data={data} target={target} />
            <UntilPay data={data} target={target} />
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
          <Seg label="Mode" className="mode" options={MODES} value={view.mode} onChange={(mode) => onView({ mode })} />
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
