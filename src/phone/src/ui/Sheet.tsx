import { createContext, useContext, useEffect, useRef, useState, type ReactNode } from 'react';
import { AccessibilityInfo, Animated, BackHandler, Easing, Keyboard, Pressable, StyleSheet, useWindowDimensions, View } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';
import { Icon, T } from './parts';
import { C } from './theme';

/** How many sheets are open, for whoever draws something over the page (the message). */
export const SheetsContext = createContext<(open: 1 | -1) => void>(() => undefined);

/** How much of the screen the phone's own keyboard covers, above the bar at the foot. */
export function useKeyboard(): number {
  const [height, setHeight] = useState(() => Keyboard.metrics()?.height ?? 0); // it may be up already
  useEffect(() => {
    const on = [Keyboard.addListener('keyboardDidShow', (e) => setHeight(e.endCoordinates.height)), Keyboard.addListener('keyboardDidHide', () => setHeight(0))];
    return () => on.forEach((x) => x.remove());
  }, []);
  return height;
}

/**
 * A page drawn over the one behind. Android's Back, the X and a press outside close it. `tall` keeps one height whatever it
 * holds (every category's card, owner 20 December 2026); `full` covers the screen.
 */
export function Sheet({ title, onClose, size = 'fit', children }: { title: string; onClose: () => void; size?: 'fit' | 'card' | 'tall' | 'full'; children: ReactNode }) {
  const { height } = useWindowDimensions();
  const edges = useSafeAreaInsets();
  const count = useContext(SheetsContext);
  useEffect(() => { count(1); return () => count(-1); }, [count]);
  const close = useRef(onClose);
  close.current = onClose;
  useEffect(() => {
    const back = BackHandler.addEventListener('hardwareBackPress', () => { close.current(); return true; });
    return () => back.remove();
  }, []);
  const keyboard = useKeyboard();
  const up = useRef(new Animated.Value(60)).current;
  useEffect(() => {
    let gone = false;
    void AccessibilityInfo.isReduceMotionEnabled().then((still) => {
      if (gone) return;
      if (still) up.setValue(0); else Animated.timing(up, { toValue: 0, duration: 180, easing: Easing.out(Easing.quad), useNativeDriver: true }).start();
    });
    return () => { gone = true; };
  }, [up]);
  const tall = size === 'card' ? height * 0.78 : size === 'tall' ? height * 0.9 : undefined;
  return (
    <View style={s.veil} accessibilityViewIsModal>
      <Pressable style={StyleSheet.absoluteFill} accessible={false} importantForAccessibility="no" testID="veil" onPress={onClose} />
      <Animated.View testID="sheet" style={[s.sheet, { transform: [{ translateY: up }], paddingBottom: edges.bottom + keyboard, maxHeight: height * 0.92 }, tall !== undefined && { height: tall },
        size === 'full' && { height: '100%', maxHeight: '100%', borderTopLeftRadius: 0, borderTopRightRadius: 0, paddingTop: edges.top }]}>
        <View style={s.bar}>
          <T face="display" size={21} accessibilityRole="header" style={{ flex: 1 }}>{title}</T>
          <Pressable accessibilityRole="button" accessibilityLabel="Close" onPress={onClose} style={s.close}><Icon name="close" /></Pressable>
        </View>
        {children}
      </Animated.View>
    </View>
  );
}

const s = StyleSheet.create({
  veil: { position: 'absolute', top: 0, right: 0, bottom: 0, left: 0, backgroundColor: '#14262d88', justifyContent: 'flex-end' },
  sheet: { backgroundColor: C.surface, borderTopLeftRadius: 22, borderTopRightRadius: 22, overflow: 'hidden' },
  bar: { flexDirection: 'row', alignItems: 'center', minHeight: 58, paddingLeft: 16, paddingRight: 8, paddingTop: 10, paddingBottom: 4 },
  close: { width: 44, height: 44, alignItems: 'center', justifyContent: 'center' },
});
