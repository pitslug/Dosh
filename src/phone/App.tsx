import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { ActivityIndicator, KeyboardAvoidingView, Platform, Pressable, ScrollView, StyleSheet, Text, TextInput, View, type TextInputProps } from 'react-native';
import { StatusBar } from 'expo-status-bar';
import * as Linking from 'expo-linking';
import * as WebBrowser from 'expo-web-browser';
import { errorText } from '../web/src/api/api';
import type { AuthConfig, Me } from '../web/src/api/types';
import { signInErrorText } from '../web/src/labels';
import { openFullSite } from './src/fullSite';
import { readReturn } from './src/handover';
import { CANT_REACH } from './src/refused';
import { readServerAddress } from './src/server';
import { SignedIn } from './src/SignedIn';
import { Mark } from './src/ui/Mark';
import { Button, Icon } from './src/ui/parts';
import { C, F } from './src/ui/theme';
import { leaveToSignOn, takeRefusal } from './src/webSignOn';
import { apiFor, beforeAnyRequest, beginTrip, configOf, dropTrip, forgetCookies, saveServer, savedServer, signInWith, signOut, signOutOnWeb, swap, takeTrip, whoIs } from './src/session';

/**
 * Step 1 of docs/SPEC.md 4.41: connect, sign in either way, stay signed in. The budget's screens take the last one's place. On
 * the web (4.44) there is no address page, the server being the page's own origin, and single sign-on is the website's own trip.
 */
type Screen =
  | { at: 'starting' }
  | { at: 'unreachable'; server: string }
  | { at: 'stillIn'; server: string; refused: string; me: Me | null }
  | { at: 'address' }
  | { at: 'signIn'; server: string; config: AuthConfig }
  | { at: 'waiting'; server: string; config: AuthConfig }
  | { at: 'in'; server: string; me: Me };

const NOT_FINISHED = 'That sign-in did not finish. Start again.';
/** A sign-out that may not have worked: with no answer, or with the server's own words when it refused (docs/SPEC.md 4.44). */
const stillIn = (refused: string) => (refused ? `${refused} You may still be signed in.` : "Your server didn't answer. You may still be signed in.");
const web = Platform.OS === 'web';
const SIGN_IN_FAILED = 'Single sign-on did not complete. Try again.';

export default function App() {
  const [screen, setScreen] = useState<Screen>({ at: 'starting' });
  const [busy, setBusy] = useState(false);
  const [wrong, setWrong] = useState('');
  const [address, setAddress] = useState('');
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  // Raised by each sign-in sent: the password's eye goes back to hidden, and the box keeps the focus (docs/SPEC.md 4.44).
  const [sent, setSent] = useState(0);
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

  // The web version's refused single sign-on (docs/SPEC.md 4.44), kept until a page can say it: with no answer, Try again comes first.
  const refusal = useRef('');
  /** Ends a turn at where the server stands, saying the refusal on the sign-in page and dropping it once signed in. */
  const arrive = useCallback((end: (last: Screen, why?: string) => void, now: Screen) => {
    end(now, now.at === 'signIn' ? refusal.current : '');
    if (now.at !== 'unreachable') refusal.current = '';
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
    if (web) {
      const end = step(true);
      refusal.current = takeRefusal();
      void look(window.location.origin).then((now) => arrive(end, now));
      return;
    }
    void (async () => {
      await beforeAnyRequest();
      if (await comeBack(await Linking.getInitialURL())) return;
      if (turn.current !== 0) return; // the same address came as an event first, and its swap is under way
      const end = step(true);
      const at = await savedServer();
      end(at ? await look(at) : { at: 'address' });
    })();
  }, [arrive, comeBack, look, step]);

  useEffect(() => {
    if (web) return; // the server sends the browser back to the page itself, which opens afresh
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
    setSent((n) => n + 1);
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
    if (web) { leaveToSignOn(); return; } // nothing is marked busy: the browser may bring this page back as it was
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

  /** `going` is told only once signing out goes ahead: a press turned away leaves what the page was sending alone. */
  async function leave(going: () => void) {
    if (working.current) return;
    going();
    const end = step(true);
    if (web) {
      // Only the server's answer clears the browser's cookie (docs/SPEC.md 4.44): with none, who is signed in decides.
      const out = await signOutOnWeb(api);
      const now: Screen = out.at === 'out' ? await look(server) : { at: 'stillIn', server, refused: out.refused, me: out.me };
      setVisit((n) => n + 1);
      end(now);
      return;
    }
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

  if (screen.at === 'in') return <><StatusBar style="light" /><SignedIn key={`${screen.server} ${screen.me.id} ${visit}`} server={screen.server} me={screen.me} onSignOut={(going) => void leave(going)} onEnded={() => void ended()} /></>;

  const said = wrong ? <Text style={styles.wrong} accessibilityRole="alert">{wrong}</Text> : null;
  return (
    <View style={styles.page}>
      <StatusBar style="light" />
      <KeyboardAvoidingView behavior="padding" style={styles.fill}>
        <ScrollView contentContainerStyle={styles.form} keyboardShouldPersistTaps="handled">
          <Mark />
          {screen.at === 'starting' && <ActivityIndicator color={C.nowBg} size="large" accessibilityLabel="Connecting" />}
          {screen.at === 'unreachable' && <>
            <Title>{CANT_REACH}</Title>
            <Button dark label="Try again" onPress={() => { const end = step(true, { at: 'starting' }); void look(screen.server).then((now) => arrive(end, now)); }} />
            {!web && <Button dark ghost label="Use another address" onPress={() => step(false, { at: 'address' })} />}
          </>}
          {screen.at === 'stillIn' && <>
            <Title>{stillIn(screen.refused)}</Title>
            <Button dark label="Try again" onPress={() => void leave(() => undefined)} />
            {screen.me && <Button dark ghost label="Back to the budget" onPress={() => { if (screen.me && !working.current) step(false, { at: 'in', server, me: screen.me }); }} />}
          </>}
          {screen.at === 'address' && <>
            <Title>Connect to your Dosh</Title>
            <Box label="Server address" value={address} onChangeText={setAddress} inputMode="url" onSubmitEditing={() => void connect()} />
            {said}
            <Button dark label="Continue" busy={busy} onPress={() => void connect()} />
          </>}
          {screen.at === 'signIn' && <>
            <Title>Sign in</Title>
            {!web && <Pressable accessibilityRole="button" onPress={() => step(false, { at: 'address' })}><Text style={styles.link}>{server.replace(/^https:\/\//, '')}</Text></Pressable>}
            {screen.config.passwordEnabled && <>
              <Box label="Username" value={username} onChangeText={setUsername} autoComplete="username" />
              <Box label="Password" value={password} onChangeText={setPassword} secret sent={sent} autoComplete="current-password" onSubmitEditing={() => void signIn()} />
            </>}
            {said}
            {screen.config.passwordEnabled && <Button dark label="Sign in" busy={busy} onPress={() => void signIn()} />}
            {screen.config.oidcEnabled && (web || screen.config.appSignIn
              ? <Button dark ghost label={screen.config.oidcLabel} busy={busy} onPress={() => void singleSignOn(screen.config)} />
              : <Text style={styles.note}>Update your server to use single sign-on here.</Text>)}
            {web && <Pressable accessibilityRole="button" onPress={openFullSite} style={styles.full}><Text style={styles.link}>Full site</Text></Pressable>}
          </>}
          {screen.at === 'waiting' && <>
            <Title>Sign-in isn't finished</Title>
            {said}
            <Button dark label="Try again" onPress={() => void singleSignOn(screen.config)} />
            <Button dark ghost label="Cancel" onPress={() => { void dropTrip(); step(false, { at: 'signIn', server, config: screen.config }); }} />
          </>}
        </ScrollView>
      </KeyboardAvoidingView>
    </View>
  );
}

const Title = ({ children }: { children: ReactNode }) => <Text style={styles.title} accessibilityRole="header">{children}</Text>;

/**
 * On the web a press would take the focus from the box first: the eye's press leaves it where it is (Android moves none). React
 * Native for Web drops `accessibilityState`, so there the eye says it is pressed as the website's does, with `aria-pressed`.
 */
const KEEP_FOCUS = (web ? { onMouseDown: (e: { preventDefault: () => void }) => e.preventDefault() } : {}) as object;

/**
 * A box to type in. `secret`: a password, with an eye at its right edge that shows it while pressed (docs/SPEC.md 4.44). It
 * starts hidden whenever it is drawn afresh, hides again when `sent` changes, and the eye takes no focus from the box.
 */
function Box({ label, secret = false, sent = 0, ...rest }: { label: string; secret?: boolean; sent?: number } & TextInputProps) {
  const [shownAt, setShownAt] = useState<number | null>(null);
  const shown = shownAt === sent;
  return (
    <View style={styles.box}>
      <Text style={styles.label}>{label}</Text>
      <View>
        <TextInput style={[styles.input, secret && styles.secret]} accessibilityLabel={label} autoCapitalize="none" autoCorrect={false} selectionColor={C.nowBg} secureTextEntry={secret && !shown} {...rest} />
        {secret && (
          <Pressable accessibilityRole="button" accessibilityLabel={shown ? 'Hide password' : 'Show password'} accessibilityState={{ checked: shown }} {...KEEP_FOCUS} {...(web ? { 'aria-pressed': shown } : {}) as object}
            onPress={() => setShownAt(shown ? null : sent)} style={({ pressed }) => [styles.eye, pressed && { opacity: 0.6 }]}>
            <Icon name={shown ? 'eyeOff' : 'eye'} size={22} color={C.onInk} />
          </Pressable>
        )}
      </View>
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: C.ink },
  fill: { flex: 1 },
  form: { flexGrow: 1, padding: 24, paddingTop: 88, gap: 14 },
  title: { color: '#fff', fontFamily: F.display, fontSize: 34, marginBottom: 6 },
  box: { gap: 6 },
  label: { color: C.onInk, fontFamily: F.body, fontSize: 16 },
  input: { minHeight: 54, borderWidth: 1, borderColor: C.fieldEdge, borderRadius: 12, backgroundColor: C.field, color: '#fff', paddingHorizontal: 14, fontFamily: F.body, fontSize: 17 },
  link: { color: C.linkOnInk, fontFamily: F.bold, fontSize: 16, paddingVertical: 10 },
  secret: { paddingRight: 56 },
  eye: { position: 'absolute', right: 4, top: 0, bottom: 0, width: 48, alignItems: 'center', justifyContent: 'center' },
  full: { alignSelf: 'center' },
  note: { color: C.onInk, fontFamily: F.body, fontSize: 16 },
  wrong: { color: C.overOnInk, fontFamily: F.medium, fontSize: 16 },
});
