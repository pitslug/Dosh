import { useEffect, useRef, useState, type ComponentRef } from 'react';
import { Pressable, ScrollView, StyleSheet, View } from 'react-native';
import type { BudgetMonth, Cents, Id } from '../../../web/src/api/types';
import { centsToEntry, formatMoney } from '../../../web/src/money';
import { amountShown } from '../amount';
import { categoryOf, sideName, type Side } from '../budget/sides';
import { PickSheet } from '../budget/sheets';
import { Keypad } from '../ui/Keypad';
import { Button, Icon, T, stateOf } from '../ui/parts';
import { Sheet } from '../ui/Sheet';
import { C } from '../ui/theme';
import { leftOf, lineCents, newLine, overOf, splitFits, without, type Line } from './split';

const PLACE = ['first', 'second', 'third', 'fourth', 'fifth'];
/** A line's category as it is shown: by its name now, or by the one it was stored with when it is hidden. */
export const lineName = (data: BudgetMonth, l: Line) => (l.id ? sideName(data, { id: l.id }) ?? l.stored ?? null : null);

/**
 * One transaction shared between categories (docs/SPEC.md 4.41; owner, 21 December 2026). The first takes what the others leave, so
 * only the others are typed. It works on lines of its own: the X leaves the transaction as it was, and Done hands them over, or the
 * one category left when the others have been taken away.
 */
export function SplitSheet({ title, total, way, data, start, suggested, onDone, onClose }: {
  title: string; total: Cents; way: 'in' | 'out'; data: BudgetMonth; start: Line[]; suggested: Side[]; onDone: (lines: Line[] | Id | null) => void; onClose: () => void;
}) {
  const [lines, setLines] = useState(start);
  const [on, setOn] = useState<number | null>(null); // the line being typed, by its key
  const [fresh, setFresh] = useState(true); // the first figure starts its amount again
  const [choosing, setChoosing] = useState<number | null>(null);
  const places = useRef(new Map<number, number>()); // where each line is
  const scroll = useRef<ComponentRef<typeof ScrollView>>(null);
  const change = (key: number, to: Partial<Line>) => setLines((was) => was.map((l) => (l.key === key ? { ...l, ...to } : l)));
  const select = (key: number | null) => { setOn(key); setFresh(true); };

  // The line being typed is brought into view once the keys have taken their room: told any sooner, Android still measures the list
  // at its old height and stays where it is.
  useEffect(() => {
    if (on === null || choosing !== null) return;
    const timer = setTimeout(() => { const y = places.current.get(on); if (y !== undefined) scroll.current?.scrollTo({ y: Math.max(0, y - 30), animated: true }); }, 80);
    return () => clearTimeout(timer);
  }, [choosing, on]);

  const at = lines.findIndex((l) => l.key === choosing);
  if (at >= 0) {
    const line = lines[at]!, taken = new Set(lines.filter((l) => l !== line).map((l) => l.id));
    return <PickSheet data={data} title={`Split: ${PLACE[at] ?? 'another'} category`} spending suggested={suggested.filter((x) => x.id && !taken.has(x.id))} onClose={() => setChoosing(null)}
      onPick={(side) => { change(line.key, { id: side.id, stored: null }); setChoosing(null); if (line.text !== null) select(line.key); }} />;
  }

  const left = leftOf(lines, total), over = overOf(lines, total), typing = lines.findIndex((l) => l.key === on), current = typing < 0 ? null : lines[typing]!;
  const rest = lines.findIndex((l) => l.text === null), none = rest >= 0 && over === 0 && lineCents(lines, rest, total) === 0;
  const remove = (i: number) => {
    const others = without(lines, i);
    if (others.length < 2) return onDone(others[0]?.id ?? null);
    select(null);
    setLines(others);
  };
  const add = () => { const line = newLine(); setLines([...lines, line]); setChoosing(line.key); };
  return (
    <Sheet title={title} size="full" onClose={onClose}>
      <T face="display" size={40} color={way === 'out' ? C.over : C.ok} adjustsFontSizeToFit numberOfLines={1} maxFontSizeMultiplier={1} style={s.total}>{formatMoney(total)}</T>
      <ScrollView ref={scroll} style={{ flex: 1 }}>
        {lines.map((l, i) => {
          const name = lineName(data, l), called = name ?? `the ${PLACE[i] ?? 'other'} category`, cents = lineCents(lines, i, total), held = l.id ? categoryOf(data, { id: l.id })?.figures.availableCents : undefined, about = l.text === null ? 'Takes what is left' : held !== undefined ? `${formatMoney(held)} available` : '', mine = l.key === on;
          return (
            <View key={l.key} style={[s.line, mine && { backgroundColor: C.nowBg }]} onLayout={(e) => { places.current.set(l.key, e.nativeEvent.layout.y); }}>
              <Pressable accessibilityRole="button" accessibilityLabel={[name ?? 'Choose a category', `${PLACE[i] ?? 'another'} category of the split`, about, l.memo].filter(Boolean).join(', ')} onPress={() => setChoosing(l.key)} style={s.name}>
                <T face="bold" color={name ? C.ink : C.now} numberOfLines={1}>{name ?? 'Choose a category'}</T>
                {about ? <T size={14} color={C.muted}>{about}</T> : null}
                {l.memo ? <T size={14} color={C.muted} numberOfLines={1}>{l.memo}</T> : null}
              </Pressable>
              <Pressable accessibilityRole="button" accessibilityLabel={`Amount for ${called}, ${formatMoney(cents)}`} {...stateOf({ expanded: mine })} onPress={() => select(mine ? null : l.key)} style={s.amount}>
                <T face={l.text === null && !mine ? 'medium' : 'bold'} size={18} color={cents < 0 ? C.over : l.text === null && !mine ? C.muted : C.ink} numberOfLines={1}>{mine && l.text !== null && !fresh ? amountShown(l.text) : formatMoney(cents)}</T>
              </Pressable>
              <Pressable accessibilityRole="button" accessibilityLabel={`Remove ${called}`} onPress={() => remove(i)} style={s.remove}><Icon name="close" size={18} color={C.muted} /></Pressable>
            </View>
          );
        })}
        <Pressable accessibilityRole="button" onPress={add} style={s.add}><Icon name="plus" size={20} color={C.now} /><T face="bold" color={C.now}>Add a category</T></Pressable>
      </ScrollView>
      {(left !== 0 || over > 0 || none) && (
        <View style={s.left} accessibilityLiveRegion="polite">
          <T style={{ flex: 1 }}>{left > 0 ? `${formatMoney(left)} left to split` : over > 0 ? `${formatMoney(over)} too much` : `Nothing left for ${(lines[rest] && lineName(data, lines[rest])) ?? 'the first category'}`}</T>
          {left > 0 && current && <Pressable accessibilityRole="button" onPress={() => { change(current.key, { text: centsToEntry(lineCents(lines, typing, total) + left) }); setFresh(true); }} style={s.take}><T face="bold" color={C.now}>{`Add to ${lineName(data, current) ?? 'this category'}`}</T></Pressable>}
        </View>
      )}
      {current && <Keypad stored={fresh} text={current.text ?? centsToEntry(Math.max(0, lineCents(lines, typing, total)))} onChange={(text) => { setFresh(false); change(current.key, { text }); }} />}
      <View style={s.foot}><Button label="Done" off={!splitFits(lines, total, (l) => lineName(data, l))} onPress={() => onDone(lines)} /></View>
    </Sheet>
  );
}

const s = StyleSheet.create({
  total: { textAlign: 'center', paddingHorizontal: 16, paddingTop: 4, paddingBottom: 12 },
  line: { flexDirection: 'row', alignItems: 'center', minHeight: 60, borderTopWidth: 1, borderColor: C.line },
  name: { flex: 1, minHeight: 60, justifyContent: 'center', paddingLeft: 16, paddingVertical: 8 },
  amount: { minHeight: 60, minWidth: 92, justifyContent: 'center', alignItems: 'flex-end', paddingHorizontal: 8 },
  remove: { width: 48, minHeight: 60, alignItems: 'center', justifyContent: 'center' },
  add: { flexDirection: 'row', alignItems: 'center', gap: 8, minHeight: 54, paddingHorizontal: 16, borderTopWidth: 1, borderColor: C.line },
  left: { flexDirection: 'row', alignItems: 'center', gap: 12, minHeight: 56, paddingLeft: 16, paddingRight: 8, backgroundColor: C.shortBg },
  take: { minHeight: 44, justifyContent: 'center', paddingHorizontal: 8 },
  foot: { padding: 10, paddingTop: 8, backgroundColor: C.paper },
});
