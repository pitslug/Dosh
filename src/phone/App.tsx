import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { ActivityIndicator, KeyboardAvoidingView, Platform, Pressable, ScrollView, StyleSheet, Text, TextInput, View, type StyleProp, type TextInputProps, type ViewStyle } from 'react-native';
import { StatusBar } from 'expo-status-bar';
import * as Linking from 'expo-linking';
import * as WebBrowser from 'expo-web-browser';
import { ApiError, errorText, isCodeRefused } from '../web/src/api/api';
import type { AuthConfig, Me } from '../web/src/api/types';
import { signInErrorText } from '../web/src/labels';
import { useBack } from './src/back';
import { openFullSite } from './src/fullSite';
import { readReturn } from './src/handover';
import { CANT_REACH } from './src/refused';
import { readServerAddress } from './src/server';
import { SignedIn } from './src/SignedIn';
import { CodeBox, useAskedFocus } from './src/ui/CodeBox';
import { Mark } from './src/ui/Mark';
import { Button, Icon } from './src/ui/parts';
import { C, F } from './src/ui/theme';
import { leaveToSignOn, takeRefusal } from './src/webSignOn';
import { apiFor, beforeAnyRequest, beginTrip, configOf, dropTrip, forgetCookies, saveServer, savedServer, signInAnswered, signInWith, signOut, signOutOnWeb, swap, takeTrip, whoIs, type Who } from './src/session';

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
  | Second
  | { at: 'waiting'; server: string; config: AuthConfig }
  | { at: 'in'; server: string; me: Me };

/**
 * The second step of a password sign-in (docs/SPEC.md 4.45). The name and the password live here and nowhere else, so whatever
 * leaves the page forgets them. `code` is what is typed, a backup code when `backup`; `refused`, that the last one sent was.
 */
type Second = { at: 'code'; server: string; config: AuthConfig; username: string; password: string; backup: boolean; code: string; refused: boolean };

const NOT_FINISHED = 'That sign-in did not finish. Start again.';
/** A sign-out that may not have worked: with no answer, or with the server's own words when it refused (docs/SPEC.md 4.44). */
const stillIn = (refused: string) => (refused ? `${refused} You may still be signed in.` : "Your server didn't answer. You may still be signed in.");
const web = Platform.OS === 'web';
/** Where a sign-in that was not refused ends; `nobody`, when the server says it signed nobody in. */
const after = <N,>(server: string, who: Who, nobody: N): Screen | N => (who === 'unknown' ? { at: 'unreachable', server } : who ? { at: 'in', server, me: who } : nobody);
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
  // Raised when a code box is to have the focus again: after a refusal, or a press with nothing to send.
  const [asked, setAsked] = useState(0);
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

  // A sign-in page, the code step included, shows only once the server has said, after the last sign-in sent, that nobody is
  // signed in (docs/SPEC.md 4.45). Until it has, the page is 'unreachable', whose Try again asks.

  /** Leaves for another page, unless something is on its way: a new turn drops the answer, never the session it may have started. */
  const go = (next: Screen) => { if (!working.current) step(false, next); };

  /** Where an address stands: signed in, the sign-in page, or no answer. `known` is its config, when that was just read. */
  const look = useCallback(async (at: string, known?: AuthConfig): Promise<Screen> => {
    await signInAnswered();
    try {
      const there = apiFor(at);
      const me = await whoIs(there);
      return me ? { at: 'in', server: at, me } : { at: 'signIn', server: at, config: known ?? await configOf(there) };
    } catch {
      return { at: 'unreachable', server: at };
    }
  }, []);

  // A refused single sign-on (docs/SPEC.md 4.41, 4.44), kept until a page can say it: with no answer, Try again comes first.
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
    await signInAnswered(); // its session would otherwise start behind the page this ends at
    const end = step(true);
    let why = NOT_FINISHED;
    try {
      const now = back.kind === 'code' ? after(trip.server, await swap(apiFor(trip.server), back.code, trip.verifier), null) : null;
      if (now) { end(now); return true; }
      if (back.kind === 'refused') why = signInErrorText(back.error) || SIGN_IN_FAILED;
    } catch (e) {
      why = errorText(e);
    }
    const now = await look(trip.server);
    if (!end.still()) return true;
    refusal.current = why;
    arrive(end, now);
    return true;
  }, [arrive, look, step]);

  // Android may have closed the app while the browser was open. It then opens the app again and hands it the address before
  // this code listens; plugins/keepNewIntent.js keeps it for `getInitialURL`.
  useEffect(() => {
    if (web) {
      const end = step(true);
      refusal.current = takeRefusal();
      void look(window.location.origin).then((now) => arrive(end, now));
      // Brought back as it was (Back from the full site or the provider): somebody may have signed in or out there meanwhile.
      const shown = (e: PageTransitionEvent) => {
        if (!e.persisted) return;
        const again = step(true, { at: 'starting' });
        void look(window.location.origin).then((now) => arrive(again, now));
      };
      window.addEventListener('pageshow', shown);
      return () => window.removeEventListener('pageshow', shown);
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
    refusal.current = ''; // it was about the address before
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
    } catch {
      end(null, 'This phone could not keep the address. Try again.');
      return;
    }
    end(await look(to.url, config)); // someone may be signed in there already
  }

  async function signIn(config: AuthConfig) {
    if (working.current) return;
    const typed = password;
    setPassword('');
    setSent((n) => n + 1);
    const end = step(true);
    try {
      const who = await signInWith(api, username.trim(), typed);
      end(after(server, who, null), who ? '' : NOT_FINISHED);
    } catch (e) {
      if (e instanceof ApiError && e.code === 'second_factor_needed') end({ at: 'code', server, config, username: username.trim(), password: typed, backup: false, code: '', refused: false });
      else end(null, errorText(e));
    }
  }

  /** Sends the code with what the first step was answered for. */
  async function sendCode(second: Second) {
    if (working.current) return;
    if (!second.code.trim()) { step(false)(null, 'Enter the code.'); setAsked((n) => n + 1); return; }
    const end = step(true);
    const first: Screen = { at: 'signIn', server: second.server, config: second.config };
    try {
      const who = await signInWith(api, second.username, second.password, second.code);
      // Nobody is signed in after a lost answer: the code may be spent all the same, so it starts again.
      end(after(second.server, who, first), who ? '' : NOT_FINISHED);
    } catch (e) {
      // Wrong, too many, or a server that has lost its keys: a backup code still signs in, so the step stays.
      if (isCodeRefused(e)) end({ ...second, code: '', refused: true }, errorText(e));
      else end(first, errorText(e));
      if (end.still()) setAsked((n) => n + 1);
    }
  }

  /** The app's code sends itself with its sixth digit, from here and nowhere else, so once for each code typed. */
  function typeCode(second: Second, code: string) {
    if (working.current) return; // the box keeps the focus while a code is on its way, and takes nothing
    const now = { ...second, code, refused: false };
    setScreen(now);
    if (!second.backup && code.length === 6) void sendCode(now);
  }

  const leaveCode = () => { if (screen.at !== 'code' || working.current) return; setUsername(''); go({ at: 'signIn', server, config: screen.config }); };
  useBack(leaveCode, screen.at === 'code');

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
      if (!end.still()) return; // a browser came back all the same, and its code is being swapped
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

  const said = wrong ? <Text nativeID={SAID} style={styles.wrong} accessibilityRole="alert" accessibilityLiveRegion={screen.at === 'code' ? 'assertive' : undefined}>{wrong}</Text> : null;
  return (
    <View style={styles.page}>
      <StatusBar style="light" />
      <KeyboardAvoidingView behavior="padding" style={styles.fill}>
        <ScrollView contentContainerStyle={styles.form} keyboardShouldPersistTaps="handled">
          <Mark />
          {screen.at === 'starting' && <ActivityIndicator color={C.nowBg} size="large" accessibilityLabel="Connecting" />}
          {screen.at === 'unreachable' && <>
            <Title>{CANT_REACH}</Title>
            <Button dark label="Try again" busy={busy} onPress={() => { if (working.current) return; const end = step(true, { at: 'starting' }); void look(screen.server).then((now) => arrive(end, now)); }} />
            {!web && <Button dark ghost label="Use another address" busy={busy} onPress={() => go({ at: 'address' })} />}
          </>}
          {screen.at === 'stillIn' && <>
            <Title>{stillIn(screen.refused)}</Title>
            <Button dark label="Try again" onPress={() => void leave(() => undefined)} />
            {screen.me && <Button dark ghost label="Back to the budget" onPress={() => { if (screen.me) go({ at: 'in', server, me: screen.me }); }} />}
          </>}
          {screen.at === 'address' && <>
            <Title>Connect to your Dosh</Title>
            <Box label="Server address" value={address} onChangeText={setAddress} inputMode="url" onSubmitEditing={() => void connect()} />
            {said}
            <Button dark label="Continue" busy={busy} onPress={() => void connect()} />
          </>}
          {screen.at === 'signIn' && <>
            <Title>Sign in</Title>
            {!web && <Link label={server.replace(/^https:\/\//, '')} off={busy} onPress={() => go({ at: 'address' })} style={null} />}
            {screen.config.passwordEnabled && <>
              <Box label="Username" value={username} onChangeText={setUsername} autoComplete="username" />
              <Box label="Password" value={password} onChangeText={setPassword} secret sent={sent} autoComplete="current-password" onSubmitEditing={() => void signIn(screen.config)} />
            </>}
            {said}
            {screen.config.passwordEnabled && <Button dark label="Sign in" busy={busy} onPress={() => void signIn(screen.config)} />}
            {screen.config.oidcEnabled && (web || screen.config.appSignIn
              ? <Button dark ghost label={screen.config.oidcLabel} busy={busy} onPress={() => void singleSignOn(screen.config)} />
              : <Text style={styles.note}>Update your server to use single sign-on here.</Text>)}
            {web && <Link label="Full site" off={busy} onPress={() => { if (!working.current) openFullSite(); }} style={styles.full} />}
          </>}
          {screen.at === 'code' && <>
            <Title>Sign in</Title>
            <SecondStep key={screen.backup ? 'backup' : 'app'} second={screen} said={wrong} asked={asked} onType={(code) => typeCode(screen, code)} onSend={() => void sendCode(screen)} />
            {said}
            <Button dark label="Sign in" busy={busy} onPress={() => void sendCode(screen)} />
            <Link label={screen.backup ? 'Use your authenticator app' : 'Use a backup code'} off={busy} onPress={() => go({ ...screen, backup: !screen.backup, code: '', refused: false })} />
            <Link label="Back" off={busy} onPress={leaveCode} />
          </>}
          {screen.at === 'waiting' && <>
            <Title>Sign-in isn't finished</Title>
            {said}
            <Button dark label="Try again" busy={busy} onPress={() => void singleSignOn(screen.config)} />
            <Button dark ghost label="Cancel" busy={busy} onPress={() => { if (working.current) return; void dropTrip(); go( { at: 'signIn', server, config: screen.config }); }} />
          </>}
        </ScrollView>
      </KeyboardAvoidingView>
    </View>
  );
}

const Title = ({ children }: { children: ReactNode }) => <Text style={styles.title} accessibilityRole="header">{children}</Text>;

const Link = ({ label, onPress, off = false, style = styles.press }: { label: string; onPress: () => void; off?: boolean; style?: StyleProp<ViewStyle> }) => (
  <Pressable accessibilityRole="button" disabled={off} onPress={onPress} style={[style, off && { opacity: 0.6 }]}><Text style={styles.link}>{label}</Text></Pressable>);

/** Names the refusal's words, so that the browser reads them with the code box they are about. */
const SAID = 'said';
/**
 * On Android a keyboard may still suggest words, and learn them, with `autoCorrect` off. This is the type it does neither for,
 * with the text still seen. `secureTextEntry` is left out, not false: false takes off the same bits of Android's input type.
 */
const NOT_WORDS: TextInputProps = web ? {} : { keyboardType: 'visible-password', secureTextEntry: undefined };
/**
 * The one box of the second step: the app's six digits, or a backup code, which has letters, in a plain box. It has the focus as
 * it opens and again when `asked` rises, and says what is wrong with it: on the web by the words' own place, and on Android,
 * which has no such mark, as its hint.
 */
function SecondStep({ second, said, asked, onType, onSend }: { second: Second; said: string; asked: number; onType: (code: string) => void; onSend: () => void }) {
  const label = second.backup ? 'Backup code' : 'Code from your authenticator app';
  const judged = (web ? { 'aria-invalid': second.refused || undefined, 'aria-describedby': said ? SAID : undefined } : { accessibilityHint: said || undefined }) as object;
  // `blurOnSubmit`: Enter leaves the focus where it is, for the next code.
  const box: TextInputProps = { ...judged, autoFocus: true, blurOnSubmit: false, onSubmitEditing: onSend };
  return second.backup
    ? <Box {...box} label={label} value={second.code} onChangeText={onType} wrong={second.refused} asked={asked} autoComplete="off" spellCheck={false} maxLength={24} {...NOT_WORDS} />
    : <Labelled label={label}><CodeBox {...box} accessibilityLabel={label} value={second.code} onChange={onType} wrong={second.refused} asked={asked} /></Labelled>;
}

/**
 * On the web a press would take the focus from the box first: the eye's press leaves it where it is (Android moves none). React
 * Native for Web drops `accessibilityState`, so there the eye says it is pressed as the website's does, with `aria-pressed`.
 */
const KEEP_FOCUS = (web ? { onMouseDown: (e: { preventDefault: () => void }) => e.preventDefault() } : {}) as object;

/**
 * A box to type in. `secret`: a password, with an eye at its right edge that shows it while pressed (docs/SPEC.md 4.44). It
 * starts hidden whenever it is drawn afresh, hides again when `sent` changes, and the eye takes no focus from the box. `wrong`:
 * what was last sent in it was refused. It has the focus again whenever `asked` rises.
 */
function Box({ label, secret = false, sent = 0, wrong = false, asked = 0, ...rest }: { label: string; secret?: boolean; sent?: number; wrong?: boolean; asked?: number } & TextInputProps) {
  const [shownAt, setShownAt] = useState<number | null>(null);
  const shown = shownAt === sent;
  const box = useAskedFocus(asked);
  return (
    <Labelled label={label}>
      <View>
        <TextInput ref={box} style={[styles.input, secret && styles.secret, wrong && styles.refused]} accessibilityLabel={label} autoCapitalize="none" autoCorrect={false} selectionColor={C.nowBg} secureTextEntry={secret && !shown} {...rest} />
        {secret && (
          <Pressable accessibilityRole="button" accessibilityLabel={shown ? 'Hide password' : 'Show password'} accessibilityState={{ checked: shown }} {...KEEP_FOCUS} {...(web ? { 'aria-pressed': shown } : {}) as object}
            onPress={() => setShownAt(shown ? null : sent)} style={({ pressed }) => [styles.eye, pressed && { opacity: 0.6 }]}>
            <Icon name={shown ? 'eyeOff' : 'eye'} size={22} color={C.onInk} />
          </Pressable>
        )}
      </View>
    </Labelled>
  );
}
const Labelled = ({ label, children }: { label: string; children: ReactNode }) => <View style={styles.box}><Text style={styles.label}>{label}</Text>{children}</View>;

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: C.ink },
  fill: { flex: 1 },
  form: { flexGrow: 1, padding: 24, paddingTop: 88, gap: 14 },
  title: { color: '#fff', fontFamily: F.display, fontSize: 34, marginBottom: 6 },
  box: { gap: 6 },
  label: { color: C.onInk, fontFamily: F.body, fontSize: 16 },
  input: { minHeight: 54, borderWidth: 1, borderColor: C.fieldEdge, borderRadius: 12, backgroundColor: C.field, color: '#fff', paddingHorizontal: 14, fontFamily: F.body, fontSize: 17 },
  // On the web the browser's own ring would cover the red edge while the box has the focus.
  refused: { borderWidth: 2, borderColor: C.overOnInk, ...(web ? { outlineStyle: 'none' } : {}) as object },
  press: { alignSelf: 'flex-start', minHeight: 44, justifyContent: 'center' },
  link: { color: C.linkOnInk, fontFamily: F.bold, fontSize: 16, paddingVertical: 10 },
  secret: { paddingRight: 56 },
  eye: { position: 'absolute', right: 4, top: 0, bottom: 0, width: 48, alignItems: 'center', justifyContent: 'center' },
  full: { alignSelf: 'center' },
  note: { color: C.onInk, fontFamily: F.body, fontSize: 16 },
  wrong: { color: C.overOnInk, fontFamily: F.medium, fontSize: 16 },
});
