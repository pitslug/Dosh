import { useEffect, useRef, useState } from 'react';
import { Pressable, RefreshControl, ScrollView, StyleSheet, View } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';
import type { BudgetCategory, BudgetMonth } from '../../../web/src/api/types';
import { errorText } from '../../../web/src/api/api';
import { leaves, visibleGroups } from '../../../web/src/budget/logic';
import { monthTitle } from '../../../web/src/dates';
import { formatMoney } from '../../../web/src/money';
import { STILL_SAVING, useMonth, useSigned } from '../data';
import { Heading, Icon, Pill, Row, Rows, T } from '../ui/parts';
import { C } from '../ui/theme';
import { AllocateSheet, CategoryCard, FundSheet, MoveSheet, moveOf, PickSheet, type FundKind, type Move } from './sheets';
import { categoryOf, holdsMoney, startOfMove, UNALLOCATED } from './sides';
import { underName } from './words';

type Open = { at: 'category'; id: string } | { at: 'allocate' } | { at: 'fund'; kind: FundKind } | { at: 'move'; move: Move } | { at: 'pick'; end: 'from' | 'to'; move: Move };

/** What each category has, with everything that is done to it opening over the page. `onMenu` opens the budgets. */
export function BudgetScreen({ onMenu }: { onMenu: () => void }) {
  const { budget, mayEdit, month, saving, say } = useSigned();
  const edges = useSafeAreaInsets();
  const read = useMonth();
  const [open, setOpen] = useState<Open | null>(null);
  const [unfolded, setUnfolded] = useState<ReadonlySet<string>>(new Set());
  const [pulled, setPulled] = useState(false);
  const data = read.data;
  const close = () => setOpen(null);
  /** Opens what moves money, unless the last change is still on its way. */
  const toChange = (act: () => void) => { if (saving) say({ text: STILL_SAVING }); else act(); };
  const toMove = (title: string, c: BudgetCategory) => data && setOpen({ at: 'move', move: moveOf(title, startOfMove(data, c)) });
  const fold = (id: string) => setUnfolded((was) => { const now = new Set(was); if (!now.delete(id)) now.add(id); return now; });
  const refresh = async () => { setPulled(true); await read.refetch(); setPulled(false); };

  const groups = data ? visibleGroups(data.groups).filter((g) => g.categories.length > 0) : [];
  const over = data && mayEdit ? leaves(groups).filter((c) => c.figures.availableCents < 0 && holdsMoney(data, c.id)) : [];
  return (
    <View style={{ flex: 1 }}>
      <View style={{ flex: 1 }} importantForAccessibility={open ? 'no-hide-descendants' : 'auto'}>
        <View style={[s.top, { paddingTop: edges.top + 10 }]}>
          <View style={s.bar}>
            <Pressable accessibilityRole="button" accessibilityLabel={`${budget.name}, budgets and signing out`} onPress={onMenu} style={s.who}>
              <T face="bold" color="#fff" numberOfLines={1} style={{ flexShrink: 1 }}>{budget.name}</T><Icon name="down" size={16} color="#fff" />
            </Pressable>
            <T color={C.onInk}>{monthTitle(month)}</T>
          </View>
          {data && (
            <View style={s.unallocated}>
              <View style={{ flex: 1 }}>
                <T color={C.onInk}>Unallocated</T>
                <T face="display" size={42} color={data.unallocatedCents < 0 ? C.overOnInk : '#fff'} adjustsFontSizeToFit numberOfLines={1} maxFontSizeMultiplier={1.2}>{formatMoney(data.unallocatedCents)}</T>
              </View>
              {mayEdit && groups.length > 0 && <Pressable accessibilityRole="button" onPress={() => toChange(() => setOpen({ at: 'allocate' }))} style={({ pressed }) => [s.allocate, pressed && { opacity: 0.7 }]}><T face="bold">Allocate</T></Pressable>}
            </View>
          )}
        </View>
        {read.isError && (
          <View style={s.stale} accessibilityRole="alert">
            <T style={{ flex: 1 }}>{errorText(read.error, "Can't reach your server.")}</T>
            <Pressable accessibilityRole="button" onPress={() => void read.refetch()} style={s.again}><T face="bold" color={C.now}>Try again</T></Pressable>
          </View>
        )}
        <ScrollView refreshControl={<RefreshControl refreshing={pulled} onRefresh={() => void refresh()} colors={[C.now]} />} contentContainerStyle={{ paddingBottom: edges.bottom + 110 }}>
          {over.slice(0, 3).map((c) => (
            <View key={c.id} style={s.over}>
              <T face="medium" color={C.overInk} style={{ flex: 1 }}>{`${c.name} is overspent by ${formatMoney(-c.figures.availableCents)}`}</T>
              <Pressable accessibilityRole="button" accessibilityLabel={`Cover ${c.name}`} onPress={() => toChange(() => toMove(`Cover ${c.name}`, c))} style={({ pressed }) => [s.cover, pressed && { opacity: 0.7 }]}><T face="bold" color="#fff">Cover it</T></Pressable>
            </View>
          ))}
          {groups.map((g) => (
            <View key={g.id}>
              <Heading>{g.name}</Heading>
              <Rows>{g.categories.map((c, i) => (!holdsMoney(data!, c.id)
                ? <Parent key={c.id} data={data!} category={c} first={i === 0} open={unfolded.has(c.id)} onFold={() => fold(c.id)} onOpen={(id) => setOpen({ at: 'category', id })} />
                : <Line key={c.id} data={data!} category={c} first={i === 0} onOpen={(id) => setOpen({ at: 'category', id })} />))}</Rows>
            </View>
          ))}
          {data && groups.length === 0 && <T color={C.muted} style={s.empty}>There is nothing to budget yet. Add categories on the website.</T>}
          {!data && read.isPending && <T color={C.muted} style={s.empty}>Loading…</T>}
        </ScrollView>
      </View>
      {data && open && <Over data={data} open={open} setOpen={setOpen} close={close} toMove={toMove} />}
    </View>
  );
}

function Over({ data, open, setOpen, close, toMove }: { data: BudgetMonth; open: Open; setOpen: (o: Open | null) => void; close: () => void; toMove: (title: string, c: BudgetCategory) => void }) {
  switch (open.at) {
    case 'category': {
      const c = categoryOf(data, { id: open.id });
      return c ? <CategoryCard data={data} category={c} onClose={close} onMove={() => toMove('Move money', c)} /> : <Gone then={close} />;
    }
    case 'allocate':
      return <AllocateSheet data={data} onClose={close} onAsk={(kind) => setOpen({ at: 'fund', kind })} onOne={() => setOpen({ at: 'move', move: moveOf('Allocate', { from: UNALLOCATED, to: null, cents: 0 }) })} />;
    case 'fund':
      return <FundSheet data={data} kind={open.kind} onClose={close} />;
    case 'move':
      return <MoveSheet data={data} move={open.move} onClose={close} onChange={(move) => setOpen({ at: 'move', move })} onPick={(end) => setOpen({ at: 'pick', end, move: open.move })} />;
    case 'pick': {
      const { end, move } = open;
      return <PickSheet data={data} title={end === 'from' ? 'From' : 'To'} not={move[end === 'from' ? 'to' : 'from']} onClose={() => setOpen({ at: 'move', move })} onPick={(side) => setOpen({ at: 'move', move: { ...move, [end]: side } })} />;
    }
  }
}

/** The category on screen was hidden or deleted elsewhere: its card closes. */
function Gone({ then }: { then: () => void }) {
  const done = useRef(then);
  useEffect(() => { done.current(); }, []);
  return null;
}

function Line({ data, category: c, first, inset, onOpen }: { data: BudgetMonth; category: BudgetCategory; first?: boolean; inset?: number; onOpen: (id: string) => void }) {
  return <Row name={c.name} sub={underName(data, c)} first={first} inset={inset} right={<Pill figures={c.figures} />} onPress={() => onOpen(c.id)} />;
}

/** A category that only adds up its line items: it opens to show them and has no card. Its figures are the server's. */
function Parent({ data, category: c, first, open, onFold, onOpen }: { data: BudgetMonth; category: BudgetCategory; first: boolean; open: boolean; onFold: () => void; onOpen: (id: string) => void }) {
  return (
    <>
      <Row first={first} expanded={open} onPress={onFold} sub={underName(data, c)} right={<Pill figures={c.figures} />}
        name={<View style={s.parent}><T face="bold">{c.name}</T><View style={open && { transform: [{ rotate: '90deg' }] }}><Icon name="right" size={16} /></View></View>} />
      {open && c.items.map((i) => <Line key={i.id} data={data} category={i} inset={22} onOpen={onOpen} />)}
    </>
  );
}

const s = StyleSheet.create({
  top: { backgroundColor: C.ink, paddingHorizontal: 16, paddingBottom: 16 },
  bar: { flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between', gap: 12, minHeight: 44 },
  who: { flexDirection: 'row', alignItems: 'center', gap: 6, minHeight: 44, flexShrink: 1 },
  unallocated: { flexDirection: 'row', alignItems: 'flex-end', gap: 12, marginTop: 6 },
  allocate: { minHeight: 46, justifyContent: 'center', paddingHorizontal: 16, borderRadius: 10, backgroundColor: C.nowBg, marginBottom: 4 },
  stale: { flexDirection: 'row', alignItems: 'center', gap: 12, paddingLeft: 16, paddingRight: 8, backgroundColor: C.shortBg, minHeight: 52 },
  again: { minHeight: 44, justifyContent: 'center', paddingHorizontal: 8 },
  over: { flexDirection: 'row', alignItems: 'center', gap: 12, paddingHorizontal: 16, paddingVertical: 9, backgroundColor: C.overBg },
  cover: { minHeight: 44, justifyContent: 'center', paddingHorizontal: 14, borderRadius: 9, backgroundColor: C.over },
  parent: { flexDirection: 'row', alignItems: 'center', gap: 5 },
  empty: { padding: 24, textAlign: 'center' },
});
