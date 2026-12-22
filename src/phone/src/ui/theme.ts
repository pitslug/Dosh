import { Platform } from 'react-native';

/** The mock-up's colours and faces (mockups/phone/index.html), which are the website's. */
export const C = {
  ink: '#14262d', paper: '#eef2f1', surface: '#ffffff', muted: '#5b6d74', line: '#d6dedc', edge: '#b8c5c2',
  now: '#0b7667', nowBg: '#dff1ec', nowInk: '#075b4f', ok: '#1c8552', okInk: '#14693f', short: '#8f5906', shortBg: '#fbefd2', over: '#bd3b26', overBg: '#fbe3dd', overInk: '#8c2817',
  onInk: '#b4c5c2', overOnInk: '#ff9f8c', linkOnInk: '#9fe0d2', field: '#20363e', fieldEdge: '#52686f',
} as const;
/**
 * Font files built into the app (app.json), named as Android knows them. The web version loads them (`WebRoot`), and names the
 * phone's own face after each, or a font that never came would leave the browser's serif (docs/SPEC.md 4.44).
 */
const face = (name: string) => (Platform.OS === 'web' ? `${name}, system-ui, sans-serif` : name);
export const F = { body: face('InstrumentSans_400Regular'), medium: face('InstrumentSans_500Medium'), bold: face('InstrumentSans_600SemiBold'), display: face('BricolageGrotesque_700Bold') };
