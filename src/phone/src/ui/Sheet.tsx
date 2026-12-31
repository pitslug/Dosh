import { createContext, useContext, useEffect, useRef, useState, type ReactNode } from 'react';
import { AccessibilityInfo, Animated, Easing, Keyboard, Platform, Pressable, StyleSheet, useWindowDimensions, View } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';
import { useBack } from '../back';
import { Icon, T } from './parts';
import { C } from './theme';

/** How many sheets are open, for whoever draws something over the page (the message). */
export const SheetsContext = createContext<(open: 1 | -1) => void>(() => undefined);

/** How much of the screen the phone's own keyboard covers, above the bar at the foot. */
function useAndroidKeyboard(): number {
  const [height, setHeight] = useState(() => Keyboard.metrics()?.height ?? 0); // it may be up already
  useEffect(() => {
    const on = [Keyboard.addListener('keyboardDidShow', (e) => setHeight(e.endCoordinates.height)), Keyboard.addListener('keyboardDidHide', () => setHeight(0))];
    return () => on.forEach((x) => x.remove());
  }, []);
  return height;
}

/**
 * How much of the page the keyboard covers: the browser reports no keyboard, only what is left visible (docs/SPEC.md 4.44). A
 * page zoomed in with two fingers also leaves less visible, with no keyboard at all, so while it is zoomed nothing is lifted.
 */
export function keyboardOver(view: Pick<VisualViewport, 'height' | 'offsetTop'> & { scale?: number } | null | undefined, page: number): number {
  if (!view || Math.abs((view.scale ?? 1) - 1) > 0.01) return 0;
  return Math.max(0, Math.round(page - view.height - view.offsetTop));
}
function useWebKeyboard(): number {
  const [height, setHeight] = useState(() => keyboardOver(window.visualViewport, window.innerHeight));
  useEffect(() => {
    const view = window.visualViewport;
    if (!view) return;
    const on = () => setHeight(keyboardOver(view, window.innerHeight));
    on();
    view.addEventListener('resize', on);
    view.addEventListener('scroll', on);
    return () => { view.removeEventListener('resize', on); view.removeEventListener('scroll', on); };
  }, []);
  return height;
}

/** Android has `Keyboard.metrics`; the web has none (it threw there), and lifts by the visual viewport. */
export const useKeyboard: () => number = Platform.OS === 'web' ? useWebKeyboard : useAndroidKeyboard;

/**
 * The page's height, whatever the keyboard covers: React Native for Web's own window height is only what the keyboard leaves,
 * and a sheet already gives up what is covered (`useKeyboard`), so a height taken from that would lose it twice.
 */
function useWebPageHeight(): number {
  const [height, setHeight] = useState(() => window.innerHeight);
  useEffect(() => {
    const on = () => setHeight(window.innerHeight);
    on();
    window.addEventListener('resize', on);
    return () => window.removeEventListener('resize', on);
  }, []);
  return height;
}
export const usePageHeight: () => number = Platform.OS === 'web' ? useWebPageHeight : () => useWindowDimensions().height;

/** Where the focus goes once no sheet is open: what had it when the first opened, through every sheet that took over since. */
let opener: Element | null = null;
const dialogs = () => [...document.querySelectorAll('[role="dialog"]')];

/**
 * On the web a sheet is a dialog (docs/SPEC.md 4.44): React Native for Web drops what tells Android's screen reader so. It takes
 * the focus as it opens or turns into another (a new title), unless a box inside asked for it. The last sheet to close gives it
 * back to the button the first came from, never to a box, whose keyboard would come up. Escape closes the top sheet, heard on the
 * document before anything else: React Native for Web's text boxes let no key out. The shade behind is no control: the X is the
 * one that is named.
 */
function useDialog(title: string, onClose: () => void) {
  const at = useRef<View>(null);
  const latest = useRef(onClose);
  latest.current = onClose;
  const [from] = useState(() => (Platform.OS === 'web' ? document.activeElement : null)); // read before a box inside takes it
  useEffect(() => {
    if (Platform.OS !== 'web') return;
    opener ??= from;
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== 'Escape' || e.repeat || e.isComposing || dialogs().at(-1) !== (at.current as unknown)) return;
      e.preventDefault();
      latest.current();
    };
    document.addEventListener('keydown', onKey, true);
    return () => {
      document.removeEventListener('keydown', onKey, true);
      if (dialogs().length > 0) return; // another took over
      const to = opener;
      opener = null;
      const free = !document.activeElement || document.activeElement === document.body;
      if (free && to instanceof HTMLElement && to.isConnected && !to.matches('input, textarea')) to.focus({ preventScroll: true });
    };
  }, [from]);
  useEffect(() => {
    if (Platform.OS !== 'web') return;
    const sheet = at.current as unknown as HTMLElement | null;
    if (sheet && !sheet.contains(document.activeElement)) sheet.focus({ preventScroll: true });
  }, [title]);
  if (Platform.OS !== 'web') return { sheet: {}, veil: {} };
  return { sheet: { ref: at, role: 'dialog', 'aria-modal': true, 'aria-label': title, tabIndex: -1 } as object, veil: { 'aria-hidden': true, tabIndex: -1 } as object };
}

/**
 * A page drawn over the one behind. Back (`useBack`), the X and a press outside close it. `tall` keeps one height whatever it
 * holds; `card` does too, a little lower (every category's transactions, owner 20 December 2026); `most` is as tall as what it
 * holds, and may take more of a small screen than the others; `full` covers the screen. `sub` stands under the title.
 */
export function Sheet({ title, sub, onClose, size = 'fit', children }: { title: string; sub?: string; onClose: () => void; size?: 'fit' | 'most' | 'card' | 'tall' | 'full'; children: ReactNode }) {
  const height = usePageHeight();
  const edges = useSafeAreaInsets();
  const count = useContext(SheetsContext);
  useEffect(() => { count(1); return () => count(-1); }, [count]);
  useBack(onClose);
  const keyboard = useKeyboard();
  const dialog = useDialog(title, onClose);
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
      <Pressable style={StyleSheet.absoluteFill} accessible={false} importantForAccessibility="no" testID="veil" onPress={onClose} {...dialog.veil} />
      <Animated.View testID="sheet" {...dialog.sheet} style={[s.sheet, { transform: [{ translateY: up }], paddingBottom: edges.bottom + keyboard, maxHeight: size === 'most' ? Math.min(height * 0.96, height - edges.top) : height * 0.92 }, tall !== undefined && { height: tall },
        size === 'full' && { height: '100%', maxHeight: '100%', borderTopLeftRadius: 0, borderTopRightRadius: 0, paddingTop: edges.top }, Platform.OS === 'web' && NO_RING]}>
        <View style={s.bar}>
          <View style={{ flex: 1 }}>
            <T face="display" size={21} accessibilityRole="header">{title}</T>
            {sub ? <T size={14} color={C.muted}>{sub}</T> : null}
          </View>
          <Pressable accessibilityRole="button" accessibilityLabel="Close" onPress={onClose} style={s.close}><Icon name="close" /></Pressable>
        </View>
        {children}
      </Animated.View>
    </View>
  );
}

/** The whole sheet holds the focus only so that the keyboard and the screen reader start there. */
const NO_RING = { outlineStyle: 'none' } as object;
const s = StyleSheet.create({
  veil: { position: 'absolute', top: 0, right: 0, bottom: 0, left: 0, backgroundColor: '#14262d88', justifyContent: 'flex-end' },
  sheet: { backgroundColor: C.surface, borderTopLeftRadius: 22, borderTopRightRadius: 22, overflow: 'hidden' },
  bar: { flexDirection: 'row', alignItems: 'center', minHeight: 58, paddingLeft: 16, paddingRight: 8, paddingTop: 10, paddingBottom: 4 },
  close: { width: 44, height: 44, alignItems: 'center', justifyContent: 'center' },
});
