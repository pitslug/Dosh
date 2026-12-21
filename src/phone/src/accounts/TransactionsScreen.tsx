import { useDeferredValue, useEffect, useMemo, useState, type ReactNode } from 'react';
import { BackHandler, FlatList, Pressable, StyleSheet, TextInput, View } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';
import type { AllAccountsRow } from '../../../web/src/api/types';
import { formatMoney } from '../../../web/src/money';
import { categoryOf, sideName, type Side } from '../budget/sides';
import { PickSheet } from '../budget/sheets';
import { STILL_SAVING, useAccounts, useMonth, usePayees, useRows, useSigned, type Done } from '../data';
import { Icon, Row, Stale, T } from '../ui/parts';
import { C, F } from '../ui/theme';
import { EntrySheet } from './EntrySheet';
import { LookSheet } from './LookSheet';
import { fitsForm, itemsOf, mayTick, usedWith, what, when, who, type Item } from './rows';

const AT_A_TIME = 100;
const MOST = 5000;
type Open = { at: 'edit'; row: AllAccountsRow; split?: boolean } | { at: 'look'; row: AllAccountsRow } | { at: 'pick'; row: AllAccountsRow };

/** One account's transactions, or every account's (`accountId` null): what waits at the top, then the rest by day. */
export function TransactionsScreen({ accountId, onBack, tabs }: { accountId: string | null; onBack: () => void; tabs: ReactNode }) {
  const { api, budget, mayEdit, saving, say, going, inTurn } = useSigned();
  const edges = useSafeAreaInsets();
  const [search, setSearch] = useState('');
  const sought = useDeferredValue(search.trim());
  const [limit, setLimit] = useState(AT_A_TIME), [waitLimit, setWaitLimit] = useState(AT_A_TIME);
  const of = { ...(accountId ? { accountId } : {}), ...(sought ? { search: sought } : {}) };
  const rows = useRows({ ...of, limit }), waiting = useRows({ ...of, attention: true, limit: waitLimit });
  const accounts = useAccounts().data ?? [], payees = usePayees().data, data = useMonth().data;
  const account = accounts.find((a) => a.id === accountId);
  const [open, setOpen] = useState<Open | null>(null);
  const add = (ids: string[], ask: () => Promise<Done>) => inTurn(budget.id, ids, ask);
  const close = () => setOpen(null);

  useEffect(() => {
    const back = BackHandler.addEventListener('hardwareBackPress', () => { onBack(); return true; });
    return () => back.remove();
  }, [onBack]);

  const items = useMemo(() => itemsOf(waiting.data?.transactions ?? [], rows.data?.transactions ?? [], waiting.isError), [rows.data, waiting.data, waiting.isError]);
  const grow = () => {
    if (waiting.data && waiting.settled && waiting.data.transactions.length < waiting.data.totalCount && waitLimit < MOST) setWaitLimit((n) => n + AT_A_TIME);
    if (rows.data && rows.settled && rows.data.transactions.length < rows.data.totalCount && limit < MOST) setLimit((n) => n + AT_A_TIME);
  };

  const b = api.forBudget(budget.id);
  /** Gives a waiting row its category, which approves it when the server says it may then be (docs/SPEC.md 4.41). */
  const give = (t: AllAccountsRow, side: Side) => {
    const name = data ? sideName(data, side) ?? 'a category' : 'a category';
    add([t.id], async () => {
      const r = await b.updateTransaction(t.id, side.id === null ? { isIncome: true, approveIfReady: true } : { categoryId: side.id, approveIfReady: true });
      return { words: r.approvedNow ? `Approved in ${name}` : `Saved in ${name}`, stepId: r.undoStepId };
    });
  };
  const tick = (t: AllAccountsRow) => add([t.id], async () => {
    const r = await b.updateTransaction(t.id, { state: 'cleared' });
    return { words: `${who(t, accounts)} approved`, stepId: r.undoStepId };
  });
  const tickAll = (list: AllAccountsRow[]) => add(list.map((t) => t.id), async () => {
    const r = await b.bulkTransactions({ ids: list.map((t) => t.id), action: 'clear' });
    const left = list.length - r.changed;
    return { words: `${r.changed} approved${left > 0 ? `, ${left} left as ${left === 1 ? 'it was' : 'they were'}` : ''}`, stepId: r.undoStepId };
  });
  const tap = (t: AllAccountsRow) => {
    if (going.has(t.id)) return; // its change is on its way, or its list not yet read again
    if (!mayEdit || !fitsForm(t, accounts.find((a) => a.id === t.accountId))) return setOpen({ at: 'look', row: t });
    if (saving) return say({ text: STILL_SAVING });
    setOpen({ at: 'edit', row: t });
  };

  const where = (t: AllAccountsRow) => (accountId ? when(t.date) : `${when(t.date)} · ${t.accountName}`);
  const draw = ({ item }: { item: Item }) => {
    if (item.kind === 'head') {
      const all = item.approveAll;
      return (
        <View style={s.head}>
          <T face="display" size={15} accessibilityRole="header" style={{ flex: 1 }}>{item.words}</T>
          {mayEdit && all && all.length > 1 && <Pressable accessibilityRole="button" disabled={all.some((t) => going.has(t.id))} accessibilityState={{ disabled: all.some((t) => going.has(t.id)) }} onPress={() => tickAll(all)} style={s.all}><T face="bold" color={C.now}>{`Approve all ${all.length}`}</T></Pressable>}
        </View>
      );
    }
    const t = item.row, name = who(t, accounts), busy = going.has(t.id);
    if (item.kind === 'row') {
      return <View style={s.surface}><Row first={item.first} name={name} sub={accountId ? what(t) : `${what(t)} · ${t.accountName}`} right={<T face="medium" color={t.amountCents > 0 ? C.ok : C.ink}>{formatMoney(t.amountCents)}</T>} onPress={() => tap(t)} /></View>;
    }
    const words = (
      <Pressable accessibilityRole="button" disabled={busy} accessibilityState={{ disabled: busy }} onPress={() => tap(t)} style={{ flex: 1 }}
        accessibilityLabel={[name, formatMoney(t.amountCents), item.asks === 'ready' ? what(t) : '', where(t), t.proposedMatch ? 'matched with a bank transaction' : ''].filter(Boolean).join(', ')}>
        <View style={s.line}>
          <View style={s.name}><T face="bold" style={{ flexShrink: 1 }}>{name}</T>{t.proposedMatch && <Icon name="link" size={15} color={C.muted} />}</View>
          <T face="bold" color={t.amountCents > 0 ? C.ok : C.ink}>{formatMoney(t.amountCents)}</T>
        </View>
        {item.asks === 'ready' && <T face="medium" color={C.now}>{what(t)}</T>}
        <T size={14} color={C.muted}>{where(t)}</T>
      </Pressable>
    );
    if (item.asks === 'ready') {
      return (
        <View style={[s.waiting, s.ready, busy && s.busy]}>
          {words}
          {mayEdit && mayTick(t) && <Pressable accessibilityRole="button" accessibilityLabel={`Approve ${name}`} disabled={busy} accessibilityState={{ disabled: busy }} onPress={() => tick(t)} style={({ pressed }) => [s.tick, pressed && { backgroundColor: C.nowBg }]}><Icon name="tick" color={C.now} width={2.4} /></Pressable>}
        </View>
      );
    }
    const used = data && item.asks === 'choose' ? usedWith(payees?.find((p) => p.id === t.payeeId), accounts.find((a) => a.id === t.accountId)).filter((x) => x.id === null || categoryOf(data, x)).slice(0, 2) : [];
    return (
      <View style={[s.waiting, busy && s.busy]}>
        {words}
        {mayEdit && item.asks === 'choose' && data && (
          <View style={s.chips}>
            {used.map((x) => <Chip key={x.id ?? 'un'} words={sideName(data, x)!} label={`${sideName(data, x)} for ${name}`} off={busy} onPress={() => give(t, x)} />)}
            <Chip plain words={used.length ? 'Other' : 'Choose'} label={`${used.length ? 'Another category' : 'Choose a category'} for ${name}`} off={busy} onPress={() => setOpen({ at: 'pick', row: t })} />
          </View>
        )}
      </View>
    );
  };

  const failed = rows.isError ? rows : waiting.isError ? waiting : null;
  return (
    <View style={{ flex: 1 }}>
      <View style={{ flex: 1 }} importantForAccessibility={open ? 'no-hide-descendants' : 'auto'}>
        <View style={[s.top, { paddingTop: edges.top + 8 }]}>
          <Pressable accessibilityRole="button" accessibilityLabel="Back to accounts" onPress={onBack} style={s.back}><Icon name="left" color="#fff" /></Pressable>
          <T face="display" size={21} color="#fff" numberOfLines={1} accessibilityRole="header" style={{ flex: 1 }}>{accountId ? account?.name ?? '' : 'All transactions'}</T>
          {account && <T face="display" size={22} color={account.balanceCents < 0 ? C.overOnInk : '#fff'} numberOfLines={1} maxFontSizeMultiplier={1.2}>{formatMoney(account.balanceCents)}</T>}
        </View>
        {failed && <Stale error={failed.error} onAgain={() => { void rows.refetch(); void waiting.refetch(); }} />}
        <FlatList data={items} renderItem={draw} keyExtractor={(i) => i.key} keyboardShouldPersistTaps="handled" onEndReached={grow} onEndReachedThreshold={1} initialNumToRender={14} contentContainerStyle={{ paddingBottom: 40 }}
          refreshing={false} onRefresh={() => { void rows.refetch(); void waiting.refetch(); }}
          ListHeaderComponent={<TextInput value={search} onChangeText={(text) => { setSearch(text); setLimit(AT_A_TIME); setWaitLimit(AT_A_TIME); }} placeholder="Search" placeholderTextColor={C.muted} accessibilityLabel="Search transactions" autoCorrect={false} style={s.search} />}
          ListEmptyComponent={<T color={C.muted} style={s.empty}>{rows.data ? (sought ? 'Nothing matches' : 'No transactions yet') : rows.isError ? '' : 'Loading…'}</T>} />
        {tabs}
      </View>
      {open?.at === 'look' && <LookSheet row={open.row} accounts={accounts} onClose={close} />}
      {open?.at === 'edit' && <EntrySheet key={open.row.id} row={open.row} accountId={open.row.accountId} split={open.split} onClose={close} />}
      {open?.at === 'pick' && data && (
        <PickSheet data={data} title={who(open.row, accounts)} spending unallocated={accounts.find((a) => a.id === open.row.accountId)?.group === 'cash'}
          suggested={usedWith(payees?.find((p) => p.id === open.row.payeeId), accounts.find((a) => a.id === open.row.accountId))} onClose={close} onPick={(side) => { close(); give(open.row, side); }}
          onSplit={!fitsForm(open.row, accounts.find((a) => a.id === open.row.accountId)) ? undefined : open.row.amountCents === 0 ? null : () => { if (saving) { close(); say({ text: STILL_SAVING }); } else setOpen({ at: 'edit', row: open.row, split: true }); }} />
      )}
    </View>
  );
}

function Chip({ words, label, plain = false, off, onPress }: { words: string; label: string; plain?: boolean; off: boolean; onPress: () => void }) {
  return <Pressable accessibilityRole="button" accessibilityLabel={label} accessibilityState={{ disabled: off }} disabled={off} onPress={onPress} style={({ pressed }) => [s.chip, plain && s.plain, pressed && { opacity: 0.6 }]}><T face={plain ? 'medium' : 'bold'} color={plain ? C.ink : C.nowInk}>{words}</T></Pressable>;
}

const s = StyleSheet.create({
  top: { flexDirection: 'row', alignItems: 'center', gap: 4, backgroundColor: C.ink, paddingLeft: 6, paddingRight: 16, paddingBottom: 12 },
  back: { width: 44, height: 44, alignItems: 'center', justifyContent: 'center' },
  search: { margin: 16, marginTop: 10, marginBottom: 0, minHeight: 46, borderWidth: 1, borderColor: C.edge, borderRadius: 12, paddingHorizontal: 14, backgroundColor: C.surface, fontFamily: F.body, fontSize: 16, color: C.ink },
  head: { flexDirection: 'row', alignItems: 'flex-end', minHeight: 52, paddingHorizontal: 16, paddingBottom: 7 },
  all: { minHeight: 44, justifyContent: 'flex-end', paddingLeft: 12 },
  surface: { backgroundColor: C.surface },
  waiting: { backgroundColor: C.surface, borderBottomWidth: 1, borderColor: C.line, paddingHorizontal: 16, paddingVertical: 13 },
  ready: { flexDirection: 'row', alignItems: 'center', gap: 14 },
  busy: { opacity: 0.45 },
  line: { flexDirection: 'row', justifyContent: 'space-between', gap: 12 },
  name: { flexDirection: 'row', alignItems: 'center', gap: 6, flexShrink: 1 },
  tick: { width: 48, height: 48, borderRadius: 24, borderWidth: 2, borderColor: C.now, alignItems: 'center', justifyContent: 'center' },
  chips: { flexDirection: 'row', flexWrap: 'wrap', gap: 8, marginTop: 10 },
  chip: { minHeight: 44, justifyContent: 'center', paddingHorizontal: 15, borderRadius: 10, backgroundColor: C.nowBg },
  plain: { backgroundColor: 'transparent', borderWidth: 1, borderColor: C.edge },
  empty: { padding: 28, textAlign: 'center' },
});
