import { Pressable, StyleSheet, useWindowDimensions, View } from 'react-native';
import { amountShown, KEYS, pressKey } from '../amount';
import { Icon, T } from './parts';
import { C } from './theme';

/** On a short screen the keys and the amount give up some height, so the whole keypad shows above the button. */
const useShort = () => useWindowDimensions().height < 720;

/** The amount being typed, large. `way` colours money out red and money in green (owner, 20 December 2026); `signed` says it with a minus too, where nothing else does. */
export function Amount({ text, way, signed = false }: { text: string; way?: 'out' | 'in'; signed?: boolean }) {
  const short = useShort();
  const color = way === 'out' ? C.over : way === 'in' ? C.ok : text ? C.ink : '#90a09f';
  return <T face="display" size={short ? 40 : 52} color={color} accessibilityLiveRegion="polite" adjustsFontSizeToFit numberOfLines={1} maxFontSizeMultiplier={1} style={[s.amount, short && { paddingTop: 6, paddingBottom: 6 }, way && !text ? { opacity: 0.55 } : null]}>{`${signed && way === 'out' ? '−' : ''}${amountShown(text)}`}</T>;
}

/** `stored`: the amount is one already saved or filled in, so the first figure typed starts it again, as typing over a selection does. */
export function Keypad({ text, onChange, off = false, stored = false }: { text: string; onChange: (text: string) => void; off?: boolean; stored?: boolean }) {
  const short = useShort();
  return (
    <View style={s.keys}>
      {KEYS.map((key) => (
        <View key={key} style={s.cell}>
          <Pressable accessibilityRole="button" accessibilityState={{ disabled: off }} disabled={off} accessibilityLabel={key === 'erase' ? 'Delete' : key === '00' ? 'Double zero' : key} onPress={() => onChange(pressKey(stored && key !== 'erase' ? '' : text, key))}
            style={({ pressed }) => [s.key, short && { minHeight: 44 }, pressed && { backgroundColor: C.nowBg }]}>
            {key === 'erase' ? <Icon name="erase" size={26} /> : <T face="display" size={22} maxFontSizeMultiplier={1.2}>{key}</T>}
          </Pressable>
        </View>
      ))}
    </View>
  );
}

const s = StyleSheet.create({
  amount: { textAlign: 'center', paddingHorizontal: 16, paddingTop: 14, paddingBottom: 14 },
  keys: { flexDirection: 'row', flexWrap: 'wrap', backgroundColor: C.paper, padding: 4, paddingBottom: 0 },
  cell: { width: '33.333%', padding: 3 },
  key: { minHeight: 50, borderRadius: 10, backgroundColor: C.surface, alignItems: 'center', justifyContent: 'center' },
});
