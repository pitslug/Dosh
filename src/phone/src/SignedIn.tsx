import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Pressable, StyleSheet, View } from 'react-native';
import { SafeAreaProvider, useSafeAreaInsets } from 'react-native-safe-area-context';
import { QueryClientProvider, useQuery, useQueryClient } from '@tanstack/react-query';
import { errorText } from '../../web/src/api/api';
import type { Me } from '../../web/src/api/types';
import { BudgetScreen } from './budget/BudgetScreen';
import { keys, makeClient, SignedContext, undoStep, useReadOnReturn, type Said } from './data';
import { apiFor, lastBudget, rememberBudget } from './session';
import { Button, Heading, Icon, Row, Rows, T } from './ui/parts';
import { Sheet } from './ui/Sheet';
import { C } from './ui/theme';

interface Props { server: string; me: Me; onSignOut: () => void; onEnded: () => void }

/** Everything after signing in. Its figures live and die with it: signing out, or in as someone else, starts afresh. */
export function SignedIn(props: Props) {
  const [client] = useState(makeClient);
  useEffect(() => () => client.clear(), [client]);
  return <SafeAreaProvider><QueryClientProvider client={client}><Inside {...props} /></QueryClientProvider></SafeAreaProvider>;
}

const SAID_FOR_MS = 8_000;

function Inside({ server, me, onSignOut, onEnded }: Props) {
  useReadOnReturn();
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

  const [chosen, setChosen] = useState<string | null | undefined>(undefined);
  useEffect(() => { void lastBudget().then((id) => setChosen((now) => (now === undefined ? id : now))); }, []);
  const budget = chosen === undefined ? undefined : budgets.data?.find((b) => b.id === chosen) ?? budgets.data?.[0];
  const [menu, setMenu] = useState(false);
  const choose = (id: string) => { setChosen(id); setMenu(false); void rememberBudget(id); };

  const [said, setSaid] = useState<(Said & { n: number }) | null>(null);
  const n = useRef(0);
  const say = useCallback((next: Said) => setSaid({ ...next, n: ++n.current }), []);
  useEffect(() => {
    if (!said) return;
    const timer = setTimeout(() => setSaid((now) => (now?.n === said.n ? null : now)), SAID_FOR_MS);
    return () => clearTimeout(timer);
  }, [said]);
  const undo = async () => {
    const step = said?.undo;
    if (!step) return;
    setSaid(null);
    say({ text: await undoStep(api, qc, step) });
  };

  const signed = useMemo(() => (budget ? { api, me, budget, mayEdit: budget.canEdit, say } : null), [api, budget, me, say]);
  return (
    <View style={s.page}>
      {signed
        ? <SignedContext.Provider value={signed}><BudgetScreen key={signed.budget.id} onMenu={() => setMenu(true)} /></SignedContext.Provider>
        : (
          <View style={s.middle}>
            {budgets.isError && !budgets.data
              ? <><T style={s.words}>{errorText(budgets.error, "Can't reach your server.")}</T><Button label="Try again" onPress={() => void budgets.refetch()} /><Button ghost label="Sign out" onPress={onSignOut} /></>
              : budgets.data && chosen !== undefined ? <><T style={s.words}>You have no budget yet. Ask an administrator to give you one.</T><Button ghost label="Sign out" onPress={onSignOut} /></>
                : <T color={C.muted} style={s.words}>Loading…</T>}
          </View>
        )}
      {menu && budgets.data && (
        <Sheet title="Budgets" onClose={() => setMenu(false)}>
          <Rows>{budgets.data.map((b, i) => <Row key={b.id} first={i === 0} name={b.name} sub={b.canEdit ? undefined : 'View only'} checked={b.id === budget?.id} right={b.id === budget?.id ? <Icon name="tick" color={C.now} /> : undefined} onPress={() => choose(b.id)} />)}</Rows>
          <Heading>{me.displayName}</Heading>
          <T color={C.muted} style={s.server}>{`Connected to ${server.replace(/^https?:\/\//, '')}`}</T>
          <View style={s.out}><Button ghost label="Sign out" onPress={onSignOut} /></View>
        </Sheet>
      )}
      {said && (
        <View style={[s.said, { bottom: edges.bottom + 16 }]} accessibilityLiveRegion="polite">
          <T color="#fff" style={{ flex: 1 }}>{said.text}</T>
          {said.undo && <Pressable accessibilityRole="button" onPress={() => void undo()} style={s.undo}><T face="bold" color={C.linkOnInk}>Undo</T></Pressable>}
        </View>
      )}
    </View>
  );
}

const s = StyleSheet.create({
  page: { flex: 1, backgroundColor: C.paper },
  middle: { flex: 1, justifyContent: 'center', padding: 24, gap: 12 },
  words: { textAlign: 'center', marginBottom: 6 },
  server: { paddingHorizontal: 16, paddingBottom: 12 },
  out: { paddingHorizontal: 16, paddingBottom: 16 },
  said: { position: 'absolute', left: 12, right: 12, flexDirection: 'row', alignItems: 'center', gap: 10, minHeight: 52, borderRadius: 13, backgroundColor: C.ink, paddingLeft: 16, paddingRight: 6, paddingVertical: 8 },
  undo: { minHeight: 44, justifyContent: 'center', paddingHorizontal: 12 },
});
