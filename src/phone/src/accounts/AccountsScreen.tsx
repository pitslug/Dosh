import { useState, type ReactNode } from 'react';
import { Pressable, RefreshControl, ScrollView, StyleSheet, View } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';
import type { Account, AccountGroup } from '../../../web/src/api/types';
import { ACCOUNT_GROUP_LABEL } from '../../../web/src/labels';
import { formatMoney } from '../../../web/src/money';
import { useAccounts, useSigned, useWaitingCount } from '../data';
import { Heading, Icon, Row, Rows, Stale, T } from '../ui/parts';
import { C } from '../ui/theme';

const GROUPS: AccountGroup[] = ['cash', 'credit', 'loan', 'tracking'];

/** Every open account with its balance, and what waits in each. */
export function AccountsScreen({ onOpen, tabs }: { onOpen: (accountId: string | null) => void; tabs: ReactNode }) {
  const { mayEdit } = useSigned();
  const edges = useSafeAreaInsets();
  const accounts = useAccounts();
  const waiting = useWaitingCount();
  const [pulled, setPulled] = useState(false);
  const refresh = async () => { setPulled(true); await accounts.refetch(); setPulled(false); };
  return (
    <View style={{ flex: 1 }}>
      <View style={[s.top, { paddingTop: edges.top + 14 }]}><T face="display" size={28} color="#fff" accessibilityRole="header">Accounts</T></View>
      {accounts.isError && <Stale error={accounts.error} onAgain={() => void accounts.refetch()} />}
      <ScrollView refreshControl={<RefreshControl refreshing={pulled} onRefresh={() => void refresh()} colors={[C.now]} />} contentContainerStyle={{ paddingBottom: 40 }}>
        {waiting > 0 && mayEdit && (
          <View style={s.todo}>
            <T face="medium" color={C.nowInk} style={{ flex: 1 }}>{waiting === 1 ? '1 transaction to approve' : `${waiting} transactions to approve`}</T>
            <Pressable accessibilityRole="button" onPress={() => onOpen(null)} style={({ pressed }) => [s.review, pressed && { opacity: 0.7 }]}><T face="bold" color="#fff">Review</T></Pressable>
          </View>
        )}
        <View style={{ height: 16 }} />
        <Rows><Row first name="All transactions" right={<Icon name="right" size={16} />} onPress={() => onOpen(null)} /></Rows>
        {[...GROUPS, null].map((g) => {
          // A kind this app does not know is shown last, and its transactions open to look at.
          const list = accounts.data?.filter((a) => (g ? a.group === g : !GROUPS.includes(a.group))) ?? [];
          return list.length > 0 && <View key={g ?? 'other'}><Heading>{g ? ACCOUNT_GROUP_LABEL[g] : 'Other'}</Heading><Rows>{list.map((a, i) => <One key={a.id} account={a} first={i === 0} counts={mayEdit} onOpen={onOpen} />)}</Rows></View>;
        })}
        {!accounts.data && accounts.isPending && <T color={C.muted} style={s.empty}>Loading…</T>}
        {accounts.data?.length === 0 && <T color={C.muted} style={s.empty}>There are no accounts yet. Add one on the website.</T>}
      </ScrollView>
      {tabs}
    </View>
  );
}

function One({ account: a, first, counts, onOpen }: { account: Account; first: boolean; counts: boolean; onOpen: (id: string) => void }) {
  const n = counts ? a.attentionCount : 0;
  return (
    <Row first={first} onPress={a.group === 'tracking' ? undefined : () => onOpen(a.id)}
      label={[a.name, formatMoney(a.balanceCents), n ? `${n} to approve` : '', a.bankFeedStopped ? 'Bank feed stopped' : ''].filter(Boolean).join(', ')}
      name={<><View style={s.name}><T face="bold">{a.name}</T>{n > 0 && <View style={s.count}><T face="bold" size={13} color="#fff" maxFontSizeMultiplier={1.2}>{n}</T></View>}</View>{a.bankFeedStopped && <T size={14} color={C.over}>Bank feed stopped</T>}</>}
      right={<T face="bold" color={a.balanceCents < 0 ? C.over : C.ink}>{formatMoney(a.balanceCents)}</T>} />
  );
}

const s = StyleSheet.create({
  top: { backgroundColor: C.ink, paddingHorizontal: 16, paddingBottom: 16 },
  todo: { flexDirection: 'row', alignItems: 'center', gap: 12, backgroundColor: C.nowBg, paddingHorizontal: 16, paddingVertical: 8 },
  review: { minHeight: 44, justifyContent: 'center', paddingHorizontal: 14, borderRadius: 9, backgroundColor: C.now },
  name: { flexDirection: 'row', alignItems: 'center', gap: 6 },
  count: { minWidth: 22, height: 22, borderRadius: 11, paddingHorizontal: 6, backgroundColor: C.over, alignItems: 'center', justifyContent: 'center' },
  empty: { padding: 24, textAlign: 'center' },
});
