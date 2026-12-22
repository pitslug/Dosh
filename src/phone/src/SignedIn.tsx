import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Linking, Platform, Pressable, ScrollView, StyleSheet, View } from 'react-native';
import { StatusBar } from 'expo-status-bar';
import { SafeAreaProvider, useSafeAreaInsets } from 'react-native-safe-area-context';
import { QueryClientProvider, useQuery, useQueryClient } from '@tanstack/react-query';
import { errorText } from '../../web/src/api/api';
import type { Me } from '../../web/src/api/types';
import { AccountsScreen } from './accounts/AccountsScreen';
import { EntrySheet, spendable } from './accounts/EntrySheet';
import { TransactionsScreen } from './accounts/TransactionsScreen';
import { useBack } from './back';
import { BudgetScreen } from './budget/BudgetScreen';
import { keys, makeClient, SignedContext, STILL_SAVING, undoStep, useAccounts, useOneAtATime, useSigned, useThisMonth, useTurnedMonth, useWaitingCount, type Said } from './data';
import { openFullSite } from './fullSite';
import { pageName } from './pageName';
import { CANT_REACH } from './refused';
import { apiFor, lastBudget, rememberBudget } from './session';
import { Button, Heading, Icon, Row, Rows, T } from './ui/parts';
import { Sheet, SheetsContext } from './ui/Sheet';
import { C } from './ui/theme';
import { UpdateBox } from './ui/UpdateBox';
import { useUpdate } from './update';
import { useVersionCheck, VERSION } from './versionCheck';
import { APP_VERSION, judge, older, RELEASES, SERVER_NEEDED } from './versions';

/** `onSignOut` calls `going` only once it goes ahead: until then the approvals waiting to be sent are kept. */
interface Props { server: string; me: Me; onSignOut: (going: () => void) => void; onEnded: () => void }

/** Everything after signing in. Its figures live and die with it: signing out, or in as someone else, starts afresh. */
export function SignedIn(props: Props) {
  const [client] = useState(makeClient);
  useEffect(() => () => client.clear(), [client]);
  return <SafeAreaProvider><QueryClientProvider client={client}><Inside {...props} /></QueryClientProvider></SafeAreaProvider>;
}

const SAID_FOR_MS = 8_000;
/** The web version (docs/SPEC.md 4.44) is always its server's own build: nothing about updating an app, and no version checks. */
const web = Platform.OS === 'web';

function Inside({ server, me, onSignOut: signOut, onEnded }: Props) {
  const month = useThisMonth();
  const qc = useQueryClient();
  const edges = useSafeAreaInsets();
  const ended = useRef(onEnded);
  ended.current = onEnded;
  // A budget that is gone, or that the person may now only view, is read from the list again.
  const api = useMemo(() => {
    const again = () => void qc.invalidateQueries({ queryKey: keys.budgets });
    return apiFor(server, { onUnauthorised: () => ended.current(), onBudgetNotFound: again, onBudgetViewOnly: again });
  }, [qc, server]);
  const budgets = useQuery({ queryKey: keys.budgets, queryFn: () => api.listBudgets() });

  // An app and a server too far apart stop here, before any page (docs/SPEC.md 4.41). Asked again on coming back to the app. A
  // version that cannot be read stops nothing: the budgets' own read says what is wrong.
  const version = useQuery({ queryKey: VERSION, queryFn: () => api.getVersion(), staleTime: 5 * 60_000 });
  const apart = version.data && !web ? judge(version.data) : 'ok';
  const update = useUpdate(!web && version.data && older(APP_VERSION, version.data.version) ? version.data.version : null);

  const [chosen, setChosen] = useState<string | null | undefined>(undefined);
  useEffect(() => { void lastBudget().then((id) => setChosen((now) => (now === undefined ? id : now))); }, []);
  const budget = chosen === undefined ? undefined : budgets.data?.find((b) => b.id === chosen) ?? budgets.data?.[0];
  const [menu, setMenu] = useState(false);
  const checking = useVersionCheck(api, !web);
  const choose = (id: string) => { setChosen(id); setMenu(false); void rememberBudget(id); };

  const [said, setSaid] = useState<(Said & { n: number }) | null>(null);
  const n = useRef(0);
  const say = useCallback((next: Said) => setSaid({ ...next, n: ++n.current }), []);
  // The message goes as soon as a sheet opens, and one that comes while a sheet is open waits for it to close, so it never lies
  // over a button there.
  const [sheets, setSheets] = useState(0);
  const shown = useRef(false); // whether the message has been drawn: one that has not still waits for its turn
  const count = useCallback((by: 1 | -1) => { setSheets((was) => was + by); if (by === 1 && shown.current) setSaid(null); }, []);
  useEffect(() => {
    shown.current = !!said && sheets === 0;
    if (!said || sheets > 0) return;
    const timer = setTimeout(() => setSaid((now) => (now?.n === said.n ? null : now)), SAID_FOR_MS);
    return () => clearTimeout(timer);
  }, [said, sheets]);
  const { saving, hold, free, going, inTurn, keep, drop } = useOneAtATime(qc, say);
  const onSignOut = () => signOut(drop);
  const undo = async () => {
    const step = said?.undo;
    if (!step) return;
    if (!hold()) { say({ text: STILL_SAVING, undo: step }); return; }
    say({ text: 'Undoing…' });
    const words = await undoStep(api, qc, step);
    free();
    say({ text: words });
  };

  const news = !!update;
  // The app follows its server, so an update the server itself has waiting is the one to say (docs/SPEC.md 4.41).
  const waits = version.data && !update ? version.data.latest : null;
  // The web version names no app of its own (ground rule 6): the server's name, or none while it is not known.
  const waitsWords = web ? `${pageName() ? `${pageName()} ${waits}` : `Version ${waits}`} is out. Update your server.` : `Dosh ${waits} is out. Update your server first.`;
  const versionWords = checking.busy ? checking.said : waits ? waitsWords : checking.said;
  const signed = useMemo(() => (budget ? { api, me, budget, mayEdit: budget.canEdit, month, say, hold, free, saving, going, inTurn, keep, news } : null), [api, budget, free, going, hold, inTurn, keep, me, month, news, say, saving]);
  if (apart !== 'ok') {
    return (
      <View style={[s.page, s.middle]}>
        <StatusBar style="dark" />
        <T style={s.words}>{apart === 'updateApp' ? 'Update the app to use this server.' : `This app needs Dosh ${SERVER_NEEDED} or newer on your server.`}</T>
        {apart === 'updateApp' && update ? <UpdateBox update={update} /> : <Button label="Try again" busy={version.isFetching} onPress={() => void version.refetch()} />}
        {/* A server between two releases names no app of its own, so the newest is the one way on. */}
        {apart === 'updateApp' && !update && <Button ghost label="Open GitHub" onPress={() => void Linking.openURL(RELEASES)} />}
        <Button ghost label="Sign out" onPress={onSignOut} />
      </View>
    );
  }
  return (
    <SheetsContext.Provider value={count}><View style={s.page}>
      {signed && !version.isPending
        ? <SignedContext.Provider value={signed}><View style={{ flex: 1 }} importantForAccessibility={menu ? 'no-hide-descendants' : 'auto'}><Pages key={signed.budget.id} onMenu={() => setMenu(true)} /></View></SignedContext.Provider>
        : (
          <View style={s.middle}>
            <StatusBar style="dark" />
            {budgets.isError && !budgets.data
              ? <><T style={s.words}>{errorText(budgets.error, CANT_REACH)}</T><Button label="Try again" onPress={() => void budgets.refetch()} /><Button ghost label="Sign out" onPress={onSignOut} /></>
              : budgets.data && chosen !== undefined ? <><T style={s.words}>You have no budget yet. Ask an administrator to give you one.</T><Button ghost label="Sign out" onPress={onSignOut} /></>
                : <T color={C.muted} style={s.words}>Loading…</T>}
          </View>
        )}
      {menu && budgets.data && (
        <Sheet title="Budgets" onClose={() => { setMenu(false); checking.forget(); }}>
          <ScrollView style={{ flexShrink: 1 }}>
          <Rows>{budgets.data.map((b, i) => <Row key={b.id} first={i === 0} name={b.name} sub={b.canEdit ? undefined : 'View only'} checked={b.id === budget?.id} right={b.id === budget?.id ? <Icon name="tick" color={C.now} /> : undefined} onPress={() => choose(b.id)} />)}</Rows>
          {update && <View style={s.update}><UpdateBox update={update} /></View>}
          <Heading>{me.displayName}</Heading>
          {!web && <T color={C.muted} style={s.server}>{`Connected to ${server.replace(/^https?:\/\//, '')}`}</T>}
          <View style={s.versions}>
            <View style={{ flex: 1 }}>
              <T color={C.muted}>{web ? (version.data ? `Version ${version.data.version}` : '') : `App ${APP_VERSION}${version.data ? ` · Server ${version.data.version}` : ''}`}</T>
              {versionWords && <T size={14} color={C.muted} accessibilityLiveRegion="polite">{versionWords}</T>}
            </View>
            <Pressable accessibilityRole="button" accessibilityLabel="Check for updates" accessibilityState={{ busy: checking.busy, disabled: checking.busy }} disabled={checking.busy} onPress={checking.check} style={({ pressed }) => [s.check, (pressed || checking.busy) && { opacity: 0.5 }]}><Icon name="refresh" size={20} color={C.now} /></Pressable>
          </View>
          <View style={s.out}>
            {web && <Button ghost label="Full site" onPress={openFullSite} />}
            <Button ghost label="Sign out" onPress={onSignOut} />
          </View>
          </ScrollView>
        </Sheet>
      )}
      {said && sheets === 0 && (
        <View style={[s.said, { bottom: edges.bottom + TABS + 14 }]} accessibilityLiveRegion="polite">
          <T color="#fff" style={{ flex: 1 }}>{said.text}</T>
          {said.undo && <Pressable accessibilityRole="button" onPress={() => void undo()} style={s.undo}><T face="bold" color={C.linkOnInk}>Undo</T></Pressable>}
        </View>
      )}
    </View></SheetsContext.Provider>
  );
}

const TABS = 66;

/** The two pages and what is between them. Everything here belongs to one budget. */
function Pages({ onMenu }: { onMenu: () => void }) {
  const { budget, mayEdit, month: own, saving, say } = useSigned();
  const [month, turn] = useTurnedMonth(own); // kept here, so that looking at Accounts does not lose it
  const qc = useQueryClient();
  const edges = useSafeAreaInsets();
  const waiting = useWaitingCount();
  const [tab, setTab] = useState<'budget' | 'accounts'>('budget');
  const [list, setList] = useState<{ accountId: string | null } | null>(null);
  const [adding, setAdding] = useState(false);
  const ready = !!useAccounts().data?.some(spendable);
  // The counts are read afresh on coming to Accounts and on opening a list, or the number on the tab can differ from the list's.
  const recount = () => { for (const queryKey of [keys.accounts(budget.id), keys.allRows(budget.id)]) void qc.invalidateQueries({ queryKey }); };
  const go = (to: typeof tab) => { setTab(to); setList(null); if (to === 'accounts') recount(); };
  const leave = useCallback(() => setList(null), []);
  // Back from Accounts goes to the budget; from there it leaves the app, as Android does. On the web Accounts is a layer under
  // a transactions list opened from it, so it stays one while the list is open (src/back.ts).
  useBack(() => setTab('budget'), tab === 'accounts' && (web || !list));
  const one = (to: typeof tab, words: string, icon: 'list' | 'card', count = 0) => (
    <Pressable accessibilityRole="tab" accessibilityState={{ selected: tab === to }} accessibilityLabel={count ? `${words}, ${count} to approve` : words} onPress={() => go(to)} style={s.tab}>
      <View><Icon name={icon} color={tab === to ? C.now : C.muted} />{count > 0 && <View style={s.badge}><T face="bold" size={12} color="#fff" maxFontSizeMultiplier={1}>{count > 99 ? '99+' : count}</T></View>}</View>
      <T face={tab === to ? 'bold' : 'medium'} size={13} color={tab === to ? C.now : C.muted} maxFontSizeMultiplier={1.2}>{words}</T>
    </Pressable>
  );
  const tabs = (
    <View style={[s.tabs, { paddingBottom: edges.bottom }]} accessibilityRole="tablist">
      {one('budget', 'Budget', 'list')}
      {mayEdit && ready && <Pressable accessibilityRole="button" accessibilityLabel="Add transaction" onPress={() => { if (saving) say({ text: STILL_SAVING }); else setAdding(true); }} style={({ pressed }) => [s.plus, pressed && { opacity: 0.8 }]}><Icon name="plus" size={30} color="#fff" width={2.4} /></Pressable>}
      {one('accounts', 'Accounts', 'card', mayEdit ? waiting : 0)}
    </View>
  );
  return (
    <View style={{ flex: 1 }}>
      <View style={{ flex: 1 }} importantForAccessibility={adding ? 'no-hide-descendants' : 'auto'}>
        {tab === 'budget' ? <BudgetScreen month={month} onTurn={turn} onMenu={onMenu} tabs={tabs} />
          : list ? <TransactionsScreen key={list.accountId ?? 'all'} accountId={list.accountId} onBack={leave} tabs={tabs} />
            : <AccountsScreen onOpen={(accountId) => { setList({ accountId }); recount(); }} tabs={tabs} />}
      </View>
      {adding && <EntrySheet accountId={tab === 'accounts' ? list?.accountId ?? null : null} onClose={() => setAdding(false)} />}
    </View>
  );
}

const s = StyleSheet.create({
  tabs: { flexDirection: 'row', alignItems: 'center', backgroundColor: C.surface, borderTopWidth: 1, borderColor: C.line },
  tab: { flex: 1, height: TABS, alignItems: 'center', justifyContent: 'center', gap: 3 },
  badge: { position: 'absolute', top: -5, left: 14, minWidth: 20, height: 20, borderRadius: 10, paddingHorizontal: 5, backgroundColor: C.over, alignItems: 'center', justifyContent: 'center' },
  plus: { width: 60, height: 60, borderRadius: 20, marginTop: -20, backgroundColor: C.now, alignItems: 'center', justifyContent: 'center', elevation: 3 },
  page: { flex: 1, backgroundColor: C.paper },
  middle: { flex: 1, justifyContent: 'center', padding: 24, gap: 12 },
  words: { textAlign: 'center', marginBottom: 6 },
  server: { paddingHorizontal: 16, paddingBottom: 4 },
  versions: { flexDirection: 'row', alignItems: 'center', paddingLeft: 16, paddingRight: 6, paddingBottom: 8 },
  check: { width: 48, height: 48, alignItems: 'center', justifyContent: 'center' },
  update: { paddingHorizontal: 16, paddingTop: 16 },
  out: { paddingHorizontal: 16, paddingBottom: 16, gap: 10 },
  said: { position: 'absolute', left: 12, right: 12, flexDirection: 'row', alignItems: 'center', gap: 10, minHeight: 52, borderRadius: 13, backgroundColor: C.ink, paddingLeft: 16, paddingRight: 6, paddingVertical: 8 },
  undo: { minHeight: 44, justifyContent: 'center', paddingHorizontal: 12 },
});
