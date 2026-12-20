import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { ActivityIndicator, KeyboardAvoidingView, Pressable, ScrollView, StyleSheet, Text, TextInput, View, type TextInputProps } from 'react-native';
import { StatusBar } from 'expo-status-bar';
import * as Linking from 'expo-linking';
import * as WebBrowser from 'expo-web-browser';
import { errorText } from '../web/src/api/api';
import type { AuthConfig, Me } from '../web/src/api/types';
import { signInErrorText } from '../web/src/labels';
import { readReturn } from './src/handover';
import { readServerAddress } from './src/server';
import { SignedIn } from './src/SignedIn';
import { Mark } from './src/ui/Mark';
import { F } from './src/ui/theme';
import { apiFor, beforeAnyRequest, beginTrip, configOf, dropTrip, forgetCookies, saveServer, savedServer, signInWith, signOut, swap, takeTrip, whoIs } from './src/session';

/** Step 1 of docs/SPEC.md 4.41: connect, sign in either way, stay signed in. The budget's screens take the last one's place. */
type Screen =
  | { at: 'starting' }
  | { at: 'unreachable'; server: string }
  | { at: 'address' }
  | { at: 'signIn'; server: string; config: AuthConfig }
  | { at: 'waiting'; server: string; config: AuthConfig }
  | { at: 'in'; server: string; me: Me };

const NO_ANSWER = "Can't reach your server.";
const NOT_FINISHED = 'That sign-in did not finish. Start again.';
const SIGN_IN_FAILED = 'Single sign-on did not complete. Try again.';

export default function App() {
  const [screen, setScreen] = useState<Screen>({ at: 'starting' });
  const [busy, setBusy] = useState(false);
  const [wrong, setWrong] = useState('');
  const [address, setAddress] = useState('');
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  // Raised by a sign-out or an ended session: should the server still know the person, what they see starts afresh all the same.
  const [visit, setVisit] = useState(0);
  const server = 'server' in screen ? screen.server : '';
  const api = useMemo(() => apiFor(server), [server]);

  // Everything that can change the page takes a turn. An answer that comes after a later turn began is dropped, so a slow one
  // never puts an older page, or its refusal, over a newer. `working` sees a second press before the page is drawn again.
  const turn = useRef(0);
  const working = useRef(false);
  const step = useCallback((work: boolean, next?: Screen) => {
    const mine = ++turn.current;
    working.current = work;
    setBusy(work);
    setWrong('');
    if (next) setScreen(next);
    const still = () => mine === turn.current;
    const end = (last: Screen | null, why = '') => {
      if (!still()) return;
      working.current = false;
      setBusy(false);
      setWrong(why);
      if (last) setScreen(last);
    };
    return Object.assign(end, { still });
  }, []);

  /** Where an address stands: signed in, the sign-in page, or no answer. */
  const look = useCallback(async (at: string): Promise<Screen> => {
    try {
      const there = apiFor(at);
      const me = await whoIs(there);
      return me ? { at: 'in', server: at, me } : { at: 'signIn', server: at, config: await configOf(there) };
    } catch {
      return { at: 'unreachable', server: at };
    }
  }, []);

  /** The browser came back (docs/SPEC.md 4.41). An address the app started nothing for is ignored, and answers false. */
  const comeBack = useCallback(async (url: string | null): Promise<boolean> => {
    const back = url ? readReturn(url) : { kind: 'other' as const };
    if (back.kind === 'other') return false;
    const trip = await takeTrip();
    if (!trip) return false;
    const end = step(true);
    let why = NOT_FINISHED;
    try {
      const me = back.kind === 'code' ? await swap(apiFor(trip.server), back.code, trip.verifier) : null;
      if (me) { end({ at: 'in', server: trip.server, me }); return true; }
      if (back.kind === 'refused') why = signInErrorText(back.error) || SIGN_IN_FAILED;
    } catch (e) {
      why = errorText(e);
    }
    const now = await look(trip.server);
    end(now, now.at === 'signIn' ? why : '');
    return true;
  }, [look, step]);

  // Android may have closed the app while the browser was open. It then opens the app again and hands it the address before
  // this code listens; plugins/keepNewIntent.js keeps it for `getInitialURL`.
  useEffect(() => {
    void (async () => {
      await beforeAnyRequest();
      if (await comeBack(await Linking.getInitialURL())) return;
      if (turn.current !== 0) return; // the same address came as an event first, and its swap is under way
      const end = step(true);
      const at = await savedServer();
      end(at ? await look(at) : { at: 'address' });
    })();
  }, [comeBack, look, step]);

  useEffect(() => {
    const heard = Linking.addEventListener('url', ({ url }) => void comeBack(url));
    return () => heard.remove();
  }, [comeBack]);

  async function connect() {
    if (working.current) return;
    const to = readServerAddress(address, __DEV__);
    if (!to.ok) { step(false)(null, to.why); return; }
    const end = step(true);
    let config: AuthConfig;
    try {
      config = await configOf(apiFor(to.url));
    } catch {
      end(null, 'No Dosh server answered at that address.');
      return;
    }
    if (!end.still()) return;
    try {
      await saveServer(to.url);
      end({ at: 'signIn', server: to.url, config });
    } catch {
      end(null, 'This phone could not keep the address. Try again.');
    }
  }

  async function signIn() {
    if (working.current) return;
    const typed = password;
    setPassword('');
    const end = step(true);
    try {
      const me = await signInWith(api, username.trim(), typed);
      if (me) end({ at: 'in', server, me }); else end(null, NOT_FINISHED);
    } catch (e) {
      end(null, errorText(e));
    }
  }

  async function singleSignOn(config: AuthConfig) {
    if (working.current) return;
    const end = step(true);
    try {
      const start = await beginTrip(server);
      end({ at: 'waiting', server, config });
      // In the app's own task: coming back closes the tab. In a task of its own (Expo's default) a second trip would only bring
      // the first one's finished page back, whose link is spent.
      await WebBrowser.openBrowserAsync(start, { createTask: false });
    } catch {
      await dropTrip().catch(() => undefined);
      step(false)({ at: 'signIn', server, config }, 'This phone could not open a browser to sign in with.');
    }
  }

  async function leave() {
    if (working.current) return;
    const end = step(true);
    await signOut(api);
    const now = await look(server);
    setVisit((n) => n + 1);
    end(now);
  }

  /** The server no longer knows the session (it ended, or was ended elsewhere): the cookies go, and the sign-in page shows. */
  async function ended() {
    if (working.current) return;
    const end = step(true);
    await forgetCookies();
    const now = await look(server);
    setVisit((n) => n + 1);
    end(now);
  }

  if (screen.at === 'in') return <><StatusBar style="light" /><SignedIn key={`${screen.server} ${screen.me.id} ${visit}`} server={screen.server} me={screen.me} onSignOut={() => void leave()} onEnded={() => void ended()} /></>;

  const said = wrong ? <Text style={styles.wrong} accessibilityRole="alert">{wrong}</Text> : null;
  return (
    <View style={styles.page}>
      <StatusBar style="light" />
      <KeyboardAvoidingView behavior="padding" style={styles.fill}>
        <ScrollView contentContainerStyle={styles.form} keyboardShouldPersistTaps="handled">
          <Mark />
          {screen.at === 'starting' && <ActivityIndicator color={C.pale} size="large" accessibilityLabel="Connecting" />}
          {screen.at === 'unreachable' && <>
            <Title>{NO_ANSWER}</Title>
            <Press label="Try again" onPress={() => { const end = step(true, { at: 'starting' }); void look(screen.server).then((now) => end(now)); }} />
            <Press ghost label="Use another address" onPress={() => step(false, { at: 'address' })} />
          </>}
          {screen.at === 'address' && <>
            <Title>Connect to your Dosh</Title>
            <Box label="Server address" value={address} onChangeText={setAddress} inputMode="url" onSubmitEditing={() => void connect()} />
            {said}
            <Press label="Continue" busy={busy} onPress={() => void connect()} />
          </>}
          {screen.at === 'signIn' && <>
            <Title>Sign in</Title>
            <Pressable accessibilityRole="button" onPress={() => step(false, { at: 'address' })}><Text style={styles.link}>{server.replace(/^https:\/\//, '')}</Text></Pressable>
            {screen.config.passwordEnabled && <>
              <Box label="Username" value={username} onChangeText={setUsername} autoComplete="username" />
              <Box label="Password" value={password} onChangeText={setPassword} secureTextEntry autoComplete="current-password" onSubmitEditing={() => void signIn()} />
            </>}
            {said}
            {screen.config.passwordEnabled && <Press label="Sign in" busy={busy} onPress={() => void signIn()} />}
            {screen.config.oidcEnabled && (screen.config.appSignIn
              ? <Press ghost label={screen.config.oidcLabel} busy={busy} onPress={() => void singleSignOn(screen.config)} />
              : <Text style={styles.note}>Update your server to use single sign-on here.</Text>)}
          </>}
          {screen.at === 'waiting' && <>
            <Title>Sign-in isn't finished</Title>
            {said}
            <Press label="Try again" onPress={() => void singleSignOn(screen.config)} />
            <Press ghost label="Cancel" onPress={() => { void dropTrip(); step(false, { at: 'signIn', server, config: screen.config }); }} />
          </>}
        </ScrollView>
      </KeyboardAvoidingView>
    </View>
  );
}

const Title = ({ children }: { children: ReactNode }) => <Text style={styles.title} accessibilityRole="header">{children}</Text>;

function Box({ label, ...rest }: { label: string } & TextInputProps) {
  return (
    <View style={styles.box}>
      <Text style={styles.label}>{label}</Text>
      <TextInput style={styles.input} accessibilityLabel={label} autoCapitalize="none" autoCorrect={false} selectionColor={C.pale} {...rest} />
    </View>
  );
}

function Press({ label, onPress, busy = false, ghost = false }: { label: string; onPress: () => void; busy?: boolean; ghost?: boolean }) {
  return (
    <Pressable accessibilityRole="button" accessibilityState={{ busy, disabled: busy }} disabled={busy} onPress={onPress}
      style={({ pressed }) => [styles.press, ghost && styles.ghost, (pressed || busy) && styles.dim]}>
      <Text style={[styles.pressText, ghost && styles.ghostText]}>{label}</Text>
    </Pressable>
  );
}

const C = { ink: '#14262d', pale: '#dff1ec', field: '#20363e', edge: '#52686f', quiet: '#b4c5c2', link: '#9fe0d2', wrong: '#ff9f8c' };
const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: C.ink },
  fill: { flex: 1 },
  form: { flexGrow: 1, padding: 24, paddingTop: 88, gap: 14 },
  title: { color: '#fff', fontFamily: F.display, fontSize: 34, marginBottom: 6 },
  box: { gap: 6 },
  label: { color: C.quiet, fontFamily: F.body, fontSize: 16 },
  input: { minHeight: 54, borderWidth: 1, borderColor: C.edge, borderRadius: 12, backgroundColor: C.field, color: '#fff', paddingHorizontal: 14, fontFamily: F.body, fontSize: 17 },
  press: { minHeight: 54, borderRadius: 12, backgroundColor: C.pale, alignItems: 'center', justifyContent: 'center', paddingHorizontal: 16 },
  pressText: { color: C.ink, fontFamily: F.bold, fontSize: 17 },
  ghost: { backgroundColor: 'transparent', borderWidth: 1, borderColor: '#6a8087' },
  ghostText: { color: '#fff' },
  dim: { opacity: 0.6 },
  link: { color: C.link, fontFamily: F.bold, fontSize: 16, paddingVertical: 10 },
  note: { color: C.quiet, fontFamily: F.body, fontSize: 16 },
  wrong: { color: C.wrong, fontFamily: F.medium, fontSize: 16 },
});
