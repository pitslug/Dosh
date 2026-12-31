import { Pressable, StyleSheet, useWindowDimensions, View } from 'react-native';
import { amountShown, KEYS, pressKey, type Key, type Op } from '../amount';
import { Icon, stateOf, T } from './parts';
import { C } from './theme';

/** On a short screen the keys and the amount give up some height, so the whole keypad shows above the button. */
export const useShort = () => useWindowDimensions().height < 720;

/** The amount being typed, large. `way` colours money out red and money in green (owner, 20 December 2026); `signed` says it with a minus too, where nothing else does. */
export function Amount({ text, way, signed = false }: { text: string; way?: 'out' | 'in'; signed?: boolean }) {
  const short = useShort();
  const color = way === 'out' ? C.over : way === 'in' ? C.ok : text ? C.ink : '#90a09f';
  return <T face="display" size={short ? 40 : 52} color={color} accessibilityLiveRegion="polite" adjustsFontSizeToFit numberOfLines={1} maxFontSizeMultiplier={1} style={[s.amount, short && { paddingTop: 6, paddingBottom: 6 }, way && !text ? { opacity: 0.55 } : null]}>{`${signed && way === 'out' ? '−' : ''}${amountShown(text)}`}</T>;
}

/** `stored`: the amount is one already saved or filled in, so the first figure typed starts it again, as typing over a selection does. */
export function Keypad({ text, onChange, off = false, stored = false }: { text: string; onChange: (text: string) => void; off?: boolean; stored?: boolean }) {
  return <Keys off={off} onKey={(key) => onChange(pressKey(stored && key !== 'erase' ? '' : text, key))} />;
}

const OPS: [Op, string, string][] = [['+', '+', 'Plus'], ['-', '−', 'Minus']];
/** The keys themselves. With `onOp` a plus and a minus stand beside them, and `op` is the one the figure is being worked with. */
export function Keys({ onKey, onOp, op = null, off = false }: { onKey: (key: Key) => void; onOp?: (op: Op) => void; op?: Op | null; off?: boolean }) {
  const short = useShort();
  return (
    <View style={s.pad}>
      <View style={s.keys}>
        {KEYS.map((key) => (
          <View key={key} style={s.cell}>
            <Pressable accessibilityRole="button" accessibilityState={{ disabled: off }} disabled={off} accessibilityLabel={key === 'erase' ? 'Delete' : key === '00' ? 'Double zero' : key} onPress={() => onKey(key)}
              style={({ pressed }) => [s.key, short && { minHeight: 44 }, pressed && { backgroundColor: C.nowBg }]}>
              {key === 'erase' ? <Icon name="erase" size={26} /> : <T face="display" size={22} maxFontSizeMultiplier={1.2}>{key}</T>}
            </Pressable>
          </View>
        ))}
      </View>
      {onOp && (
        <View style={{ flex: 1 }}>
          {OPS.map(([key, sign, name]) => (
            <View key={key} style={s.opCell}>
              <Pressable accessibilityRole="button" accessibilityLabel={name} {...stateOf({ selected: op === key, disabled: off }, 'aria-pressed')} disabled={off} onPress={() => onOp(key)}
                style={({ pressed }) => [s.op, op === key && { backgroundColor: C.now }, pressed && { opacity: 0.65 }]}>
                <T face="display" size={28} color={op === key ? '#fff' : C.nowInk} maxFontSizeMultiplier={1.2}>{sign}</T>
              </Pressable>
            </View>
          ))}
        </View>
      )}
    </View>
  );
}

const s = StyleSheet.create({
  amount: { textAlign: 'center', paddingHorizontal: 16, paddingTop: 14, paddingBottom: 14 },
  pad: { flexDirection: 'row', backgroundColor: C.paper, padding: 4, paddingBottom: 0 },
  keys: { flex: 3, flexDirection: 'row', flexWrap: 'wrap' },
  opCell: { flex: 1, padding: 3 },
  op: { flex: 1, borderRadius: 10, backgroundColor: C.nowBg, alignItems: 'center', justifyContent: 'center' },
  cell: { width: '33.333%', padding: 3 },
  key: { minHeight: 50, borderRadius: 10, backgroundColor: C.surface, alignItems: 'center', justifyContent: 'center' },
});
