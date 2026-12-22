import { useEffect, useState } from 'react';
import { useFonts } from 'expo-font';
import { BricolageGrotesque_700Bold } from '@expo-google-fonts/bricolage-grotesque/700Bold';
import { InstrumentSans_400Regular } from '@expo-google-fonts/instrument-sans/400Regular';
import { InstrumentSans_500Medium } from '@expo-google-fonts/instrument-sans/500Medium';
import { InstrumentSans_600SemiBold } from '@expo-google-fonts/instrument-sans/600SemiBold';
import App from '../App';
import { startBack } from './back';
import { apiFor, configOf } from './session';

/** How long the page waits for the server's name before it draws without one. */
export const NAME_WAIT_MS = 3_000;

/**
 * The web version's page (docs/SPEC.md 4.44). Before anything is drawn it loads the app's fonts, which Android has built in (named
 * as `F` names them), and names the page from the server, waiting for the name at most `NAME_WAIT_MS`: a slow answer names the
 * page when it comes, and one that never comes leaves the title empty while the app says what is wrong. A font that cannot be
 * loaded leaves the browser's own.
 */
export function WebRoot() {
  const [fonts, failed] = useFonts({ InstrumentSans_400Regular, InstrumentSans_500Medium, InstrumentSans_600SemiBold, BricolageGrotesque_700Bold });
  const [named, setNamed] = useState(false);
  useEffect(() => {
    startBack();
    let gone = false;
    const waited = setTimeout(() => { if (!gone) setNamed(true); }, NAME_WAIT_MS);
    // configOf names the page, whenever the answer comes
    void configOf(apiFor(window.location.origin))
      .catch(() => undefined)
      .finally(() => { clearTimeout(waited); if (!gone) setNamed(true); });
    return () => { gone = true; clearTimeout(waited); };
  }, []);
  if (!named || !(fonts || failed)) return null;
  return <App />;
}
