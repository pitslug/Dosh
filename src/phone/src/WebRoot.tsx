import { useEffect, useState } from 'react';
import { useFonts } from 'expo-font';
import { BricolageGrotesque_700Bold } from '@expo-google-fonts/bricolage-grotesque/700Bold';
import { InstrumentSans_400Regular } from '@expo-google-fonts/instrument-sans/400Regular';
import { InstrumentSans_500Medium } from '@expo-google-fonts/instrument-sans/500Medium';
import { InstrumentSans_600SemiBold } from '@expo-google-fonts/instrument-sans/600SemiBold';
import App from '../App';
import { startBack } from './back';
import { apiFor, configOf } from './session';

/** How long the page waits for the app's fonts and the server's name before it draws without them. */
export const FIRST_WAIT_MS = 3_000;

/**
 * The web version's page (docs/SPEC.md 4.44). Before anything is drawn it loads the app's fonts, which Android has built in (named
 * as `F` names them), and names the page from the server, waiting for both at most `FIRST_WAIT_MS`: a slow font or name takes
 * its place when it comes. A name that never comes leaves the title empty while the app says what is wrong, and a font that
 * never comes leaves the phone's own face.
 */
export function WebRoot() {
  const [fonts, failed] = useFonts({ InstrumentSans_400Regular, InstrumentSans_500Medium, InstrumentSans_600SemiBold, BricolageGrotesque_700Bold });
  const [named, setNamed] = useState(false);
  const [waited, setWaited] = useState(false);
  useEffect(() => {
    startBack();
    let gone = false;
    const timer = setTimeout(() => setWaited(true), FIRST_WAIT_MS);
    // configOf names the page, whenever the answer comes
    void configOf(apiFor(window.location.origin))
      .catch(() => undefined)
      .finally(() => { if (!gone) setNamed(true); });
    return () => { gone = true; clearTimeout(timer); };
  }, []);
  if (!waited && !(named && (fonts || failed))) return null;
  return <App />;
}
