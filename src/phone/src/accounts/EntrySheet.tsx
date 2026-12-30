import { useEffect, useState, type ReactNode } from 'react';
import { Keyboard, Pressable, ScrollView, StyleSheet, TextInput, View } from 'react-native';
import { errorText } from '../../../web/src/api/api';
import type { Account, AllAccountsRow, EditTransactionRequest, Id, IsoDate, Payee } from '../../../web/src/api/types';
import { toIso } from '../../../web/src/dates';
import { PAYEE_RULE_TEXT, PAYMENT_LEARNED } from '../../../web/src/labels';
import { centsToEntry, formatMoney } from '../../../web/src/money';
import { choosesCategory, createBody, editBody, fixedCategoryNote, fixedCategoryText, looksLikeTransfer, payeeOptions, plainRowTakesNoCategory, type Choice, type Entry, type TransferTarget } from '../../../web/src/register/entry';
import { isWholeTransfer, transferWords } from '../../../web/src/register/logic';
import { amountOf, amountShown } from '../amount';
import { CANT_REACH } from '../refused';
import { categoryOf, sideName, type Side } from '../budget/sides';
import { PickSheet, Problem } from '../budget/sheets';
import { NO_ANSWER_ROWS, useAccounts, useMonth, usePayees, useSigned, useWrite } from '../data';
import { Amount, Keypad } from '../ui/Keypad';
import { Button, Icon, Row, Rows, T, stateOf } from '../ui/parts';
import { Sheet, useKeyboard } from '../ui/Sheet';
import { C, F } from '../ui/theme';
import { DateSheet } from './DateSheet';
import { isKnownKind, takesIncome, usedWith, what, when, who } from './rows';
import { leftOf, lineCents, linesOf, splitFits, startSplit, type Line } from './split';
import { lineName, SplitSheet } from './SplitSheet';

/** `transfer`: the other account of a transfer, which then has no payee (docs/SPEC.md 4.41). */
interface Form { in: boolean; text: string; payee: string; transfer: Id | null; side: Side | null; chosen: boolean; lines: Line[] | null; accountId: Id; date: IsoDate; note: string }
type Page = 'form' | 'payee' | 'transfer' | 'category' | 'split' | 'account' | 'date';
/** The accounts a transaction is added to here: where spending happens. */
export const spendable = (a: Account) => a.group === 'cash' || a.group === 'credit';

/** The category a stored row has to choose: a transfer's is the one the server says it has, whichever side holds it, and a payment's is fixed. */
function sideOf(t: AllAccountsRow): Side | null {
  const effect = isWholeTransfer(t) ? (t.transferCategory?.fixed ? null : t.transferCategory) : t;
  return effect?.categoryId ? { id: effect.categoryId } : effect?.isIncome ? { id: null } : null;
}
const formOf = (t: AllAccountsRow): Form => ({
  in: t.amountCents > 0, text: centsToEntry(Math.abs(t.amountCents)), payee: t.payeeName ?? '', transfer: isWholeTransfer(t) ? t.transferAccountId : null, chosen: true, lines: linesOf(t),
  side: sideOf(t), accountId: t.accountId, date: t.date, note: t.memo,
});

/**
 * Adding a transaction, or changing one (`row`, as it was when opened: what is sent is the difference from that, built by the
 * website's own `editBody`). A reconciled row gives its category only; the rest is the website's (docs/SPEC.md 4.41).
 */
export function EntrySheet({ row: opened, accountId, split = false, onClose }: { row?: AllAccountsRow; accountId: Id | null; split?: boolean; onClose: () => void }) {
  const { api, budget } = useSigned();
  const accounts = useAccounts().data ?? [], payeesRead = usePayees(), payees = payeesRead.data ?? [], data = useMonth().data;
  const { send, busy, problem } = useWrite(budget.id, NO_ANSWER_ROWS);
  const [f, setF] = useState<Form>(() => opened ? formOf(opened) : { in: false, text: '', payee: '', transfer: null, side: null, chosen: false, lines: null, accountId: (accounts.find((a) => a.id === accountId && spendable(a)) ?? accounts.find(spendable))?.id ?? '', date: toIso(new Date()), note: '' });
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
  // The other accounts, as the website's Payee box offers them: which is a payment, and which asks for a category.
  const offered = payeeOptions(accounts.filter(isKnownKind), f.accountId, []).flatMap((o) => (o.transfer ? [o.transfer] : []));
  const transfer = offered.find((o) => o.accountId === f.transfer) ?? null;
  const calledAs = (o: TransferTarget) => transferWords(o.payment, f.in, accounts.find((a) => a.id === o.accountId)?.name ?? 'another account');
  const noCategory = transfer ? !choosesCategory(transfer) : plainRowTakesNoCategory(account?.group);
  const income = takesIncome(accounts, f.accountId, f.transfer);
  const cents = amountOf(f.text);
  // The category as the form shows it. Nothing is ever sent for one it cannot name: hidden meanwhile, or not read yet.
  const name = !f.side ? null : (data && sideName(data, f.side)) ?? (opened && f.side.id === sideOf(opened)?.id ? what(opened) : null);
  const named = (l: Line) => (data ? lineName(data, l) : l.stored);
  const ready = (cents > 0 || (cents === 0 && opened?.amountCents === 0)) && !!account && (!f.transfer || !!transfer) && (f.lines ? splitFits(f.lines, cents, named) : noCategory || !!name);

  const entry = (): Entry => ({
    date: f.date, payeeName: f.payee.trim() || null, transfer, memo: f.note, amountCents: f.in ? cents : -cents, keepLines: false,
    lines: (f.lines ?? []).map((l, i, all) => ({ categoryId: l.id ?? '', amountCents: lineCents(all, i, cents) * (f.in ? 1 : -1), memo: l.memo })),
    // A loan's own row takes none, but one it already has is left alone: it is not shown, so it is not the person's to clear here.
    choice: f.lines ? { kind: 'split' } : !f.side || (transfer && noCategory) ? { kind: 'none' } : f.side.id === null ? { kind: 'income' } : { kind: 'category', id: f.side.id },
  });
  const changes: EditTransactionRequest | null = opened ? { ...editBody(opened, entry()), ...(f.accountId !== opened.accountId && { accountId: f.accountId }) } : null;
  const changed = !!changes && Object.keys(changes).length > 0;
  // A payment's category, and what a save makes of a stored one. What is stored speaks for this account alone: moved to another, the
  // payment has the category any new one there has.
  const nameOf = (c: Choice) => (c.kind === 'income' ? 'Unallocated' : (c.kind === 'category' && data && sideName(data, c)) || '');
  const here = opened && f.accountId === opened.accountId ? opened : undefined;
  const fixed = fixedCategoryText(transfer ?? undefined, here, nameOf), note = fixedCategoryNote(transfer ?? undefined, here, nameOf);
  const into = f.lines ? f.lines.map(named).join(' and ') : name;
  const save = async () => {
    if (!ready || busy) return;
    const b = api.forBudget(budget.id);
    if (!opened) {
      if (await send(async () => {
        const r = await b.createTransaction(createBody(f.accountId, entry()));
        const other = accounts.find((a) => a.id === transfer?.accountId)?.name;
        if (transfer) return { words: `${formatMoney(cents)} ${transfer.payment ? 'paid' : 'moved'} ${f.in ? 'from' : 'to'} ${other}`, stepId: r.undoStepId };
        return { words: f.in ? `${formatMoney(cents)} added to ${into}` : `${formatMoney(cents)} taken from ${into}`, stepId: r.undoStepId };
      })) onClose();
      return;
    }
    if (!changed && !waits && !note) return onClose(); // with a note, any write gives the category it names
    if (await send(async () => {
      const r = await b.updateTransaction(opened.id, { ...changes, ...(waits && { approveIfReady: true }) });
      const rule = r.ruleMade ? ` ${PAYEE_RULE_TEXT.made(r.ruleMade.text, r.ruleMade.payeeName)}` : '';
      const learned = r.paymentLearned ? ` ${PAYMENT_LEARNED(r.paymentLearned.payeeName, r.paymentLearned.accountName)}` : '';
      return { words: saidOf(waits, changed, !!r.approvedNow, who(opened, accounts)) + rule + learned, stepId: r.undoStepId };
    }, [opened.id])) onClose();
  };
  const remove = async () => {
    if (!opened || busy) return;
    if (await send(async () => ({ words: `${opened.payeeName || opened.transferAccountId ? who(opened, accounts) : 'Transaction'} deleted`, stepId: (await api.forBudget(budget.id).deleteTransaction(opened.id)).undoStepId }), [opened.id])) onClose();
  };

  /**
   * The payee's first category fills a box the person has not chosen in; never income on a card, which takes none. A loan's own row
   * has no box to fill, so it gets none it did not have.
   */
  const choosePayee = (text: string) => {
    const first = plainRowTakesNoCategory(account?.group) ? opened && sideOf(opened) : data && usedWith(payees.find((p) => p.name === text), account).find((x) => sideName(data, x));
    back({ payee: text, transfer: null, ...((!f.chosen || f.transfer) && { side: first ?? null, chosen: false }) });
  };
  /** A transfer has no payee and no split, and only one with a tracking account keeps a category the person chose. */
  const chooseTransfer = (o: TransferTarget) => {
    const kept = choosesCategory(o) && f.chosen && !f.lines && !!f.side;
    back({ transfer: o.accountId, payee: '', lines: null, side: kept ? f.side : null, chosen: kept });
  };
  const chooseAccount = (a: Account) => back({ accountId: a.id, ...(a.group !== 'cash' && f.side?.id === null && { side: null }) });

  const others = offered.map((o) => ({ name: calledAs(o), cents: accounts.find((a) => a.id === o.accountId)?.balanceCents ?? 0, pick: () => chooseTransfer(o) }));
  if (page === 'transfer') {
    return (
      <Sheet title="Transfer or payment" onClose={() => setPage('form')}>
        <ScrollView style={{ flexShrink: 1 }} contentContainerStyle={{ paddingBottom: 16 }}>
          <Rows>{others.map((o, i) => <Row key={o.name + i} first={i === 0} name={o.name} right={<T>{formatMoney(o.cents)}</T>} onPress={o.pick} />)}</Rows>
        </ScrollView>
      </Sheet>
    );
  }
  // A stored transfer becomes an ordinary transaction only by a payee there already is, as the server has it.
  if (page === 'payee') return <PayeeSheet others={others} onTransfer={() => setPage('transfer')} mayAdd={!opened || !isWholeTransfer(opened)} payees={payees} known={!!payeesRead.data} failed={payeesRead.isError ? errorText(payeesRead.error, CANT_REACH) : ''} onPick={choosePayee} onClose={() => setPage('form')} />;
  if (page === 'date') return <DateSheet value={f.date} onPick={(date) => back({ date })} onClose={() => setPage('form')} />;
  if (page === 'account') {
    return (
      <Sheet title="Account" onClose={() => setPage('form')}>
        <ScrollView style={{ flexShrink: 1 }} contentContainerStyle={{ paddingBottom: 16 }}>
          <Rows>{accounts.filter((a) => (spendable(a) || a.id === opened?.accountId) && a.id !== f.transfer).map((a, i) => <Row key={a.id} first={i === 0} name={a.name} right={<T>{formatMoney(a.balanceCents)}</T>} onPress={() => chooseAccount(a)} />)}</Rows>
        </ScrollView>
      </Sheet>
    );
  }
  if (page === 'category' && data) {
    return <PickSheet data={data} title="Category" spending unallocated={income} suggested={usedWith(payees.find((p) => p.name === f.payee.trim()), account)} onPick={(side) => back({ side, chosen: true, lines: null })} onClose={() => setPage('form')} onSplit={locked || transfer ? undefined : cents > 0 ? () => setPage('split') : null} />;
  }
  if (page === 'split' && data) {
    return <SplitSheet title={f.payee.trim() ? `Split ${f.payee.trim()}` : 'Split'} total={cents} way={f.in ? 'in' : 'out'} data={data} start={f.lines ?? startSplit(f.side?.id ?? null)} suggested={usedWith(payees.find((p) => p.name === f.payee.trim()), account)}
      onDone={(to) => back(Array.isArray(to) ? { lines: to, side: null, chosen: true } : { lines: null, side: to ? { id: to } : null, chosen: !!to })} onClose={() => setPage('form')} />;
  }

  const paidFrom = fixed && data && transfer?.fixedCategoryId ? categoryOf(data, { id: transfer.fixedCategoryId }) : undefined;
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
            <Pressable key={words} accessibilityRole="radio" {...stateOf({ checked: f.in === way, disabled: busy })} disabled={busy} onPress={() => set({ in: way })} style={[s.way, f.in === way && s.wayOn]}>
              <T face={f.in === way ? 'bold' : 'medium'} color={f.in === way ? C.ink : C.muted}>{words}</T>
            </Pressable>
          ))}
        </View>
      )}
      {opened && !locked
        ? <Pressable accessibilityRole="button" accessibilityLabel={`Amount, ${amountShown(f.text)}, ${f.in ? 'money in' : 'money out'}`} {...stateOf({ expanded: typing, disabled: busy })} disabled={busy} onPress={() => { Keyboard.dismiss(); setTyping(!typing); }}><Amount text={f.text} way={f.in ? 'in' : 'out'} signed={!typing} /></Pressable>
        : <Amount text={f.text} way={f.in ? 'in' : 'out'} signed={locked} />}
      <ScrollView style={{ flex: 1 }} keyboardShouldPersistTaps="handled">
        {/* A tracking account holds nothing but transfers here, so its side is offered no payee. */}
        {field('Payee', transfer ? calledAs(transfer) : f.payee || (locked ? 'No payee' : ''), account?.group === 'tracking' ? 'transfer' : 'payee', locked)}
        {fixed ? (
          <View accessible accessibilityLabel={['Category', fixed, paidFrom?.name === fixed ? `${formatMoney(paidFrom.figures.availableCents)} available` : '', note ?? ''].filter(Boolean).join(', ')} style={s.field}>
            <T color={C.muted} style={s.label}>Category</T>
            <View style={s.fixed}>
              <T face="bold" color={C.muted}>{fixed}</T>
              {paidFrom?.name === fixed && <T size={14} color={C.muted}>{`${formatMoney(paidFrom.figures.availableCents)} available`}</T>}
              {note ? <T size={14}>{note}</T> : null}
            </View>
          </View>
        ) : null}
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

/**
 * `known` is false until the payees have been read: a new one is offered only once it is certain none has the name. `others`: the
 * accounts money may go to or come from, behind one line at the top until something is searched for, so the payees stay near. Those
 * found come before a new payee, and one named exactly is never offered as one: both would read the same.
 */
function PayeeSheet({ others, onTransfer, mayAdd, payees, known, failed, onPick, onClose }: { others: { name: string; pick: () => void }[]; onTransfer: () => void; mayAdd: boolean; payees: Payee[]; known: boolean; failed: string; onPick: (name: string) => void; onClose: () => void }) {
  const [search, setSearch] = useState('');
  const typed = search.trim(), q = typed.toLocaleLowerCase();
  const hits = payees.filter((p) => p.name.toLocaleLowerCase().includes(q)).slice(0, 60);
  const accounts = q ? others.filter((o) => o.name.toLocaleLowerCase().includes(q)) : [];
  const fresh = mayAdd && known && typed && !looksLikeTransfer(typed) && ![...payees, ...others].some((x) => x.name.toLocaleLowerCase() === q);
  return (
    <Sheet title="Payee" onClose={onClose} size="tall">
      <TextInput value={search} onChangeText={setSearch} placeholder="Search or add" placeholderTextColor={C.muted} accessibilityLabel="Search payees" autoCorrect={false} autoFocus style={s.search} />
      <ScrollView keyboardShouldPersistTaps="handled" contentContainerStyle={{ paddingBottom: 20 }}>
        {!q && others.length > 0 && <Row first name="Transfer or payment" right={<Icon name="right" size={16} />} onPress={onTransfer} />}
        {accounts.map((o, i) => <Row key={o.name + i} first={i === 0} name={o.name} onPress={o.pick} />)}
        {fresh ? <Row first={!accounts.length} name={`Add “${typed}”`} right={<Icon name="plus" size={20} color={C.now} />} onPress={() => onPick(typed)} /> : null}
        {hits.map((p, i) => <Row key={p.id} first={i === 0 && !fresh && !accounts.length && (!!q || !others.length)} name={p.name} onPress={() => onPick(p.name)} />)}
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
  fixed: { flex: 1, paddingVertical: 8 },
  note: { flex: 1, minHeight: 46, padding: 0, fontFamily: F.body, fontSize: 16, color: C.ink },
  remove: { minHeight: 50, justifyContent: 'center', paddingHorizontal: 16, borderTopWidth: 1, borderColor: C.line },
  foot: { padding: 16, borderTopWidth: 1, borderColor: C.line },
  foot2: { padding: 10, paddingTop: 8, backgroundColor: C.paper },
  search: { marginHorizontal: 16, marginTop: 4, marginBottom: 8, minHeight: 48, borderWidth: 1, borderColor: C.edge, borderRadius: 12, paddingHorizontal: 14, fontFamily: F.body, fontSize: 16, color: C.ink },
});
