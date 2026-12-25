import { useEffect, useRef, useState, type ComponentRef } from 'react';
import { Platform, StyleSheet, TextInput, View, type TextInputProps } from 'react-native';
import { T } from './parts';
import { C } from './theme';

const LENGTH = 6;
const PLACES = [0, 1, 2, 3, 4, 5];
const web = Platform.OS === 'web';

/**
 * The code after a change: digits alone, at most six. A whole code that came in one go (a paste, a phone's own filling in) takes
 * the place of what was there, wherever it landed; anything else is what the box holds.
 */
export function codeAfter(text: string, old: string): string {
  const now = text.replace(/\D/g, '');
  let start = 0, end = 0;
  while (start < old.length && start < now.length && now[start] === old[start]) start += 1;
  while (end < old.length - start && end < now.length - start && now[now.length - 1 - end] === old[old.length - 1 - end]) end += 1;
  const came = now.slice(start, now.length - end);
  return (came.length >= LENGTH ? came : now).slice(0, LENGTH);
}

/** A box that takes the focus whenever `asked` rises (its first draw is `autoFocus`'s, where it has it). */
export function useAskedFocus(asked: number) {
  const box = useRef<ComponentRef<typeof TextInput>>(null);
  const seen = useRef(asked);
  useEffect(() => {
    if (seen.current !== asked) box.current?.focus();
    seen.current = asked;
  }, [asked]);
  return box;
}

/**
 * The six-digit code from an authenticator app (docs/SPEC.md 4.45): six drawn boxes over ONE real text box, never six, so a
 * paste, a phone's own filling in, Backspace and TalkBack work as in any box. The real one is under the drawn ones, which let
 * every press through to it. It is see-through by its colours, never by opacity, and its caret is coloured, not hidden: a phone
 * may take a box at opacity 0 for a hidden one, and Android offers no Paste on one with a hidden caret.
 *
 * `onChange` runs only when the code changes, so a page that sends on the sixth digit sends once for each code typed. `wrong`:
 * the code last sent was refused, and every box is red, and its edge twice as wide.
 */
export function CodeBox({ value, onChange, wrong, asked, ...rest }: { value: string; onChange: (code: string) => void; wrong: boolean; asked: number } & Omit<TextInputProps, 'value' | 'onChange'>) {
  const box = useAskedFocus(asked);
  const [on, setOn] = useState(false);
  /** The caret stays at the end, since the text itself is not seen; a selection is left alone. */
  function keepAtEnd({ start, end }: { start: number; end: number }) {
    if (start !== end || end === value.length || !box.current) return;
    if (web) (box.current as unknown as HTMLInputElement).setSelectionRange(value.length, value.length);
    else box.current.setSelection(value.length, value.length);
  }
  return (
    <View>
      <TextInput {...rest} ref={box} value={value} style={[s.real, ON_WEB]} inputMode="numeric" autoComplete="one-time-code" textContentType="oneTimeCode" autoCorrect={false}
        cursorColor="transparent" selectionColor="transparent" selectionHandleColor="transparent" underlineColorAndroid="transparent"
        onFocus={() => setOn(true)} onBlur={() => setOn(false)} onSelectionChange={(e) => keepAtEnd(e.nativeEvent.selection)}
        onChangeText={(text) => { const code = codeAfter(text, value); if (code !== value) onChange(code); }} />
      <View style={s.cells} pointerEvents="none" aria-hidden>
        {PLACES.map((i) => (
          <View key={i} style={[s.place, i === 3 && s.apart]}>
            <View testID="code-cell" style={[s.cell, on && i === Math.min(value.length, LENGTH - 1) && s.next, wrong && s.wrong]}>
              <T face="bold" size={26} color="#fff">{value[i] ?? ''}</T>
            </View>
          </View>
        ))}
      </View>
    </View>
  );
}

/**
 * The browser's own: no second ring around a box whose next place is lit, no caret (`cursorColor` is Android's alone), and the long wait holds off the colours a browser gives
 * a box it has filled in, which cannot be set.
 */
const ON_WEB = (web ? { outlineStyle: 'none', caretColor: 'transparent', transitionProperty: 'background-color, color', transitionDuration: '0s', transitionDelay: '100000s' } : {}) as object;

const s = StyleSheet.create({
  real: { position: 'absolute', left: 0, right: 0, top: 0, bottom: 0, padding: 0, borderWidth: 0, backgroundColor: 'transparent', color: '#ffffff01', fontSize: 17 }, // the least there is: Android draws 'transparent' text black
  cells: { flexDirection: 'row', gap: 8 },
  place: { flex: 1, height: 60 }, // the edge is drawn inside it, so a wider one moves nothing
  cell: { position: 'absolute', left: 0, right: 0, top: 0, bottom: 0, alignItems: 'center', justifyContent: 'center', borderWidth: 1, borderColor: C.fieldEdge, borderRadius: 12, backgroundColor: C.field },
  apart: { marginLeft: 10 },
  next: { borderWidth: 2, borderColor: C.linkOnInk },
  wrong: { borderWidth: 2, borderColor: C.overOnInk },
});
