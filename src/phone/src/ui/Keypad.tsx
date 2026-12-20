import { Pressable, StyleSheet, View } from 'react-native';
import { amountShown, KEYS, pressKey } from '../amount';
import { Icon, T } from './parts';
import { C } from './theme';

/** The amount being typed, large. `way` colours money out red and money in green (owner, 20 December 2026). */
export function Amount({ text, way }: { text: string; way?: 'out' | 'in' }) {
  const color = way === 'out' ? C.over : way === 'in' ? C.ok : text ? C.ink : '#90a09f';
  return <T face="display" size={52} color={color} accessibilityLiveRegion="polite" adjustsFontSizeToFit numberOfLines={1} maxFontSizeMultiplier={1} style={[s.amount, way && !text ? { opacity: 0.55 } : null]}>{amountShown(text)}</T>;
}

export function Keypad({ text, onChange }: { text: string; onChange: (text: string) => void }) {
  return (
    <View style={s.keys}>
      {KEYS.map((key) => (
        <View key={key} style={s.cell}>
          <Pressable accessibilityRole="button" accessibilityLabel={key === 'erase' ? 'Delete' : key === '.' ? 'Point' : key} onPress={() => onChange(pressKey(text, key))}
            style={({ pressed }) => [s.key, pressed && { backgroundColor: C.nowBg }]}>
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
