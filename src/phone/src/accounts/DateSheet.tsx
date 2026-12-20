import { useState } from 'react';
import { Pressable, StyleSheet, View } from 'react-native';
import type { IsoDate } from '../../../web/src/api/types';
import { calendarWeeks, FIRST_DATE, LAST_DATE, longDate, monthYear, parseIso, shiftMonthKeepingDay, toIso } from '../../../web/src/dates';
import { Icon, T } from '../ui/parts';
import { Sheet } from '../ui/Sheet';
import { C } from '../ui/theme';

/** A month of days, Monday first. Choosing one takes it. */
export function DateSheet({ value, onPick, onClose }: { value: IsoDate; onPick: (date: IsoDate) => void; onClose: () => void }) {
  const [month, setMonth] = useState(() => parseIso(value));
  const today = toIso(new Date());
  const turn = (by: 1 | -1) => setMonth((m) => shiftMonthKeepingDay(new Date(m.getFullYear(), m.getMonth(), 1), by));
  const step = (by: 1 | -1) => <Pressable accessibilityRole="button" accessibilityLabel={by < 0 ? 'Month before' : 'Month after'} onPress={() => turn(by)} style={s.step}><Icon name={by < 0 ? 'left' : 'right'} size={22} /></Pressable>;
  return (
    <Sheet title="Date" onClose={onClose}>
      <View style={s.bar}>{step(-1)}<T face="bold" accessibilityLiveRegion="polite">{monthYear(month)}</T>{step(1)}</View>
      <View style={s.week}>{['M', 'T', 'W', 'T', 'F', 'S', 'S'].map((d, i) => <T key={i} size={13} color={C.muted} style={s.day} accessible={false}>{d}</T>)}</View>
      {calendarWeeks(month).map((week) => (
        <View key={toIso(week[0]!)} style={s.week}>
          {week.map((d) => {
            const iso = toIso(d), on = iso === value, other = d.getMonth() !== month.getMonth(), off = iso < FIRST_DATE || iso > LAST_DATE;
            return (
              <Pressable key={iso} accessibilityRole="button" accessibilityLabel={`${longDate(d)} ${d.getFullYear()}${iso === today ? ', today' : ''}`} accessibilityState={{ selected: on, disabled: off }} disabled={off} onPress={() => onPick(iso)} style={[s.cell, on && s.on]}>
                <T face={on || iso === today ? 'bold' : 'body'} color={on ? '#fff' : iso === today ? C.now : other ? '#90a09f' : C.ink} maxFontSizeMultiplier={1.2}>{d.getDate()}</T>
              </Pressable>
            );
          })}
        </View>
      ))}
      <View style={{ height: 14 }} />
    </Sheet>
  );
}

const s = StyleSheet.create({
  bar: { flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between', paddingHorizontal: 12 },
  step: { width: 48, height: 48, alignItems: 'center', justifyContent: 'center' },
  week: { flexDirection: 'row', paddingHorizontal: 12 },
  day: { flex: 1, textAlign: 'center', paddingVertical: 6 },
  cell: { flex: 1, height: 46, alignItems: 'center', justifyContent: 'center', borderRadius: 12 },
  on: { backgroundColor: C.now },
});
