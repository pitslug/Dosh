import { useLayoutEffect, useRef, type ReactNode } from 'react';
import { Platform, Pressable, StyleSheet, Text, useWindowDimensions, View, type AccessibilityState, type StyleProp, type TextProps, type ViewStyle } from 'react-native';
import Svg, { Path, Rect } from 'react-native-svg';
import { errorText } from '../../../web/src/api/api';
import { availableClass } from '../../../web/src/budget/logic';
import { formatMoney } from '../../../web/src/money';
import { CANT_REACH } from '../refused';
import { C, F } from './theme';

type Face = keyof typeof F;
/** Every word in the app. The phone's own text size applies, up to a half again, so a figure still fits its row. */
export function T({ face = 'body', size = 16, color = C.ink, style, ...rest }: TextProps & { face?: Face; size?: number; color?: string }) {
  const Words = Platform.OS === 'web' && rest.adjustsFontSizeToFit ? FitText : Text;
  return <Words maxFontSizeMultiplier={1.5} {...rest} style={[{ fontFamily: F[face], fontSize: size, color, fontVariant: ['tabular-nums'] }, style]} />;
}

/** `adjustsFontSizeToFit` on the web, which React Native for Web leaves out: a long figure is drawn smaller, never cut short. */
function FitText(props: TextProps) {
  const box = useRef<never>(null);
  useWindowDimensions(); // drawn again, and so measured again, when the page is turned
  useLayoutEffect(() => {
    const el = box.current as HTMLElement | null;
    const size = StyleSheet.flatten(props.style)?.fontSize;
    if (!el || !size) return;
    let now = size;
    el.style.fontSize = `${now}px`;
    while (el.scrollWidth > el.clientWidth && now > 12) { now -= 1; el.style.fontSize = `${now}px`; }
  });
  return <Text {...props} ref={box} />;
}

/**
 * A control's state in the words each platform takes: React Native for Web drops `accessibilityState`. On the web a button that
 * is the chosen one is `pressed`; `selected` belongs to a tab.
 */
export function stateOf(state: AccessibilityState, chosen: 'aria-selected' | 'aria-pressed' = 'aria-selected'): object {
  if (Platform.OS !== 'web') return { accessibilityState: state };
  return { 'aria-expanded': state.expanded, 'aria-checked': state.checked, 'aria-busy': state.busy, [chosen]: state.selected };
}

const ICONS = {
  close: 'M6 6l12 12M18 6L6 18', right: 'M9 6l6 6-6 6', down: 'M6 9l6 6 6-6', left: 'M15 5l-7 7 7 7', tick: 'M5 12.5l4.5 4.5L19 7.5', erase: 'M20 6H9l-5 6 5 6h11zM12 10l4 4M16 10l-4 4',
  link: 'M10 14l4-4M9 8l2-2a4 4 0 0 1 6 6l-2 2M15 16l-2 2a4 4 0 0 1-6-6l2-2',
  refresh: 'M20 11a8 8 0 1 0-2.3 5.7M20 5v6h-6',
  swap: 'M8 20V5M4 9l4-4 4 4M16 4v15M12 15l4 4 4-4', list: 'M4 6h16M4 12h16M4 18h10', plus: 'M12 5v14M5 12h14',
  eye: 'M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12zM12 9a3 3 0 1 0 0 6a3 3 0 1 0 0-6z',
  eyeOff: 'M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12zM12 9a3 3 0 1 0 0 6a3 3 0 1 0 0-6zM4 4l16 16',
} as const;
export function Icon({ name, size = 24, color = C.ink, width = 2 }: { name: keyof typeof ICONS | 'card'; size?: number; color?: string; width?: number }) {
  const line = { stroke: color, strokeWidth: width, strokeLinecap: 'round', strokeLinejoin: 'round', fill: 'none' } as const;
  return (
    <Svg width={size} height={size} viewBox="0 0 24 24" accessible={false}>
      {name === 'card' ? <><Rect x={3} y={5.5} width={18} height={13} rx={2.5} {...line} /><Path d="M3 10h18M7 15h3" {...line} /></> : <Path d={ICONS[name]} {...line} />}
    </Svg>
  );
}

/** A button of words: filled, or an outline. While `busy` it waits and takes no press. `dark`: on the ink of the sign-in pages. */
export function Button({ label, onPress, ghost = false, busy = false, off = false, dark = false, style }: { label: string; onPress: () => void; ghost?: boolean; busy?: boolean; off?: boolean; dark?: boolean; style?: StyleProp<ViewStyle> }) {
  return (
    <Pressable accessibilityRole="button" {...stateOf({ busy, disabled: busy || off })} disabled={busy || off} onPress={onPress}
      style={({ pressed }) => [s.button, dark && s.dark, ghost && (dark ? s.darkGhost : s.ghost), off && s.off, (pressed || busy) && s.dim, style]}>
      <T face="bold" size={dark ? 17 : 16} color={off ? '#52636a' : ghost === dark ? '#fff' : C.ink} style={{ textAlign: 'center' }}>{label}</T>
    </Pressable>
  );
}

const PILL = { snoozed: [C.paper, C.muted], ok: [C.nowBg, C.okInk], short: [C.shortBg, C.short], over: [C.overBg, C.over], zero: ['transparent', C.muted] } as const;
const SAID: Record<string, string> = { over: ', overspent', short: ', short', snoozed: ', snoozed' };
/** A category's Available, coloured as the website's: the state is also read out. */
export function Pill({ category }: { category: Parameters<typeof availableClass>[0] }) {
  const kind = availableClass(category) as keyof typeof PILL;
  const money = formatMoney(category.figures.availableCents);
  return (
    <View style={[s.pill, { backgroundColor: PILL[kind][0] }, kind === 'zero' && s.zero]}>
      <T face={kind === 'zero' ? 'body' : kind === 'snoozed' ? 'medium' : 'bold'} color={PILL[kind][1]} accessibilityLabel={money + (SAID[kind] ?? '')}>{money}</T>
    </View>
  );
}

/** One line of a list: a name, what is under it, and what is at its right. A button when it does something. */
export function Row({ name, sub, right, onPress, inset = 0, first = false, label, expanded, checked }: {
  name: ReactNode; sub?: string; right?: ReactNode; onPress?: () => void; inset?: number; first?: boolean; label?: string; expanded?: boolean; checked?: boolean;
}) {
  const inside = (
    <>
      <View style={[s.rowLine, { marginLeft: 16 + inset }, first && { borderTopWidth: 0 }]} />
      <View style={[s.rowIn, { paddingLeft: 16 + inset }]}>
        <View style={s.rowWords}>
          {typeof name === 'string' ? <T face="bold">{name}</T> : name}
          {sub ? <T size={14} color={C.muted}>{sub}</T> : null}
        </View>
        {right}
      </View>
    </>
  );
  if (!onPress) return <View>{inside}</View>;
  return (
    <Pressable accessibilityRole={checked === undefined ? 'button' : 'radio'} accessibilityLabel={label} {...stateOf({ expanded, checked })} onPress={onPress}
      style={({ pressed }) => pressed && { backgroundColor: '#f1f6f4' }}>{inside}</Pressable>
  );
}
/** What is on screen could not be read again: it stays, under these words. */
export function Stale({ error, onAgain }: { error: unknown; onAgain: () => void }) {
  return (
    <View style={s.stale} accessibilityRole="alert">
      <T style={{ flex: 1 }}>{errorText(error, CANT_REACH)}</T>
      <Pressable accessibilityRole="button" onPress={onAgain} style={s.again}><T face="bold" color={C.now}>Try again</T></Pressable>
    </View>
  );
}
export const Rows = ({ children }: { children: ReactNode }) => <View style={s.rows}>{children}</View>;
export const Heading = ({ children }: { children: string }) => <T face="display" size={15} accessibilityRole="header" style={s.heading}>{children}</T>;

const s = StyleSheet.create({
  button: { minHeight: 52, borderRadius: 12, backgroundColor: C.now, alignItems: 'center', justifyContent: 'center', paddingHorizontal: 16 },
  ghost: { backgroundColor: 'transparent', borderWidth: 1, borderColor: C.edge },
  dark: { minHeight: 54, backgroundColor: C.nowBg },
  darkGhost: { backgroundColor: 'transparent', borderWidth: 1, borderColor: '#6a8087' },
  off: { backgroundColor: '#d4dddb' },
  dim: { opacity: 0.65 },
  pill: { minWidth: 92, alignItems: 'flex-end', paddingHorizontal: 11, paddingVertical: 4, borderRadius: 99 },
  zero: { borderWidth: 1, borderColor: C.line },
  rows: { backgroundColor: C.surface, borderTopWidth: 1, borderBottomWidth: 1, borderColor: C.line },
  rowLine: { borderTopWidth: 1, borderColor: C.line },
  rowIn: { minHeight: 57, paddingRight: 16, paddingVertical: 8, flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between', gap: 12 },
  rowWords: { flex: 1 },
  stale: { flexDirection: 'row', alignItems: 'center', gap: 12, paddingLeft: 16, paddingRight: 8, backgroundColor: C.shortBg, minHeight: 52 },
  again: { minHeight: 44, justifyContent: 'center', paddingHorizontal: 8 },
  heading: { paddingHorizontal: 16, paddingTop: 20, paddingBottom: 7 },
});
