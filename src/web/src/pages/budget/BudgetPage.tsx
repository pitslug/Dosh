import { useEffect, useMemo, useRef, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import type { BudgetCategory, IsoMonth } from '../../api/types';
import { today } from '../../clock';
import { parseMonthParam, toIsoMonth } from '../../dates';
import { effectiveLayout, effectiveMode } from '../../budget/layouts';
import { emptyReason, findCategory, leaves, visibleGroups } from '../../budget/logic';
import { writeTarget } from '../../budget/target';
import type { TextContext } from '../../budget/text';
import { useAccounts, useBudget, useScheduledItems } from '../../queries';
import { HIDE_TEXT, UNDO_TEXT } from '../../labels';
import { budgetUndoPage } from '../../register/undo';
import { useUndoControls } from '../../shell/useUndoControls';
import { focusHome } from '../../shell/focusHome';
import { useBudgetId } from '../../budgets/scope';
import { useCanEdit } from '../../budgets/access';
import { useBodyClass } from '../../ui/useBodyClass';
import { useFocusTarget } from '../../ui/useFocusTarget';
import { PHONE_QUERY, useMediaQuery } from '../../ui/useMediaQuery';
import { Headline } from './Headline';
import { ModeBar } from './ModeBar';
import { ListLayout } from './ListLayout';
import { BoardLayout, ComingUp } from './BoardLayout';
import { RunwayLayout } from './RunwayLayout';
import { ExplainPanel } from './ExplainPanel';
import { WholeBudgetPanel, type OpenLevels } from './WholeBudgetPanel';
import { afterPress, type OnPress } from './rowPress';
import { useRowArrows } from './useRowArrows';
import { NeedDialog } from './NeedDialog';
import { useAllocate } from './useAllocate';
import { useFundPress } from './useFundPress';
import { MoveBox } from './MoveBox';
import { useMove } from './useMove';
import { useBudgetView, type BudgetView } from './useBudgetView';
import { useBudgetRowMenu } from './BudgetRowMenu';
import { useCollapsedGroups } from './useCollapsedGroups';
import { useGroupPanel } from './GroupPanel';
import { PanelGrip } from '../../shell/PanelGrip';
import { DETAIL_PANEL, detailCap, widthStyle } from '../../shell/panelWidth';
import { usePanelWidth } from '../../shell/usePanelWidth';
import { GettingStartedCard } from './GettingStartedCard';
import { useGettingStarted } from './useGettingStarted';

/** The window open over the page. Categories are edited in the Categories window; the row menu offers Rename and Hide. */
type Open = { kind: 'need'; categoryId: string } | null;

/** A category's row or tile on the page, if it is drawn (its group may be folded). */
const rowOf = (id: string) => document.querySelector<HTMLElement>(`[data-cat="${id}"]`);

export function BudgetPage() {
  // The budget in the address decides what is read; writes go to `data.budgetId`, the budget whose figures are shown.
  const budgetId = useBudgetId();
  const [chosen, setView] = useBudgetView(budgetId);
  // A phone shows the Board whatever was chosen, and the choice is kept for a wider screen (brief 9.2).
  const phone = useMediaQuery(PHONE_QUERY);
  const layout = effectiveLayout(chosen.layout, phone);
  // Plan belongs to the List alone (owner, 21 December 2026): the Runway and the Board read, draw and write in Now, and the
  // stored mode is kept as chosen, so the List shows it again. Everything below reads `view`, never `chosen`'s mode.
  const view: BudgetView = { mode: effectiveMode(chosen.mode, layout), layout: chosen.layout };
  useBodyClass('plan', view.mode === 'plan');
  const [params, setParams] = useSearchParams();
  const currentMonth = toIsoMonth(today());
  const month = parseMonthParam(params.get('month')) ?? currentMonth;
  const setMonth = (m: IsoMonth) => setParams(m === currentMonth ? {} : { month: m }, { replace: true });
  // The table is the month only (owner, 3 December 2026): every read from this page is at the month scale.
  const budget = useBudget(budgetId, month, 'month', view.mode);
  const { data: scheduledItems = [] } = useScheduledItems(budgetId);
  const { data: accounts = [] } = useAccounts(budgetId);
  // Nothing is chosen when the page opens: the panel is about the whole budget (owner, 27 December 2026; SPEC 4.46).
  const [selected, setSelected] = useState<string | null>(null);
  const [openLevels, setOpenLevels] = useState<OpenLevels>({});
  const moveFocus = useFocusTarget();
  const [collapsed, setCollapsed] = useState<Set<string>>(new Set());
  // Collapsed groups are display only: the selection, Fund it and every figure are untouched.
  const [shutGroups, onToggleGroup] = useCollapsedGroups(budgetId);
  const [open, setOpen] = useState<Open>(null);
  // The category panel's width (owner, 8 December 2026), kept per browser, the same at every budget.
  const detail = usePanelWidth(DETAIL_PANEL, detailCap);

  const data = budget.data;
  // Every write goes to the month on screen, and none while another month is loading behind it, nor any for someone who may not
  // change the budget (SPEC 4.39): with no target the figures are not buttons and no box opens.
  const canEdit = useCanEdit();
  const mayEdit = canEdit === 'yes';
  const target = mayEdit ? writeTarget(data, budget.isPlaceholderData) : null;
  // Whether a category may be allocated to is judged from the budget as sent: hiding every line item of a category
  // empties its items in the shown data, but it is still a parent and the server refuses an allocation to it.
  const mayAllocate = useMemo(() => {
    const ids = new Set(data ? leaves(data.groups).map((c) => c.id) : []);
    return (c: BudgetCategory) => ids.has(c.id);
  }, [data]);
  const allocate = useAllocate(target, mayAllocate);
  const mover = useMove(target, mayAllocate);
  // The row menu (owner, 2 December 2026) acts on the shown categories of the budget on screen.
  const shownData = useMemo(() => (data ? { ...data, groups: visibleGroups(data.groups) } : undefined), [data]);
  // Each way to fund is held once: the headline and the whole budget's panel both have its button (SPEC 4.46).
  const fundMonth = useFundPress({ kind: 'underfunded', data: shownData, target });
  const fundUntilPay = useFundPress({ kind: 'untilPay', data: shownData, target });
  const rowMenu = useBudgetRowMenu({ data: shownData, mayAllocate, mover, onSelect: setSelected, onNeed: (id) => setOpen({ kind: 'need', categoryId: id }), layout });
  // The group panel (owner, 4 December 2026): a group's name renames, hides or deletes it, on the budget as sent.
  const groupPanel = useGroupPanel({ data, target });
  // Undo and redo for this budget's allocations (SPEC 4.14), on the budget whose figures are shown.
  const undo = useUndoControls(data ? budgetUndoPage(data.budgetId) : null,
    allocate.editing || mover.open ? UNDO_TEXT.amountOpen : rowMenu.asking || groupPanel.asking ? HIDE_TEXT.questionOpen : null);
  // Getting started (SPEC 4.38): ticked only from the server's facts, gone once all are done or it is put away, and back from the menu.
  const start = useGettingStarted(budgetId, mayEdit ? data?.gettingStarted : undefined);
  const starting = start.show;
  // Why nothing shows, if nothing does: from every group and category, hidden ones included. Getting started says it instead.
  // Not until it is known who is looking, or the note would show for a moment before Getting started takes its place.
  const empty = useMemo(() => (data && !starting && canEdit !== 'unknown' ? emptyReason(data.groups) : null), [data, starting, canEdit]);
  const shown = shownData;
  const ctx: TextContext | null = useMemo(() => data ? {
    month: data.month, weeksInMonth: data.weeksInMonth, weekCountWeekday: data.weekCountWeekday,
    scheduled: new Map(scheduledItems.map((s) => [s.id, s])), accounts, buffer: data.buffer, mayEdit, savings: true,
  } : null, [data, scheduledItems, accounts, mayEdit]);

  // Up and Down choose the next category, or the one before, while one is chosen (owner, 1 January 2027; SPEC 4.46).
  useRowArrows(shownData?.groups, selected, setSelected);

  // The need window gives the focus back to what opened it; when that has gone (Getting started's step, done meanwhile), the page's own place takes it.
  const needOpen = useRef(false);
  useEffect(() => {
    if (needOpen.current && !open && (document.activeElement === document.body || document.activeElement === null)) focusHome();
    needOpen.current = !!open;
  }, [open]);

  // The error pane only when there is nothing to show: a failed refresh never unmounts the page or an open window.
  if (budget.error && !data) return <div className="col"><p className="pane pad" role="alert">{budget.error.message}</p></div>;
  if (!shown || !ctx) return <div className="col" aria-busy="true" />;

  const all = leaves(shown.groups);
  // Getting started's needs step opens the need window for the first category on the page that may hold a need and has none:
  // never a card's or loan's payment category, a category whose line items are all hidden, or the nominated monthly buffer, in effect or not.
  const withoutNeed = all.find((c) => c.kind === 'normal' && !c.need && c.id !== data?.buffer?.categoryId && mayAllocate(c));
  const selectedCat = selected ? findCategory(shown.groups, selected) : undefined;
  const selectedId = selectedCat?.id ?? null;
  const press: OnPress = (id, second = false) => setSelected((cur) => afterPress(cur, id, second));
  /** Whole budget, in a category's panel: the focus goes back to its row, or to the panel when the row is not drawn. */
  const showWhole = (id: string) => { setSelected(null); moveFocus(() => rowOf(id) ?? document.querySelector<HTMLElement>('[data-panel-focus]')); };
  /** A category's name in the whole budget's panel: its row takes the focus, or its panel when the row is not drawn. */
  const pick = (id: string) => { setSelected(id); moveFocus(() => rowOf(id) ?? document.querySelector<HTMLElement>('#category-panel .backall')); };
  const toggle = (id: string) => setCollapsed((s) => { const n = new Set(s); if (n.has(id)) n.delete(id); else n.add(id); return n; });
  const needCategory = open?.kind === 'need' && data ? findCategory(data.groups, open.categoryId) : undefined;

  return (
    <div className="col">
      <Headline data={shown} fundMonth={fundMonth} fundUntilPay={fundUntilPay} month={month} view={view} onView={setView} currentMonth={currentMonth} onMonth={setMonth} undo={undo} layoutSwitch={!phone} modeSwitch={layout === 'list'} />
      {starting && data && (
        <GettingStartedCard data={data} facts={data.gettingStarted} accounts={accounts} withoutNeed={withoutNeed}
          onSetNeeds={(id) => setOpen({ kind: 'need', categoryId: id })} reopened={start.reopened} onAway={start.putAway} />
      )}
      <ModeBar data={shown} view={view} />
      {budget.error && (
        <p className="pane pad" role="alert">{budget.error.message}{' '}<button type="button" className="btn sm" onClick={() => void budget.refetch()}>Try again</button></p>
      )}
      {layout === 'board' && <ComingUp data={shown} />}
      <div className="inner" style={widthStyle(DETAIL_PANEL, detail.width)}>
        {layout === 'list' && (
          <ListLayout data={shown} empty={empty} view={view} ctx={ctx} selectedId={selectedId} onSelect={setSelected} onPress={press}
            collapsed={collapsed} onToggle={toggle} allocate={allocate} mover={mover} shutGroups={shutGroups} onToggleGroup={onToggleGroup} rowMenu={rowMenu.hooks}
            allGroups={data?.groups ?? []} groupName={groupPanel.name} />
        )}
        {layout === 'runway' && (
          <RunwayLayout data={shown} empty={empty} today={today()} selectedId={selectedId} onPress={press} collapsed={collapsed} onToggle={toggle}
            shutGroups={shutGroups} onToggleGroup={onToggleGroup} rowMenu={rowMenu.hooks} allGroups={data?.groups ?? []} groupName={groupPanel.name} />
        )}
        {layout === 'board' && (
          <BoardLayout data={shown} empty={empty} ctx={ctx} selectedId={selectedId} onPress={press}
            shutGroups={shutGroups} onToggleGroup={onToggleGroup} rowMenu={rowMenu.hooks} />
        )}
        {selectedCat && (
          <ExplainPanel category={selectedCat} data={shown} view={view} ctx={ctx} allocate={allocate} mover={mover} onWhole={() => showWhole(selectedCat.id)}
            onEditNeed={(e) => { e.currentTarget.focus(); setOpen({ kind: 'need', categoryId: selectedCat.id }); }} />
        )}
        {!selectedCat && all.length > 0 && (
          <WholeBudgetPanel data={shown} month={fundMonth} until={fundUntilPay} currentMonth={currentMonth} open={openLevels} onOpen={(level, isOpen) => setOpenLevels((o) => ({ ...o, [level]: isOpen }))} onPick={pick} />
        )}
        {/* The panel's width is the person's (owner, 8 December 2026): the handle on its left edge, in the grid's gap. */}
        {all.length > 0 && <PanelGrip panel={detail} side="left" label="Resize the category panel" controls="category-panel" panelOf={(g) => g.previousElementSibling as HTMLElement | null} />}
      </div>
      {/* The budget as sent: the move box leaves hidden categories out itself, either way (SPEC 4.6). */}
      <MoveBox data={data ?? shown} mover={mover} />
      {fundMonth.box}
      {fundUntilPay.box}
      {rowMenu.menu}
      {groupPanel.panel}
      {needCategory && mayEdit && open?.kind === 'need' && <NeedDialog key={open.categoryId} budgetId={shown.budgetId} category={needCategory} onClose={() => setOpen(null)} />}
    </div>
  );
}
