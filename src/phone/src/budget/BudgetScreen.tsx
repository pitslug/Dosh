import { useEffect, useRef, useState, type ReactNode } from 'react';
import { Pressable, RefreshControl, ScrollView, StyleSheet, View } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';
import type { BudgetCategory, BudgetMonth, IsoMonth } from '../../../web/src/api/types';
import { leaves, pillClass, visibleGroups } from '../../../web/src/budget/logic';
import { addMonths, monthShortTitle, monthTitle } from '../../../web/src/dates';
import { formatMoney } from '../../../web/src/money';
import type { Sum } from '../amount';
import { STILL_SAVING, useLast, useMonth, useSigned } from '../data';
import { Heading, Icon, Pill, Row, Rows, Stale, T } from '../ui/parts';
import { C } from '../ui/theme';
import { AllocateSheet, AllocationCard, FundSheet, MoveSheet, moveOf, PickSheet, RecentSheet, withEnds, type FundKind, type Move } from './sheets';
import { categoryOf, holdsMoney, startOfMove, UNALLOCATED } from './sides';
import { monthBeside, underName } from './words';

type Open = { at: 'category' | 'recent'; id: string; sum: Sum | null } | { at: 'allocate' } | { at: 'fund'; kind: FundKind } | { at: 'move'; move: Move } | { at: 'pick'; end: 'from' | 'to'; move: Move };

/** What each category has in `month`, with everything that is done to it opening over the page. `onTurn` turns to another month
 * and `onMenu` opens the budgets. `tabs` is drawn at the page's foot, under its sheets. */
export function BudgetScreen({ month, onTurn, onMenu, tabs }: { month: IsoMonth; onTurn: (to: IsoMonth) => void; onMenu: () => void; tabs: ReactNode }) {
  const { budget, mayEdit, month: own, news, saving, say } = useSigned();
  const edges = useSafeAreaInsets();
  const read = useMonth(month);
  const [open, setOpen] = useState<Open | null>(null);
  const [unfolded, setUnfolded] = useState<ReadonlySet<string>>(new Set());
  const [pulled, setPulled] = useState<IsoMonth | null>(null); // the month being read again by a pull
  // A sheet belongs to the month it was opened on: when that changes, it closes for good.
  const [was, setWas] = useState(month);
  if (was !== month) { setWas(month); setOpen(null); }
  const data = read.data;
  // While a month is read for the first time the page keeps its categories and its place, with no figures: never another month's.
  const kept = useLast(data);
  const shown = data ?? (read.isPending ? kept : undefined);
  const close = () => setOpen(null);
  const card = (id: string) => setOpen({ at: 'category', id, sum: null });
  /** Opens what moves money, unless the last change is still on its way. */
  const toChange = (act: () => void) => { if (saving) say({ text: STILL_SAVING }); else act(); };
  const toMove = (title: string, c: BudgetCategory) => data && setOpen({ at: 'move', move: moveOf(title, startOfMove(data, c)) });
  const fold = (id: string) => setUnfolded((was) => { const now = new Set(was); if (!now.delete(id)) now.add(id); return now; });
  const refresh = async () => { setPulled(month); await read.refetch(); setPulled((now) => (now === month ? null : now)); };

  const groups = shown ? visibleGroups(shown.groups).filter((g) => g.categories.length > 0) : [];
  const over = data && mayEdit ? leaves(groups).filter((c) => c.figures.availableCents < 0 && holdsMoney(data, c.id)) : [];
  const step = (by: 1 | -1) => {
    const to = addMonths(month, by);
    return <Pressable accessibilityRole="button" accessibilityLabel={by < 0 ? 'Month before' : 'Month after'} disabled={to === month} onPress={() => onTurn(to)} style={({ pressed }) => [s.step, pressed && { opacity: 0.6 }]}><Icon name={by < 0 ? 'left' : 'right'} size={20} color={C.onInk} /></Pressable>;
  };
  return (
    <View style={{ flex: 1 }}>
      <View style={{ flex: 1 }} importantForAccessibility={open ? 'no-hide-descendants' : 'auto'}>
        <View style={[s.top, { paddingTop: edges.top + 10 }]}>
          <View style={s.bar}>
            <Pressable accessibilityRole="button" accessibilityLabel={`${budget.name}, budgets and signing out${news ? ', new version available' : ''}`} onPress={onMenu} style={s.who}>
              <T face="bold" color="#fff" numberOfLines={1} style={{ flexShrink: 1 }}>{budget.name}</T><Icon name="down" size={16} color="#fff" />{news && <View style={s.news} />}
            </Pressable>
            <View style={s.month}>
              {step(-1)}
              <T face="medium" color="#fff" accessibilityLabel={monthTitle(month)} accessibilityLiveRegion="polite" maxFontSizeMultiplier={1.2} style={s.monthName}>{monthShortTitle(month)}</T>
              {step(1)}
            </View>
          </View>
          {shown && (
            <View style={s.unallocated}>
              <View style={{ flex: 1 }}>
                <T color={C.onInk}>Unallocated</T>
                <T face="display" size={42} color={data && data.unallocatedCents < 0 ? C.overOnInk : '#fff'} adjustsFontSizeToFit numberOfLines={1} maxFontSizeMultiplier={1.2}>{data ? formatMoney(data.unallocatedCents) : ' '}</T>
              </View>
              {mayEdit && groups.length > 0 && <Pressable accessibilityRole="button" disabled={!data} onPress={() => toChange(() => setOpen({ at: 'allocate' }))} style={({ pressed }) => [s.allocate, (pressed || !data) && { opacity: 0.7 }]}><T face="bold">Allocate</T></Pressable>}
            </View>
          )}
        </View>
        {month !== own && (
          <View style={s.other}>
            <T style={{ flex: 1 }}>{`${month > own ? 'Looking ahead to' : 'Looking back at'} ${monthBeside(month, own)}`}</T>
            <Pressable accessibilityRole="button" onPress={() => onTurn(own)} style={({ pressed }) => [s.back, pressed && { opacity: 0.6 }]}><T face="bold" color={C.now}>This month</T></Pressable>
          </View>
        )}
        {read.isError && <Stale error={read.error} onAgain={() => void read.refetch()} />}
        <ScrollView refreshControl={<RefreshControl refreshing={pulled === month} onRefresh={() => void refresh()} colors={[C.now]} />} contentContainerStyle={{ paddingBottom: 40 }}>
          {over.slice(0, 3).map((c) => (
            <View key={c.id} style={s.over}>
              <T face="medium" color={C.overInk} style={{ flex: 1 }}>{`${c.name} is overspent by ${formatMoney(-c.figures.availableCents)}`}</T>
              <Pressable accessibilityRole="button" accessibilityLabel={`Cover ${c.name}`} onPress={() => toChange(() => toMove(`Cover ${c.name}`, c))} style={({ pressed }) => [s.cover, pressed && { opacity: 0.7 }]}><T face="bold" color="#fff">Cover it</T></Pressable>
            </View>
          ))}
          {groups.map((g) => (
            <View key={g.id}>
              <Heading>{g.name}</Heading>
              <Rows>{g.categories.map((c, i) => (!holdsMoney(shown!, c.id)
                ? <Parent key={c.id} data={shown!} waiting={!data} category={c} first={i === 0} open={unfolded.has(c.id)} onFold={() => fold(c.id)} onOpen={card} />
                : <Line key={c.id} data={shown!} waiting={!data} category={c} first={i === 0} onOpen={card} />))}</Rows>
            </View>
          ))}
          {data && groups.length === 0 && <T color={C.muted} style={s.empty}>There is nothing to budget yet. Add categories on the website.</T>}
          {!data && read.isPending && <T color={C.muted} style={s.empty}>Loading…</T>}
        </ScrollView>
        {tabs}
      </View>
      {data && open && <Over data={data} open={open} setOpen={setOpen} close={close} toMove={toMove} />}
    </View>
  );
}

function Over({ data, open, setOpen, close, toMove }: { data: BudgetMonth; open: Open; setOpen: (o: Open | null) => void; close: () => void; toMove: (title: string, c: BudgetCategory) => void }) {
  switch (open.at) {
    case 'category':
    case 'recent': {
      const c = categoryOf(data, open);
      if (!c || !holdsMoney(data, c.id)) return <Gone then={close} />;
      if (open.at === 'recent') return <RecentSheet category={c} onClose={() => setOpen({ ...open, at: 'category' })} />;
      return <AllocationCard data={data} category={c} sum={open.sum} onChange={(sum) => setOpen({ ...open, sum })} onClose={close} onMove={() => toMove('Move money', c)} onRecent={() => setOpen({ ...open, at: 'recent' })} />;
    }
    case 'allocate':
      return <AllocateSheet data={data} onClose={close} onAsk={(kind) => setOpen({ at: 'fund', kind })} onOne={() => setOpen({ at: 'move', move: moveOf('Allocate', { from: UNALLOCATED, to: null }) })} />;
    case 'fund':
      return <FundSheet data={data} kind={open.kind} onClose={close} />;
    case 'move':
      return <MoveSheet data={data} move={open.move} onClose={close} onChange={(move) => setOpen({ at: 'move', move })} onPick={(end) => setOpen({ at: 'pick', end, move: open.move })} />;
    case 'pick': {
      const { end, move } = open;
      return <PickSheet data={data} title={end === 'from' ? 'From' : 'To'} not={move[end === 'from' ? 'to' : 'from']} onClose={() => setOpen({ at: 'move', move })} onPick={(side) => setOpen({ at: 'move', move: withEnds(move, { [end]: side }) })} />;
    }
  }
}

/** The category on screen was hidden or deleted elsewhere, or now holds line items: its card closes. */
function Gone({ then }: { then: () => void }) {
  const done = useRef(then);
  useEffect(() => { done.current(); }, []);
  return null;
}

/** What is at a category's right and under its name belongs to the month: both are left empty while another is read (`waiting`). */
function Line({ data, waiting, category: c, first, inset, onOpen }: { data: BudgetMonth; waiting: boolean; category: BudgetCategory; first?: boolean; inset?: number; onOpen: (id: string) => void }) {
  return <Row name={c.name} sub={waiting ? ' ' : pillClass(c) === 'snoozed' ? 'Snoozed' : underName(data, c)} first={first} inset={inset} right={waiting ? undefined : <Pill category={c} />} onPress={waiting ? undefined : () => onOpen(c.id)} />;
}

/** A category that only adds up its line items: it opens to show them and has no card. Its figures are the server's. */
function Parent({ data, waiting, category: c, first, open, onFold, onOpen }: { data: BudgetMonth; waiting: boolean; category: BudgetCategory; first: boolean; open: boolean; onFold: () => void; onOpen: (id: string) => void }) {
  return (
    <>
      <Row first={first} expanded={open} onPress={onFold} sub={waiting ? ' ' : underName(data, c)} right={waiting ? undefined : <Pill category={c} />}
        name={<View style={s.parent}><T face="bold">{c.name}</T><View style={open && { transform: [{ rotate: '90deg' }] }}><Icon name="right" size={16} /></View></View>} />
      {open && c.items.map((i) => <Line key={i.id} data={data} waiting={waiting} category={i} inset={22} onOpen={onOpen} />)}
    </>
  );
}

const s = StyleSheet.create({
  news: { width: 10, height: 10, borderRadius: 5, marginLeft: 2, backgroundColor: C.linkOnInk },
  top: { backgroundColor: C.ink, paddingHorizontal: 16, paddingBottom: 16 },
  bar: { flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between', gap: 12, minHeight: 44 },
  who: { flexDirection: 'row', alignItems: 'center', gap: 6, minHeight: 44, flexShrink: 1 },
  month: { flexDirection: 'row', alignItems: 'center', marginRight: -12 },
  monthName: { minWidth: 76, textAlign: 'center' },
  step: { width: 44, height: 48, alignItems: 'center', justifyContent: 'center' },
  other: { flexDirection: 'row', alignItems: 'center', gap: 12, minHeight: 48, paddingLeft: 16, paddingRight: 8, backgroundColor: C.shortBg },
  back: { minHeight: 48, justifyContent: 'center', paddingHorizontal: 8 },
  unallocated: { flexDirection: 'row', alignItems: 'flex-end', gap: 12, marginTop: 6 },
  allocate: { minHeight: 46, justifyContent: 'center', paddingHorizontal: 16, borderRadius: 10, backgroundColor: C.nowBg, marginBottom: 4 },
  over: { flexDirection: 'row', alignItems: 'center', gap: 12, paddingHorizontal: 16, paddingVertical: 9, backgroundColor: C.overBg },
  cover: { minHeight: 44, justifyContent: 'center', paddingHorizontal: 14, borderRadius: 9, backgroundColor: C.over },
  parent: { flexDirection: 'row', alignItems: 'center', gap: 5 },
  empty: { padding: 24, textAlign: 'center' },
});
