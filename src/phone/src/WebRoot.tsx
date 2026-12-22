import { useEffect, useState } from 'react';
import { useFonts } from 'expo-font';
import { BricolageGrotesque_700Bold } from '@expo-google-fonts/bricolage-grotesque/700Bold';
import { InstrumentSans_400Regular } from '@expo-google-fonts/instrument-sans/400Regular';
import { InstrumentSans_500Medium } from '@expo-google-fonts/instrument-sans/500Medium';
import { InstrumentSans_600SemiBold } from '@expo-google-fonts/instrument-sans/600SemiBold';
import App from '../App';
import { startBack } from './back';
import { namePage } from './pageName';
import { apiFor, configOf } from './session';

/**
 * The web version's page (docs/SPEC.md 4.44). Before anything is drawn it loads the app's fonts, which Android has built in (named
 * as `F` names them), and names the page from the server. A name that cannot be read leaves the title empty, and the app says
 * what is wrong; a font that cannot be loaded leaves the browser's own.
 */
export function WebRoot() {
  const [fonts, failed] = useFonts({ InstrumentSans_400Regular, InstrumentSans_500Medium, InstrumentSans_600SemiBold, BricolageGrotesque_700Bold });
  const [named, setNamed] = useState(false);
  useEffect(() => {
    startBack();
    let gone = false;
    void configOf(apiFor(window.location.origin))
      .then((config) => { if (!gone && typeof config.appName === 'string') namePage(config.appName); })
      .catch(() => undefined)
      .finally(() => { if (!gone) setNamed(true); });
    return () => { gone = true; };
  }, []);
  if (!named || !(fonts || failed)) return null;
  return <App />;
}
