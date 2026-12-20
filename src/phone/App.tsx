import { useCallback, useEffect, useMemo, useState, type ReactNode } from 'react';
import { ActivityIndicator, KeyboardAvoidingView, Pressable, ScrollView, StyleSheet, Text, TextInput, View, type TextInputProps } from 'react-native';
import { StatusBar } from 'expo-status-bar';
import * as Linking from 'expo-linking';
import * as WebBrowser from 'expo-web-browser';
import { errorText } from '../web/src/api/api';
import type { AuthConfig, Me } from '../web/src/api/types';
import { signInErrorText } from '../web/src/labels';
import { readReturn } from './src/handover';
import { readServerAddress } from './src/server';
import { apiFor, beginTrip, dropTrip, forgetCookies, saveServer, savedServer, swap, takeTrip, whoIs } from './src/session';

/** Step 1 of docs/SPEC.md 4.41: connect, sign in either way, stay signed in. The budget's screens take the last one's place. */
type Screen =
  | { at: 'starting' }
  | { at: 'unreachable'; server: string }
  | { at: 'address' }
  | { at: 'signIn'; server: string; config: AuthConfig }
  | { at: 'waiting'; server: string; config: AuthConfig }
  | { at: 'in'; server: string; me: Me };

const NO_ANSWER = "Can't reach your server.";

export default function App() {
  const [screen, setScreen] = useState<Screen>({ at: 'starting' });
  const [busy, setBusy] = useState(false);
  const [wrong, setWrong] = useState('');
  const [address, setAddress] = useState('');
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const server = 'server' in screen ? screen.server : '';
  const api = useMemo(() => apiFor(server, () => undefined), [server]);

  const open = useCallback(async (at: string) => {
    const there = apiFor(at, () => undefined);
    try {
      const me = await whoIs(there);
      setScreen(me ? { at: 'in', server: at, me } : { at: 'signIn', server: at, config: await there.getAuthConfig() });
    } catch {
      setScreen({ at: 'unreachable', server: at });
    }
  }, []);

  useEffect(() => {
    void savedServer().then((at) => (at ? open(at) : setScreen({ at: 'address' })));
  }, [open]);

  /** The browser came back (docs/SPEC.md 4.41). An address the app started nothing for is ignored. */
  const comeBack = useCallback(async (url: string) => {
    const back = readReturn(url);
    if (back.kind === 'other') return;
    const trip = await takeTrip();
    if (!trip) return;
    const there = apiFor(trip.server, () => undefined);
    setBusy(true);
    setWrong('');
    try {
      if (back.kind === 'refused') throw new Error(signInErrorText(back.error) || 'Single sign-on did not complete. Try again.');
      const me = await swap(there, back.code, trip.verifier);
      if (!me) throw new Error('That sign-in did not finish. Start again.');
      setScreen({ at: 'in', server: trip.server, me });
    } catch (e) {
      setWrong(errorText(e));
      await open(trip.server);
    } finally {
      setBusy(false);
    }
  }, [open]);

  useEffect(() => {
    void Linking.getInitialURL().then((url) => { if (url) void comeBack(url); });
    const heard = Linking.addEventListener('url', ({ url }) => void comeBack(url));
    return () => heard.remove();
  }, [comeBack]);

  async function connect() {
    const read = readServerAddress(address, __DEV__);
    if (!read.ok) { setWrong(read.why); return; }
    setBusy(true);
    setWrong('');
    try {
      const config = await apiFor(read.url, () => undefined).getAuthConfig();
      await saveServer(read.url);
      setScreen({ at: 'signIn', server: read.url, config });
    } catch {
      setWrong('No Dosh server answered at that address.');
    } finally {
      setBusy(false);
    }
  }

  async function signIn() {
    const typed = password;
    setPassword('');
    setBusy(true);
    setWrong('');
    try {
      await api.login({ username: username.trim(), password: typed });
      const me = await whoIs(api);
      if (me) setScreen({ at: 'in', server, me });
      else setWrong('That sign-in did not finish. Start again.');
    } catch (e) {
      setWrong(errorText(e));
    } finally {
      setBusy(false);
    }
  }

  async function singleSignOn(config: AuthConfig) {
    setWrong('');
    setScreen({ at: 'waiting', server, config });
    await WebBrowser.openBrowserAsync(await beginTrip(server), { showInRecents: true });
  }

  async function signOut() {
    setBusy(true);
    try { await api.logout(); } catch { /* signed out here whatever the server says */ }
    await forgetCookies();
    setBusy(false);
    await open(server);
  }

  const said = wrong ? <Text style={styles.wrong} accessibilityRole="alert">{wrong}</Text> : null;
  return (
    <View style={styles.page}>
      <StatusBar style="light" />
      <KeyboardAvoidingView behavior="padding" style={styles.fill}>
        <ScrollView contentContainerStyle={styles.form} keyboardShouldPersistTaps="handled">
          {screen.at === 'starting' && <ActivityIndicator color={C.pale} size="large" accessibilityLabel="Connecting" />}
          {screen.at === 'unreachable' && <>
            <Title>{NO_ANSWER}</Title>
            <Press label="Try again" onPress={() => { setScreen({ at: 'starting' }); void open(screen.server); }} />
            <Press ghost label="Use another address" onPress={() => setScreen({ at: 'address' })} />
          </>}
          {screen.at === 'address' && <>
            <Title>Connect to your Dosh</Title>
            <Box label="Server address" value={address} onChangeText={setAddress} inputMode="url" onSubmitEditing={() => void connect()} />
            {said}
            <Press label="Continue" busy={busy} onPress={() => void connect()} />
          </>}
          {screen.at === 'signIn' && <>
            <Title>Sign in</Title>
            <Pressable accessibilityRole="button" onPress={() => { setWrong(''); setScreen({ at: 'address' }); }}><Text style={styles.link}>{server.replace(/^https:\/\//, '')}</Text></Pressable>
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
            <Title>Finish signing in in your browser</Title>
            {said}
            <Press label="Try again" onPress={() => void singleSignOn(screen.config)} />
            <Press ghost label="Cancel" onPress={() => { void dropTrip(); setScreen({ at: 'signIn', server, config: screen.config }); }} />
          </>}
          {screen.at === 'in' && <>
            <Title>{`Signed in as ${screen.me.displayName}`}</Title>
            <Press ghost label="Sign out" busy={busy} onPress={() => void signOut()} />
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
  form: { flexGrow: 1, padding: 24, paddingTop: 112, gap: 14 },
  title: { color: '#fff', fontSize: 34, fontWeight: '700', marginBottom: 6 },
  box: { gap: 6 },
  label: { color: C.quiet, fontSize: 16 },
  input: { minHeight: 54, borderWidth: 1, borderColor: C.edge, borderRadius: 12, backgroundColor: C.field, color: '#fff', paddingHorizontal: 14, fontSize: 17 },
  press: { minHeight: 54, borderRadius: 12, backgroundColor: C.pale, alignItems: 'center', justifyContent: 'center', paddingHorizontal: 16 },
  pressText: { color: C.ink, fontSize: 17, fontWeight: '600' },
  ghost: { backgroundColor: 'transparent', borderWidth: 1, borderColor: '#6a8087' },
  ghostText: { color: '#fff' },
  dim: { opacity: 0.6 },
  link: { color: C.link, fontSize: 16, fontWeight: '600', paddingVertical: 10 },
  note: { color: C.quiet, fontSize: 16 },
  wrong: { color: C.wrong, fontSize: 16 },
});
