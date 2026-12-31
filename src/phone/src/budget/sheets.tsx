import { useState } from 'react';
import { Pressable, ScrollView, StyleSheet, TextInput, View } from 'react-native';
import type { BudgetCategory, BudgetMonth } from '../../../web/src/api/types';
import { findCategory, isSnoozed, maySnooze, visibleGroups } from '../../../web/src/budget/logic';
import { fundAnswerMessage, fundChoicesFor, fundSources, untilPayMessage, type FundKey, type FundPick } from '../../../web/src/budget/fundChoices';
import { snoozeNote } from '../../../web/src/budget/text';
import { SNOOZE_TEXT } from '../../../web/src/labels';
import { centsToEntry, formatMoney } from '../../../web/src/money';
import { dayText } from '../../../web/src/dates';
import { amountOf, pressSum, sumCents, sumSaid, sumShown, type Key, type Op, type Sum } from '../amount';
import { STILL_SAVING, useCategoryTransactions, useSigned, useWrite } from '../data';
import { Amount, Keypad, Keys, useShort } from '../ui/Keypad';
import { Button, Heading, Icon, Pill, Row, Rows, stateOf, T } from '../ui/parts';
import { Sheet, usePageHeight } from '../ui/Sheet';
import { C, F } from '../ui/theme';
import { categoryOf, pickGroups, sideCents, sideName, UNALLOCATED, type Side } from './sides';
import { monthBeside, underName } from './words';

export const Problem = ({ text }: { text: string }) => (text ? <T color={C.over} accessibilityRole="alert" style={s.problem}>{text}</T> : null);

// ---------- a category ----------

/** Below this height (a phone on its side, on the web) the keys scroll with the rest, or nothing would be left over them. */
const LOW = 480;

/**
 * A category opens on its allocation (owner, 1 January 2027), as a figure on the website does. What is typed (`sum`) belongs to
 * the page, so it is there on coming back from the transactions. The figures follow what is typed: the server's own, with the
 * change still to be saved. The stored allocation is followed until a key is pressed; from then on what is typed stands, a sum on
 * the figure it was started on, and Save sends what is on screen, which is a whole allocation and never a difference.
 */
export function AllocationCard({ data, category: c, sum: typed, onChange, onClose, onMove, onRecent }: {
  data: BudgetMonth; category: BudgetCategory; sum: Sum | null; onChange: (sum: Sum | null) => void; onClose: () => void; onMove: () => void; onRecent: () => void;
}) {
  const { api, mayEdit, month: own, saving } = useSigned();
  const { send, busy, problem } = useWrite(data.budgetId);
  const short = useShort(), low = usePageHeight() < LOW;
  const f = c.figures, month = monthBeside(data.month, own), snoozed = isSnoozed(c);
  const sum = mayEdit ? typed : null; // someone who may no longer edit sees what is stored, not what was never saved
  const to = sumCents(sum, f.allocatedCents), change = to - f.allocatedCents;
  const waits = saving && !busy, off = saving || busy; // another change is on its way, or this one
  const budget = api.forBudget(data.budgetId);
  const set = async (cents: number, words: string) => {
    const ok = await send(async () => {
      const now = await budget.setAllocation(data.month, c.id, cents, 'month', 'now');
      return { month: now, stepId: now.undoStepId, words };
    });
    if (ok) onClose();
  };
  /** No undo step: it moves no money (docs/SPEC.md 4.47). Its Undo ends it, and ending it here leaves the card to say so. */
  const snooze = async (on: boolean) => {
    const ask = (it: boolean) => budget.snoozeNeed(data.month, c.id, it, 'month', 'now');
    const ok = await send(async () => ({ month: await ask(on), stepId: null, words: on ? SNOOZE_TEXT.snoozed(c.name, month) : null, undo: () => ask(false) }));
    if (ok && on) onClose();
  };
  const fact = (name: string, cents: number, moved: number, first = false) => (
    <View style={[s.fact, short && { paddingVertical: 7 }, !first && s.factLine]}>
      <T size={14} color={C.muted} numberOfLines={1} adjustsFontSizeToFit>{name}</T>
      <T face="bold" color={cents + moved < 0 ? C.over : moved ? C.now : C.ink} numberOfLines={1} adjustsFontSizeToFit>{formatMoney(cents + moved)}</T>
    </View>
  );
  const link = (label: string, onPress: () => void, held: boolean, second = false) => (
    <Pressable accessibilityRole="button" disabled={held} {...stateOf({ disabled: held })} onPress={onPress} style={({ pressed }) => [s.link, second && s.linkLine, (held || pressed) && { opacity: 0.5 }]}><T face="bold" color={C.now}>{label}</T></Pressable>
  );
  const fund = f.underfundedCents > 0 ? c.funding : null;
  const mayRest = maySnooze(data, c);
  const press = (key: Key | Op) => onChange(pressSum(sum, f.allocatedCents, key));
  const keys = mayEdit && <Keys off={off} op={sum?.op ?? null} onKey={press} onOp={press} />;
  return (
    <Sheet title={c.name} sub={underName(data, c)} onClose={onClose} size="most">
      <ScrollView testID="over-keys" style={{ flexGrow: 0, flexShrink: 1 }}>
        <View style={[s.big, short && { paddingTop: 0, paddingBottom: 6 }]}>
          <T color={C.muted} accessibilityLabel={sumSaid(sum) ?? undefined} numberOfLines={1} adjustsFontSizeToFit>{sumShown(sum) ?? `Allocated in ${month}`}</T>
          <T testID="allocation" face="display" size={short ? 40 : 50} color={to < 0 ? C.over : C.ink} accessibilityLiveRegion="polite" adjustsFontSizeToFit numberOfLines={1} maxFontSizeMultiplier={1}>{formatMoney(to)}</T>
        </View>
        <Problem text={problem} />
        {mayEdit && waits && <T color={C.muted} accessibilityLiveRegion="polite" style={s.problem}>{STILL_SAVING}</T>}
        <View style={s.facts}>{fact('Needed', f.monthNeededCents, 0, true)}{fact('Available', f.availableCents, change)}{fact('Unallocated', data.unallocatedCents, -change)}</View>
        {mayEdit && (fund || mayRest) && (
          <View style={s.ask}>
            {snoozed ? <T color={C.muted} style={{ flex: 1, alignSelf: 'center' }}>{[`${SNOOZE_TEXT.status(month)}.`, snoozeNote(c, data.month)].filter(Boolean).join(' ')}</T>
              : fund && <Button label={`Fund ${formatMoney(f.underfundedCents)} needed`} off={waits} busy={busy} style={s.askFirst} onPress={() => void set(fund.toNeededCents, `${formatMoney(f.underfundedCents)} added to ${c.name}`)} />}
            {mayRest && <Button ghost label={snoozed ? SNOOZE_TEXT.unsnooze : SNOOZE_TEXT.snooze} off={waits} busy={busy} style={s.askButton} onPress={() => void snooze(!snoozed)} />}
          </View>
        )}
        <View style={s.more}>{mayEdit && link('Move money', onMove, off)}{link('Transactions', onRecent, busy, mayEdit)}</View>
        {low && keys}
      </ScrollView>
      {!low && keys}
      {mayEdit && <View style={s.foot}><Button label="Save" off={!change || waits} busy={busy} onPress={() => void set(to, `${formatMoney(to)} allocated to ${c.name}`)} /></View>}
    </Sheet>
  );
}

/** A category's latest transactions, over its card. One height for every category, and only they scroll (owner, 20 December 2026). */
export function RecentSheet({ category: c, onClose }: { category: BudgetCategory; onClose: () => void }) {
  const recent = useCategoryTransactions(c.id);
  return (
    <Sheet title={c.name} onClose={onClose} size="card">
      <T face="display" size={15} accessibilityRole="header" style={s.recent}>Recent</T>
      <ScrollView style={{ flex: 1 }} contentContainerStyle={{ paddingVertical: 4 }}>
        {recent.data?.map((t) => (
          <View key={t.id} style={s.line}>
            <View style={{ flex: 1 }}><T numberOfLines={1}>{t.payeeName ?? 'No payee'}</T><T size={14} color={C.muted}>{dayText(t.date)}</T></View>
            <T>{formatMoney(t.amountCents)}</T>
          </View>
        ))}
        {recent.data?.length === 0 && <T color={C.muted} style={s.line}>No transactions yet</T>}
        {!recent.data && recent.isError && <T color={C.muted} style={s.line}>Couldn't read its transactions.</T>}
      </ScrollView>
    </Sheet>
  );
}

// ---------- moving money ----------

type Ends = { from: Side | null; to: Side | null };
/** `typed`: what the person typed, or null while the amount is the one filled in, which is never kept (`amountText`). */
export interface Move extends Ends { title: string; typed: string | null }
export const moveOf = (title: string, ends: Ends): Move => ({ title, ...ends, typed: null });
/** A move with its ends changed: a typed amount stays, and one taken off again gives way to the amount filled in. */
export const withEnds = (move: Move, ends: Partial<Ends>): Move => ({ ...move, ...ends, typed: move.typed || null });
/**
 * The amount of a move (owner, 31 December 2026): what was typed, or what the category the money goes to is overspent by on the
 * figures on screen, whatever the other end holds. Worked out on every render, so an overspend covered meanwhile is not covered twice.
 */
function amountText(data: BudgetMonth, move: Move): string {
  if (move.typed !== null) return move.typed;
  const short = move.to && move.to.id !== null ? -sideCents(data, move.to) : 0;
  return short > 0 ? centsToEntry(short) : '';
}

export function MoveSheet({ data, move, onChange, onPick, onClose }: { data: BudgetMonth; move: Move; onChange: (m: Move) => void; onPick: (end: 'from' | 'to') => void; onClose: () => void }) {
  const { api, month } = useSigned();
  const { send, busy, problem } = useWrite(data.budgetId);
  const text = amountText(data, move), cents = amountOf(text);
  const { from, to } = move;
  const names = { from: from && sideName(data, from), to: to && sideName(data, to) };
  const ready = cents > 0 && from && to && names.from && names.to;
  const go = async () => {
    if (!ready) return;
    const ok = await send(async () => {
      const month = await api.forBudget(data.budgetId).moveMoney(data.month, { fromCategoryId: from.id, toCategoryId: to.id, amountCents: cents }, 'month', 'now');
      return { month, stepId: month.undoStepId, words: `Moved ${formatMoney(cents)} from ${names.from} to ${names.to}` };
    });
    if (ok) onClose();
  };
  const end = (which: 'from' | 'to') => {
    const side = move[which], name = names[which];
    const held = side ? sideCents(data, side) : 0;
    return (
      <Pressable accessibilityRole="button" accessibilityState={{ disabled: busy }} disabled={busy} accessibilityLabel={`${which === 'from' ? 'From' : 'To'} ${name ? `${name}, ${formatMoney(held)} available` : 'choose a category'}`} onPress={() => onPick(which)} style={[s.end, which === 'to' && s.endLine]}>
        <T color={C.muted} style={{ width: 46 }}>{which === 'from' ? 'From' : 'To'}</T>
        <T face="bold" color={name ? C.ink : C.now} numberOfLines={1} style={{ flex: 1 }}>{name ?? 'Choose a category'}</T>
        {name ? <T face={held < 0 ? 'bold' : 'body'} color={held < 0 ? C.over : C.muted}>{formatMoney(held)}</T> : <Icon name="right" size={16} />}
      </Pressable>
    );
  };
  return (
    <Sheet title={data.month === month ? move.title : `${move.title} in ${monthBeside(data.month, month)}`} onClose={onClose}>
      <ScrollView style={{ flexShrink: 1 }} keyboardShouldPersistTaps="handled"><View style={busy && { opacity: 0.6 }}>
      <View style={s.flow}>
        <View style={{ flex: 1 }}>{end('from')}{end('to')}</View>
        <Pressable accessibilityRole="button" accessibilityState={{ disabled: busy }} disabled={busy} accessibilityLabel="Swap From and To" onPress={() => onChange(withEnds(move, { from: to, to: from }))} style={({ pressed }) => [s.swap, pressed && { backgroundColor: C.nowBg }]}><Icon name="swap" size={26} color={C.now} /></Pressable>
      </View>
      <Amount text={text} />
      <Problem text={problem} />
      <Keypad off={busy} stored={move.typed === null} text={text} onChange={(typed) => onChange({ ...move, typed })} />
      </View></ScrollView>
      <View style={s.foot}><Button label={cents ? `Move ${formatMoney(cents)}` : 'Move'} off={!ready} busy={busy} onPress={() => void go()} /></View>
    </Sheet>
  );
}

/**
 * The categories to choose from. For a move, everything but the other end (`not`). For a transaction (`spending`), the
 * categories spending may go to, the payee's own first (`suggested`), with Unallocated only where income may go.
 */
export function PickSheet({ data, title, not = null, spending = false, suggested = [], unallocated: offered = true, onPick, onClose, onSplit }: {
  data: BudgetMonth; title: string; not?: Side | null; spending?: boolean; suggested?: Side[]; unallocated?: boolean; /** Splitting is offered at the top; null while there is no amount to split. */ onSplit?: (() => void) | null; onPick: (side: Side) => void; onClose: () => void;
}) {
  const [search, setSearch] = useState('');
  const q = search.trim().toLocaleLowerCase();
  const groups = pickGroups(data, not?.id ?? null, search, spending);
  const unallocated = offered && not?.id !== null && 'unallocated'.includes(q);
  const first = q ? [] : suggested.filter((x) => sideName(data, x));
  const held = <T face="bold" color={data.unallocatedCents < 0 ? C.over : C.ink}>{formatMoney(data.unallocatedCents)}</T>;
  return (
    <Sheet title={title} onClose={onClose} size="tall">
      <TextInput value={search} onChangeText={setSearch} placeholder="Search" placeholderTextColor={C.muted} accessibilityLabel="Search" autoCorrect={false} style={s.search} />
      <ScrollView keyboardShouldPersistTaps="handled" contentContainerStyle={{ paddingBottom: 20 }}>
        {onSplit !== undefined && !q && <Row first name="Split between categories" sub={onSplit ? undefined : 'Enter the amount first'} right={onSplit ? <Icon name="right" size={16} /> : undefined} onPress={onSplit ?? undefined} />}
        {first.length > 0 && (
          <View><Heading>Suggested</Heading><Rows>{first.map((x, i) => { const c = categoryOf(data, x); return <Row key={x.id ?? 'un'} first={i === 0} name={sideName(data, x)!} right={c ? <Pill category={c} /> : held} onPress={() => onPick(x)} />; })}</Rows></View>
        )}
        {unallocated && <View style={first.length > 0 && { marginTop: 20, borderTopWidth: 1, borderColor: C.line }}><Row first name="Unallocated" right={held} onPress={() => onPick(UNALLOCATED)} /></View>}
        {groups.map((g) => (
          <View key={g.key}>
            <Heading>{g.name}</Heading>
            <Rows>{g.rows.map((c, i) => <Row key={c.id} first={i === 0} name={c.name} right={<Pill category={c} />} onPress={() => onPick({ id: c.id })} />)}</Rows>
          </View>
        ))}
        {!groups.length && !unallocated && <T color={C.muted} style={s.line}>Nothing matches</T>}
      </ScrollView>
    </Sheet>
  );
}

// ---------- funding ----------

export type FundKind = 'pay' | 'month';
const totalOf = (data: BudgetMonth, kind: FundKind) => (kind === 'pay' ? data.fund.untilPay?.totalCents ?? 0 : data.fund.underfundedCents);
const coveredOf = (data: BudgetMonth, kind: FundKind) => (kind === 'pay' ? data.fund.untilPay?.fromUnallocatedCents ?? 0 : data.fund.fromUnallocatedCents);

/** Sends either funding. Every figure and every word about it is the server's answer (docs/SPEC.md 4.6, 4.9). */
function useFund(data: BudgetMonth) {
  const { api } = useSigned();
  const write = useWrite(data.budgetId);
  const fund = (kind: FundKind, { belowZero, source }: FundPick) => write.send(async () => {
    const to = api.forBudget(data.budgetId);
    if (kind === 'pay') {
      const r = await to.fundUntilPay(data.month, 'now', belowZero, source?.id);
      return { month: r.month, stepId: r.undoStepId, words: untilPayMessage(r, (id) => findCategory(r.month.groups, id)?.name ?? 'a category', source?.name) };
    }
    const r = await to.fundUnderfunded(data.month, undefined, 'month', 'now', belowZero, source?.id);
    return { month: r.month, stepId: r.undoStepId, words: fundAnswerMessage(r, (id) => findCategory(r.month.groups, id)?.name ?? 'a category', source?.name) };
  });
  return { ...write, fund };
}

/** Fund until next pay, Fund underfunded, or one category. Funds at once when Unallocated covers it all; otherwise it asks. */
export function AllocateSheet({ data, onAsk, onOne, onClose }: { data: BudgetMonth; onAsk: (kind: FundKind) => void; onOne: () => void; onClose: () => void }) {
  const { fund, busy, problem } = useFund(data);
  const press = async (kind: FundKind) => {
    if (busy) return;
    if (coveredOf(data, kind) !== totalOf(data, kind)) onAsk(kind);
    else if (await fund(kind, { belowZero: false })) onClose();
  };
  const row = (kind: FundKind, name: string, sub: string, first = false) => {
    const total = totalOf(data, kind);
    return <Row first={first} name={name} sub={sub} right={<Pill category={{ figures: { availableCents: total, status: total ? 'short' : 'covered', snoozedCents: 0 }, items: [] }} />} label={`${name}, ${formatMoney(total)}, ${sub}`} onPress={total ? () => void press(kind) : undefined} />;
  };
  const pay = data.fund.untilPay;
  const { month } = useSigned();
  return (
    <Sheet title="Allocate" onClose={onClose}>
      <View style={s.top}>
        <View style={{ flex: 1 }}>
          <T face="display" size={42} color={data.unallocatedCents < 0 ? C.over : C.ink} adjustsFontSizeToFit numberOfLines={1} maxFontSizeMultiplier={1.2}>{formatMoney(data.unallocatedCents)}</T>
          <T color={C.muted}>Unallocated</T>
        </View>
      </View>
      <Problem text={problem} />
      <View style={[busy && { opacity: 0.6 }, { paddingBottom: 12 }]}>
        <Rows>
          {pay && row('pay', 'Fund until next pay', `Needed before ${dayText(pay.payDate)}`, true)}
          {row('month', 'Fund underfunded', `Everything short ${data.month === month ? 'this month' : `in ${monthBeside(data.month, month)}`}`, !pay)}
          <Row name="One category" right={<Icon name="right" size={16} />} onPress={busy ? undefined : onOne} />
        </Rows>
      </View>
    </Sheet>
  );
}

/** Where the money comes from when Unallocated does not cover it all. Below zero is only ever chosen, never the default. */
export function FundSheet({ data, kind, onClose }: { data: BudgetMonth; kind: FundKind; onClose: () => void }) {
  const { fund, busy, problem } = useFund(data);
  const { month } = useSigned();
  const covered = coveredOf(data, kind), total = totalOf(data, kind);
  const choices = fundChoicesFor(covered, fundSources({ groups: visibleGroups(data.groups) }));
  const [key, setKey] = useState<FundKey | null>(covered > 0 ? 'unallocated' : null);
  const chosen = choices.find((c) => c.key === key);
  const go = async () => { if (chosen && await fund(kind, { belowZero: chosen.belowZero, source: chosen.source })) onClose(); };
  return (
    <Sheet title={kind === 'pay' ? 'Fund until next pay' : 'Fund underfunded'} onClose={onClose}>
      <View style={s.top}><View style={{ flex: 1 }}>
        <T face="display" size={42} adjustsFontSizeToFit numberOfLines={1} maxFontSizeMultiplier={1.2}>{formatMoney(total)}</T>
        <T color={C.muted}>{kind === 'pay' && data.fund.untilPay ? `Needed before ${dayText(data.fund.untilPay.payDate)}` : monthBeside(data.month, month)}</T>
      </View></View>
      <T face="display" size={15} accessibilityRole="header" style={s.recent}>Take it from</T>
      <ScrollView style={{ flexShrink: 1 }} accessibilityRole="radiogroup">
        {choices.map((c, i) => (
          <Row key={c.key} first={i === 0} checked={c === chosen} onPress={() => setKey(c.key)}
            name={c.key === 'unallocated' ? 'Unallocated' : c.source?.fullName ?? 'All of it from Unallocated'}
            sub={c.key === 'unallocated' ? `Funds ${formatMoney(covered)}` : c.source ? `${formatMoney(c.source.spareCents)} spare` : 'Takes Unallocated below zero'}
            right={<View style={[s.dot, c === chosen && s.dotOn]} />} />
        ))}
      </ScrollView>
      <Problem text={problem} />
      <View style={s.foot}><Button label="Fund" off={!chosen} busy={busy} onPress={() => void go()} /></View>
    </Sheet>
  );
}

const s = StyleSheet.create({
  top: { flexDirection: 'row', alignItems: 'flex-end', gap: 12, paddingHorizontal: 16, paddingTop: 2, paddingBottom: 14 },
  facts: { flexDirection: 'row', borderTopWidth: 1, borderBottomWidth: 1, borderColor: C.line },
  fact: { flex: 1, paddingVertical: 11, paddingLeft: 16, paddingRight: 8 },
  factLine: { borderLeftWidth: 1, borderColor: C.line, paddingLeft: 12 },
  big: { alignItems: 'center', paddingHorizontal: 16, paddingTop: 6, paddingBottom: 12 },
  ask: { flexDirection: 'row', gap: 8, paddingHorizontal: 12, paddingVertical: 10 },
  askFirst: { flex: 1, minHeight: 48 },
  askButton: { minHeight: 48 },
  more: { flexDirection: 'row', borderTopWidth: 1, borderColor: C.line },
  link: { flex: 1, minHeight: 48, alignItems: 'center', justifyContent: 'center' },
  linkLine: { borderLeftWidth: 1, borderColor: C.line },
  recent: { paddingHorizontal: 16, paddingTop: 12, paddingBottom: 8, borderBottomWidth: 1, borderColor: C.line },
  line: { flexDirection: 'row', gap: 12, paddingHorizontal: 16, paddingVertical: 9 },
  problem: { paddingHorizontal: 16, paddingBottom: 10 },
  flow: { flexDirection: 'row', marginHorizontal: 16, marginTop: 2, borderWidth: 1, borderColor: C.line, borderRadius: 14, overflow: 'hidden' },
  end: { flexDirection: 'row', alignItems: 'center', gap: 8, minHeight: 60, paddingHorizontal: 14 },
  endLine: { borderTopWidth: 1, borderColor: C.line },
  swap: { width: 58, alignItems: 'center', justifyContent: 'center', borderLeftWidth: 1, borderColor: C.line },
  foot: { padding: 10, paddingTop: 8, backgroundColor: C.paper },
  search: { marginHorizontal: 16, marginTop: 4, marginBottom: 8, minHeight: 48, borderWidth: 1, borderColor: C.edge, borderRadius: 12, paddingHorizontal: 14, fontFamily: F.body, fontSize: 16, color: C.ink },
  dot: { width: 24, height: 24, borderRadius: 12, borderWidth: 2, borderColor: '#9fb0ac' },
  dotOn: { borderWidth: 7, borderColor: C.now },
});
