// Invented data for developing without the API. Names and figures are the
// mock-ups' (mockups/assets/common.js and txns.js); none of it is real.
import type { Account, CategoryKind, NeedMode, Schedule, ScheduledItem, Transaction, TransactionState } from '../types';

/** Thursday 10 December 2026, the day the mock-ups show. */
export const FIXTURE_TODAY = '2026-12-10';
export const FIXTURE_MONTH = '2026-12';
export const FIXTURE_UNALLOCATED = 34200;
export const FIXTURE_FUNDED_WEEKS = 6;
export const FIXTURE_WEEKS_IN_MONTH = 4;

export interface SeedLeaf {
  id: string;
  name: string;
  kind: CategoryKind;
  need: { kind: 'weekly'; perWeek: number; mode?: NeedMode } | { kind: 'monthly'; perMonth: number; mode?: NeedMode } | { kind: 'bill'; amount: number; everyMonths: number; due: string; accountId: string } | null;
  /** December figures, as in the mock-up. */
  monthNeed: number;
  allocated: number;
  spent: number;
  available: number;
  cover: number;
  dueDate?: string;
}
export interface SeedCategory { id: string; name: string; leaf?: SeedLeaf; items?: SeedLeaf[] }
export interface SeedGroup { id: string; name: string; categories: SeedCategory[] }

const bill = (id: string, name: string, amount: number, everyMonths: number, due: string, monthNeed: number, allocated: number, available: number, cover: number, accountId = 'bills', spent = 0): SeedLeaf =>
  ({ id, name, kind: 'normal', need: { kind: 'bill', amount, everyMonths, due, accountId }, monthNeed, allocated, spent, available, cover, dueDate: due });
const weekly = (id: string, name: string, perWeek: number, allocated: number, spent: number, available: number, cover: number): SeedLeaf =>
  ({ id, name, kind: 'normal', need: { kind: 'weekly', perWeek }, monthNeed: perWeek * FIXTURE_WEEKS_IN_MONTH, allocated, spent, available, cover });
const monthly = (id: string, name: string, perMonth: number, allocated: number, spent: number, available: number, cover: number): SeedLeaf =>
  ({ id, name, kind: 'normal', need: { kind: 'monthly', perMonth }, monthNeed: perMonth, allocated, spent, available, cover });
const single = (leaf: SeedLeaf): SeedCategory => ({ id: leaf.id, name: leaf.name, leaf });

export const SEED_GROUPS: SeedGroup[] = [
  { id: 'bills', name: 'Bills', categories: [
    { id: 'utilities', name: 'Utilities', items: [
      bill('power', 'Electricity', 42000, 3, '2027-01-19', 14000, 14000, 28000, 9),
      bill('gas', 'Gas', 16000, 2, '2026-12-22', 8000, 8000, 16000, 10),
      bill('water', 'Water', 31000, 3, '2027-02-08', 10334, 6000, 16332, 5),
      bill('internet', 'Internet', 8900, 1, '2026-12-18', 8900, 8900, 8900, 5, 'everyday'),
    ] },
    single(bill('rates', 'Council rates', 114000, 6, '2027-02-15', 19000, 19000, 76000, 7)),
    single(bill('insurance', 'Home and car insurance', 18600, 1, '2026-12-28', 18600, 18600, 18600, 6)),
    single(bill('streaming', 'Streaming', 2299, 1, '2026-12-14', 2299, 2299, 2299, 8, 'everyday')),
    // Paid on 9 December, so the next one is due in January.
    single(bill('phones', 'Phones', 6500, 1, '2027-01-09', 6500, 6500, 0, 4, 'everyday', 6500)),
    single(bill('rego', 'Car registration', 78000, 12, '2027-05-03', 6500, 0, 45500, 3)),
  ] },
  { id: 'living', name: 'Living', categories: [
    single(weekly('groceries', 'Groceries', 40000, 160000, 43280, 116720, 3)),
    single(weekly('fuel', 'Fuel', 7000, 28000, 9415, 18585, 3)),
    single(weekly('eating', 'Eating out', 8000, 32000, 36550, -4550, 0)),
    single(monthly('household', 'Household', 15000, 10000, 3900, 6100, 2)),
  ] },
  { id: 'debt', name: 'Loans and cards', categories: [
    single({ id: 'homeloan', name: 'Home loan repayment', kind: 'loanPayment', need: { kind: 'monthly', perMonth: 320000 }, monthNeed: 320000, allocated: 320000, spent: 0, available: 320000, cover: 6, dueDate: '2026-12-21' }),
    single({ id: 'cardpay', name: 'Credit card payment', kind: 'cardPayment', need: null, monthNeed: 0, allocated: 0, spent: 0, available: 123905, cover: 6 }),
  ] },
  { id: 'later', name: 'Later', categories: [
    single(monthly('holiday', 'Holiday', 30000, 30000, 0, 184000, 6)),
    single({ ...monthly('buffer', 'Rainy day', 20000, 20000, 0, 310000, 6), need: { kind: 'monthly', perMonth: 20000, mode: 'setAside' } }),
    single(monthly('gifts', 'Christmas and gifts', 10000, 10000, 21480, 38520, 6)),
  ] },
];

const sched = (over: Partial<Schedule>): Schedule => ({
  pattern: 'monthlyOnDay', anchor: null, everyN: 1, dayOfMonth: null, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none', ...over,
});

/** Who each bill is paid to, where the mock-up names one. */
const BILL_PAYEE: Record<string, string> = { streaming: 'Reelhouse', internet: 'Wattle Broadband', phones: 'Southern Mobile', gas: 'Evergas' };

export function seedScheduledItems(): ScheduledItem[] {
  const bills: ScheduledItem[] = SEED_GROUPS.flatMap((g) => g.categories.flatMap((c) => c.items ?? (c.leaf ? [c.leaf] : [])))
    .flatMap((l) => l.need?.kind === 'bill' ? [{
      id: 'si-' + l.id, kind: 'bill' as const, name: BILL_PAYEE[l.id] ?? l.name, amountCents: l.need.amount, categoryId: l.id, accountId: l.need.accountId,
      startDate: '2026-01-01', schedule: sched({ anchor: l.need.due.slice(0, 8) + '01', everyN: l.need.everyMonths, dayOfMonth: Number(l.need.due.slice(8, 10)) }),
      isActive: true, nextDue: l.need.due,
    }] : []);
  return [
    ...bills,
    { id: 'si-pay-jordan', kind: 'pay', name: 'Jordan', amountCents: 245000, categoryId: null, accountId: 'everyday', startDate: '2026-01-08',
      schedule: sched({ pattern: 'everyNWeeks', anchor: '2026-12-17', everyN: 2 }), isActive: true, nextDue: '2026-12-17' },
    { id: 'si-pay-alex', kind: 'pay', name: 'Alex', amountCents: 790000, categoryId: null, accountId: 'everyday', startDate: '2026-01-01',
      schedule: sched({ pattern: 'monthlyNthWeekday', anchor: '2026-01-01', nth: 'last', weekday: 'friday', offsetDays: 5 }), isActive: true, nextDue: '2026-12-30' },
  ];
}

type SeedAccount = Omit<Account, 'balanceCents' | 'clearedBalanceCents' | 'hasTransactions'> & { opening?: number; valuation?: number };

export const SEED_ACCOUNTS: SeedAccount[] = [
  { id: 'everyday', name: 'Everyday', group: 'cash', trackingKind: null, isClosed: false, paymentCategoryId: null, lastReconciledAt: '2026-11-30T17:00:00', loan: null },
  { id: 'bills', name: 'Bills account', group: 'cash', trackingKind: null, isClosed: false, paymentCategoryId: null, lastReconciledAt: '2026-11-30T17:00:00', loan: null, opening: 295000 },
  { id: 'offset', name: 'Offset', group: 'cash', trackingKind: null, isClosed: false, paymentCategoryId: null, lastReconciledAt: '2026-11-30T17:00:00', loan: null, opening: 2150000 },
  { id: 'card', name: 'Credit card', group: 'credit', trackingKind: null, isClosed: false, paymentCategoryId: 'cardpay', lastReconciledAt: '2026-11-30T17:00:00', loan: null, opening: -128455 },
  { id: 'mortgage', name: 'Home loan', group: 'loan', trackingKind: null, isClosed: false, paymentCategoryId: 'homeloan', lastReconciledAt: null, opening: -41230000,
    loan: { rateBasisPoints: 550, repaymentCents: 320000, frequency: 'monthly', nextDue: '2026-12-21', offsetAccountId: 'offset' } },
  { id: 'super-a', name: 'Super, Alex', group: 'tracking', trackingKind: 'super', isClosed: false, paymentCategoryId: null, lastReconciledAt: null, loan: null, valuation: 8420000 },
  { id: 'super-j', name: 'Super, Jordan', group: 'tracking', trackingKind: 'super', isClosed: false, paymentCategoryId: null, lastReconciledAt: null, loan: null, valuation: 6175000 },
  { id: 'home', name: 'Home, valuation', group: 'tracking', trackingKind: 'property', isClosed: false, paymentCategoryId: null, lastReconciledAt: null, loan: null, valuation: 78000000 },
  { id: 'oldsave', name: 'Old savings', group: 'cash', trackingKind: null, isClosed: true, paymentCategoryId: null, lastReconciledAt: null, loan: null, opening: 0 },
];

export type SeedTransaction = Omit<Transaction, 'runningBalanceCents'>;

let n = 0;
const t = (accountId: string, date: string, payeeName: string | null, amountCents: number, state: TransactionState, over: Partial<SeedTransaction> = {}): SeedTransaction => ({
  id: `t${++n}`, accountId, date, amountCents, payeeId: null, payeeName, categoryId: null, categoryName: null, memo: '', state,
  needsApproval: false, isIncome: false, isStartingBalance: false, transferAccountId: null, splits: [],
  scheduledItemId: null, scheduledDate: null, expectedAmountCents: null, ...over,
});
const c = (id: string, name: string) => ({ categoryId: id, categoryName: name });

export function seedTransactions(): SeedTransaction[] {
  n = 0;
  const everyday: SeedTransaction[] = [
    t('everyday', '2026-11-01', 'Starting balance', 124935, 'reconciled', { isStartingBalance: true }),
    t('everyday', '2026-11-27', 'Harvest Lane Grocer', -18420, 'reconciled', c('groceries', 'Groceries')),
    t('everyday', '2026-11-30', null, -60000, 'reconciled', { transferAccountId: 'bills' }),
    t('everyday', '2026-12-02', 'Pay, Alex', 790000, 'cleared', { isIncome: true, scheduledItemId: 'si-pay-alex', scheduledDate: '2026-12-02', expectedAmountCents: 790000 }),
    t('everyday', '2026-12-02', null, -500000, 'cleared', { transferAccountId: 'offset' }),
    t('everyday', '2026-12-03', 'Pay, Jordan', 245000, 'cleared', { isIncome: true, scheduledItemId: 'si-pay-jordan', scheduledDate: '2026-12-03', expectedAmountCents: 245000 }),
    t('everyday', '2026-12-04', 'Saltbush Kitchen', -14200, 'cleared', c('eating', 'Eating out')),
    t('everyday', '2026-12-05', 'Harvest Lane Grocer', -25740, 'cleared', {
      splits: [
        { id: 's1', categoryId: 'groceries', categoryName: 'Groceries', amountCents: -21840, memo: '' },
        { id: 's2', categoryId: 'household', categoryName: 'Household', amountCents: -3900, memo: '' },
      ],
    }),
    t('everyday', '2026-12-06', 'Pier Fish and Chips', -5850, 'cleared', c('eating', 'Eating out')),
    t('everyday', '2026-12-07', 'Coastline Fuel', -9415, 'cleared', c('fuel', 'Fuel')),
    t('everyday', '2026-12-08', 'Corner Fruit Shop', -3460, 'uncleared', c('groceries', 'Groceries')),
    t('everyday', '2026-12-09', 'Southern Mobile', -6500, 'uncleared', { ...c('phones', 'Phones'), scheduledItemId: 'si-phones', scheduledDate: '2026-12-09', expectedAmountCents: -6500 }),
    t('everyday', '2026-12-09', 'Harvest Lane Grocer', -16730, 'uncleared', { needsApproval: true }),
    t('everyday', '2026-12-10', 'EFTPOS 4471 Bayside News', -1250, 'uncleared', { needsApproval: true }),
    t('everyday', '2026-12-10', 'Evergas', -17130, 'uncleared', { ...c('gas', 'Gas'), needsApproval: true }),
  ];
  const openings = SEED_ACCOUNTS.filter((a) => a.opening !== undefined)
    .map((a) => t(a.id, '2026-11-01', 'Starting balance', a.opening ?? 0, 'reconciled', { isStartingBalance: true }));
  return [...everyday, ...openings];
}
