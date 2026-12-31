import { ScrollView, StyleSheet, View } from 'react-native';
import type { Account, AllAccountsRow } from '../../../web/src/api/types';
import { formatMoney } from '../../../web/src/money';
import { useSigned } from '../data';
import { T } from '../ui/parts';
import { Sheet } from '../ui/Sheet';
import { C } from '../ui/theme';
import { what, when, who, whyNotHere } from './rows';

/** A transaction to look at: one the website changes, or any for someone who may only view. */
export function LookSheet({ row: t, accounts, onClose }: { row: AllAccountsRow; accounts: Account[]; onClose: () => void }) {
  const { mayEdit } = useSigned();
  return (
    <Sheet title={who(t, accounts)} onClose={onClose}>
      <ScrollView style={{ flexShrink: 1 }} contentContainerStyle={s.in}>
        <T face="display" size={42} adjustsFontSizeToFit numberOfLines={1} maxFontSizeMultiplier={1.2}>{formatMoney(t.amountCents)}</T>
        <T color={C.muted} style={{ marginBottom: 12 }}>{`${when(t.date)} · ${t.accountName}`}</T>
        {t.splits.length
          ? t.splits.map((l) => <View key={l.id} style={s.line}><View style={{ flex: 1 }}><T>{l.categoryName ?? 'No category'}</T>{l.memo ? <T size={14} color={C.muted}>{l.memo}</T> : null}</View><T>{formatMoney(l.amountCents)}</T></View>)
          : <T>{what(t)}</T>}
        {t.memo ? <T color={C.muted} style={{ marginTop: 8 }}>{t.memo}</T> : null}
        {mayEdit && <T size={14} color={C.muted} style={{ marginTop: 14 }}>{whyNotHere(t, accounts)}</T>}
      </ScrollView>
    </Sheet>
  );
}

const s = StyleSheet.create({ in: { paddingHorizontal: 16, paddingBottom: 24 }, line: { flexDirection: 'row', gap: 12, paddingVertical: 7 } });
