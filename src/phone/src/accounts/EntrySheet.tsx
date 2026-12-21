import { useEffect, useState, type ReactNode } from 'react';
import { Keyboard, Pressable, ScrollView, StyleSheet, TextInput, View } from 'react-native';
import { errorText } from '../../../web/src/api/api';
import type { Account, AllAccountsRow, EditTransactionRequest, Id, IsoDate, Payee } from '../../../web/src/api/types';
import { toIso } from '../../../web/src/dates';
import { PAYEE_RULE_TEXT } from '../../../web/src/labels';
import { centsToEntry, formatMoney } from '../../../web/src/money';
import { createBody, editBody, plainRowTakesNoCategory, type Entry } from '../../../web/src/register/entry';
import { amountOf, amountShown } from '../amount';
import { CANT_REACH } from '../refused';
import { categoryOf, sideName, type Side } from '../budget/sides';
import { PickSheet, Problem } from '../budget/sheets';
import { NO_ANSWER_ROWS, useAccounts, useMonth, usePayees, useSigned, useWrite } from '../data';
import { Amount, Keypad } from '../ui/Keypad';
import { Button, Icon, Row, Rows, T } from '../ui/parts';
import { Sheet, useKeyboard } from '../ui/Sheet';
import { C, F } from '../ui/theme';
import { DateSheet } from './DateSheet';
import { usedWith, what, when } from './rows';
import { leftOf, lineCents, linesOf, splitFits, startSplit, type Line } from './split';
import { lineName, SplitSheet } from './SplitSheet';

interface Form { in: boolean; text: string; payee: string; side: Side | null; chosen: boolean; lines: Line[] | null; accountId: Id; date: IsoDate; note: string }
type Page = 'form' | 'payee' | 'category' | 'split' | 'account' | 'date';
/** The accounts a transaction is added to here: where spending happens. */
export const spendable = (a: Account) => a.group === 'cash' || a.group === 'credit';

const formOf = (t: AllAccountsRow): Form => ({
  in: t.amountCents > 0, text: centsToEntry(Math.abs(t.amountCents)), payee: t.payeeName ?? '', chosen: true, lines: linesOf(t),
  side: t.categoryId ? { id: t.categoryId } : t.isIncome ? { id: null } : null, accountId: t.accountId, date: t.date, note: t.memo,
});

/**
 * Adding a transaction, or changing one (`row`, as it was when opened: what is sent is the difference from that, built by the
 * website's own `editBody`). A reconciled row gives its category only; the rest is the website's (docs/SPEC.md 4.41).
 */
export function EntrySheet({ row: opened, accountId, split = false, onClose }: { row?: AllAccountsRow; accountId: Id | null; split?: boolean; onClose: () => void }) {
  const { api, budget } = useSigned();
  const accounts = useAccounts().data ?? [], payeesRead = usePayees(), payees = payeesRead.data ?? [], data = useMonth().data;
  const { send, busy, problem } = useWrite(budget.id, NO_ANSWER_ROWS);
  const [f, setF] = useState<Form>(() => opened ? formOf(opened) : { in: false, text: '', payee: '', side: null, chosen: false, lines: null, accountId: (accounts.find((a) => a.id === accountId && spendable(a)) ?? accounts.find(spendable))?.id ?? '', date: toIso(new Date()), note: '' });
  const [stored, setStored] = useState(!!opened);
  // A stored transaction opens to be read, and approved: the keys come when its amount is pressed (owner, 21 December 2026).
  const [typing, setTyping] = useState(!opened);
  useEffect(() => Keyboard.dismiss(), []); // left up by a search behind, it would cover the keypad
  const keyboard = useKeyboard(); // while a note is typed the form has no room for a keypad too
  const [page, setPage] = useState<Page>(split ? 'split' : 'form'); // `split`: opened to be split, from the list
  const set = (change: Partial<Form>) => setF((was) => ({ ...was, ...change }));
  const back = (change: Partial<Form>) => { set(change); setPage('form'); };

  const account = accounts.find((a) => a.id === f.accountId);
  const locked = opened?.state === 'reconciled', waits = !!opened?.needsApproval;
  const noCategory = plainRowTakesNoCategory(account?.group);
  const cents = amountOf(f.text);
  // The category as the form shows it. Nothing is ever sent for one it cannot name: hidden meanwhile, or not read yet.
  const name = !f.side ? null : (data && sideName(data, f.side)) ?? (opened && (opened.categoryId || opened.isIncome) && f.side.id === opened.categoryId ? what(opened) : null);
  const named = (l: Line) => (data ? lineName(data, l) : l.stored);
  const ready = (cents > 0 || (cents === 0 && opened?.amountCents === 0)) && !!account && (f.lines ? splitFits(f.lines, cents, named) : noCategory || !!name);

  const entry = (): Entry => ({
    date: f.date, payeeName: f.payee.trim() || null, transfer: null, memo: f.note, amountCents: f.in ? cents : -cents, keepLines: false,
    lines: (f.lines ?? []).map((l, i, all) => ({ categoryId: l.id ?? '', amountCents: lineCents(all, i, cents) * (f.in ? 1 : -1), memo: l.memo })),
    // A loan's own row takes none, but one it already has is left alone: it is not shown, so it is not the person's to clear here.
    choice: f.lines ? { kind: 'split' } : !f.side ? { kind: 'none' } : f.side.id === null ? { kind: 'income' } : { kind: 'category', id: f.side.id },
  });
  const changes: EditTransactionRequest | null = opened ? { ...editBody(opened, entry()), ...(f.accountId !== opened.accountId && { accountId: f.accountId }) } : null;
  const changed = !!changes && Object.keys(changes).length > 0;
  const into = f.lines ? f.lines.map(named).join(' and ') : name;
  const save = async () => {
    if (!ready || busy) return;
    const b = api.forBudget(budget.id);
    if (!opened) {
      if (await send(async () => {
        const r = await b.createTransaction(createBody(f.accountId, entry()));
        return { words: f.in ? `${formatMoney(cents)} added to ${into}` : `${formatMoney(cents)} taken from ${into}`, stepId: r.undoStepId };
      })) onClose();
      return;
    }
    if (!changed && !waits) return onClose();
    if (await send(async () => {
      const r = await b.updateTransaction(opened.id, { ...changes, ...(waits && { approveIfReady: true }) });
      const rule = r.ruleMade ? ` ${PAYEE_RULE_TEXT.made(r.ruleMade.text, r.ruleMade.payeeName)}` : '';
      return { words: saidOf(waits, changed, !!r.approvedNow, opened.payeeName) + rule, stepId: r.undoStepId };
    }, [opened.id])) onClose();
  };
  const remove = async () => {
    if (!opened || busy) return;
    if (await send(async () => ({ words: `${opened.payeeName ?? 'Transaction'} deleted`, stepId: (await api.forBudget(budget.id).deleteTransaction(opened.id)).undoStepId }), [opened.id])) onClose();
  };

  /** The payee's first category fills a box the person has not chosen in; never income on a card, which takes none. */
  const choosePayee = (text: string) => {
    const first = data && usedWith(payees.find((p) => p.name === text), account).find((x) => sideName(data, x));
    back({ payee: text, ...(!f.chosen && { side: first ?? null }) });
  };
  const chooseAccount = (a: Account) => back({ accountId: a.id, ...(a.group !== 'cash' && f.side?.id === null && { side: null }) });

  if (page === 'payee') return <PayeeSheet payees={payees} known={!!payeesRead.data} failed={payeesRead.isError ? errorText(payeesRead.error, CANT_REACH) : ''} onPick={choosePayee} onClose={() => setPage('form')} />;
  if (page === 'date') return <DateSheet value={f.date} onPick={(date) => back({ date })} onClose={() => setPage('form')} />;
  if (page === 'account') {
    return (
      <Sheet title="Account" onClose={() => setPage('form')}>
        <ScrollView style={{ flexShrink: 1 }} contentContainerStyle={{ paddingBottom: 16 }}>
          <Rows>{accounts.filter((a) => spendable(a) || a.id === opened?.accountId).map((a, i) => <Row key={a.id} first={i === 0} name={a.name} right={<T>{formatMoney(a.balanceCents)}</T>} onPress={() => chooseAccount(a)} />)}</Rows>
        </ScrollView>
      </Sheet>
    );
  }
  if (page === 'category' && data) {
    return <PickSheet data={data} title="Category" spending unallocated={account?.group === 'cash'} suggested={usedWith(payees.find((p) => p.name === f.payee.trim()), account)} onPick={(side) => back({ side, chosen: true, lines: null })} onClose={() => setPage('form')} onSplit={locked ? undefined : cents > 0 ? () => setPage('split') : null} />;
  }
  if (page === 'split' && data) {
    return <SplitSheet title={f.payee.trim() ? `Split ${f.payee.trim()}` : 'Split'} total={cents} way={f.in ? 'in' : 'out'} data={data} start={f.lines ?? startSplit(f.side?.id ?? null)} suggested={usedWith(payees.find((p) => p.name === f.payee.trim()), account)}
      onDone={(to) => back(Array.isArray(to) ? { lines: to, side: null, chosen: true } : { lines: null, side: to ? { id: to } : null, chosen: !!to })} onClose={() => setPage('form')} />;
  }

  const held = f.side && data ? (f.side.id === null ? data.unallocatedCents : categoryOf(data, f.side)?.figures.availableCents) : undefined;
  const field = (label: string, value: string | null | undefined, to: Page, off = false, side?: ReactNode) => (
    <Pressable accessibilityRole="button" accessibilityLabel={`${label}, ${value || 'choose'}`} accessibilityState={{ disabled: busy || off }} disabled={busy || off} onPress={() => setPage(to)} style={({ pressed }) => [s.field, pressed && { backgroundColor: '#f1f6f4' }]}>
      <T color={C.muted} style={s.label}>{label}</T>
      <T face="bold" color={value ? (off ? C.muted : C.ink) : C.now} numberOfLines={1} style={{ flex: 1 }}>{value || 'Choose'}</T>
      {side}
    </Pressable>
  );
  return (
    <Sheet title={opened ? 'Edit transaction' : 'Add transaction'} size="full" onClose={onClose}>
      {typing && (
        <View style={s.seg}>
          {([['Money out', false], ['Money in', true]] as const).map(([words, way]) => (
            <Pressable key={words} accessibilityRole="radio" accessibilityState={{ checked: f.in === way, disabled: busy }} disabled={busy} onPress={() => set({ in: way })} style={[s.way, f.in === way && s.wayOn]}>
              <T face={f.in === way ? 'bold' : 'medium'} color={f.in === way ? C.ink : C.muted}>{words}</T>
            </Pressable>
          ))}
        </View>
      )}
      {opened && !locked
        ? <Pressable accessibilityRole="button" accessibilityLabel={`Amount, ${amountShown(f.text)}, ${f.in ? 'money in' : 'money out'}`} accessibilityState={{ expanded: typing, disabled: busy }} disabled={busy} onPress={() => { Keyboard.dismiss(); setTyping(!typing); }}><Amount text={f.text} way={f.in ? 'in' : 'out'} signed={!typing} /></Pressable>
        : <Amount text={f.text} way={f.in ? 'in' : 'out'} signed={locked} />}
      <ScrollView style={{ flex: 1 }} keyboardShouldPersistTaps="handled">
        {field('Payee', f.payee || (locked ? 'No payee' : ''), 'payee', locked)}
        {f.lines
          ? field('Category', `Split: ${f.lines.map((l) => named(l) ?? 'no category').join(', ')}`, 'split', !data, !splitFits(f.lines, cents, named) && <T size={14} color={C.over}>{leftOf(f.lines, cents) > 0 ? `${formatMoney(leftOf(f.lines, cents))} left` : 'Check the split'}</T>)
          : !noCategory && field('Category', name, 'category', !data, held !== undefined && <T size={14} color={C.muted}>{`${formatMoney(held)} available`}</T>)}
        {field('Account', account?.name, 'account', locked || (!!opened && !!account && !spendable(account)))}
        {field('Date', when(f.date), 'date', locked)}
        <View style={s.field}>
          <T color={C.muted} style={s.label}>Note</T>
          <TextInput value={f.note} onChangeText={(note) => set({ note })} editable={!busy && !locked} accessibilityLabel="Note" style={s.note} />
        </View>
        {locked
          ? <T color={C.muted} style={s.foot}>The rest is changed on the website.</T>
          : opened && <Pressable accessibilityRole="button" accessibilityState={{ disabled: busy }} disabled={busy} onPress={() => void remove()} style={s.remove}><T face="bold" color={C.over}>Delete transaction</T></Pressable>}
      </ScrollView>
      <Problem text={problem} />
      {typing && !keyboard && <Keypad off={busy} stored={stored} text={f.text} onChange={(text) => { setStored(false); set({ text }); }} />}
      <View style={s.foot2}><Button label={!waits ? 'Save' : changed ? 'Save and approve' : 'Approve'} off={!ready} busy={busy} onPress={() => void save()} /></View>
    </Sheet>
  );
}

/** What a save of a stored row did: a row that waited may have been left waiting by the server, changed or not. */
function saidOf(waited: boolean, changed: boolean, approvedNow: boolean, payee: string | null): string {
  if (!waited) return 'Saved.';
  if (approvedNow) return changed ? 'Saved and approved.' : `${payee ?? 'Transaction'} approved`;
  return changed ? 'Saved, not approved.' : 'Not approved. Open it again to check it.';
}

/** `known` is false until the payees have been read: a new one is offered only once it is certain none has the name. */
function PayeeSheet({ payees, known, failed, onPick, onClose }: { payees: Payee[]; known: boolean; failed: string; onPick: (name: string) => void; onClose: () => void }) {
  const [search, setSearch] = useState('');
  const typed = search.trim(), q = typed.toLocaleLowerCase();
  const hits = payees.filter((p) => p.name.toLocaleLowerCase().includes(q)).slice(0, 60);
  const fresh = known && typed && !payees.some((p) => p.name.toLocaleLowerCase() === q);
  return (
    <Sheet title="Payee" onClose={onClose} size="tall">
      <TextInput value={search} onChangeText={setSearch} placeholder="Search or add" placeholderTextColor={C.muted} accessibilityLabel="Search payees" autoCorrect={false} autoFocus style={s.search} />
      <ScrollView keyboardShouldPersistTaps="handled" contentContainerStyle={{ paddingBottom: 20 }}>
        {fresh ? <Row first name={`Add “${typed}”`} right={<Icon name="plus" size={20} color={C.now} />} onPress={() => onPick(typed)} /> : null}
        {hits.map((p, i) => <Row key={p.id} first={i === 0 && !fresh} name={p.name} onPress={() => onPick(p.name)} />)}
        {!known && <T color={C.muted} style={{ padding: 16 }}>{failed || 'Loading…'}</T>}
      </ScrollView>
    </Sheet>
  );
}

const s = StyleSheet.create({
  seg: { flexDirection: 'row', marginHorizontal: 16, marginTop: 4, padding: 3, borderRadius: 11, backgroundColor: C.paper },
  way: { flex: 1, minHeight: 44, alignItems: 'center', justifyContent: 'center', borderRadius: 9 },
  wayOn: { backgroundColor: C.surface, elevation: 1 },
  field: { flexDirection: 'row', alignItems: 'center', gap: 8, minHeight: 50, paddingHorizontal: 16, borderTopWidth: 1, borderColor: C.line },
  label: { width: 84 },
  note: { flex: 1, minHeight: 46, padding: 0, fontFamily: F.body, fontSize: 16, color: C.ink },
  remove: { minHeight: 50, justifyContent: 'center', paddingHorizontal: 16, borderTopWidth: 1, borderColor: C.line },
  foot: { padding: 16, borderTopWidth: 1, borderColor: C.line },
  foot2: { padding: 10, paddingTop: 8, backgroundColor: C.paper },
  search: { marginHorizontal: 16, marginTop: 4, marginBottom: 8, minHeight: 48, borderWidth: 1, borderColor: C.edge, borderRadius: 12, paddingHorizontal: 14, fontFamily: F.body, fontSize: 16, color: C.ink },
});
