// Invented data for developing without the API. Names and figures are the
// mock-ups' (mockups/assets/common.js and txns.js); none of it is real.
import type { FixtureAverages } from './wholeBudget';
import type { Account, CategoryChoice, CategoryKind, PayeeRuleKind, LoanRateRequest, LoanTerms, NeedMode, Priority, Schedule, ScheduledItem, Transaction, TransactionState, Weekday } from '../types';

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
  need: { kind: 'weekly'; perWeek: number; mode?: NeedMode } | { kind: 'fortnightly'; perFortnight: number; mode?: NeedMode } | { kind: 'monthly'; perMonth: number; mode?: NeedMode } | { kind: 'bill'; amount: number; everyMonths: number; due: string } | null;
  /** December figures, as in the mock-up. */
  monthNeed: number;
  allocated: number;
  spent: number;
  available: number;
  cover: number;
  dueDate?: string;
}
export interface SeedCategory { id: string; name: string; leaf?: SeedLeaf; items?: SeedLeaf[] }
/** `systemKind`: the card or loan payment group (never deleted), as the server's `CategoryGroup.SystemKind`. */
export interface SeedGroup { id: string; name: string; categories: SeedCategory[]; systemKind?: 'cardPayments' | 'loanPayments' }

const bill = (id: string, name: string, amount: number, everyMonths: number, due: string, monthNeed: number, allocated: number, available: number, cover: number, spent = 0): SeedLeaf =>
  ({ id, name, kind: 'normal', need: { kind: 'bill', amount, everyMonths, due }, monthNeed, allocated, spent, available, cover, dueDate: due });
const weekly = (id: string, name: string, perWeek: number, allocated: number, spent: number, available: number, cover: number): SeedLeaf =>
  ({ id, name, kind: 'normal', need: { kind: 'weekly', perWeek }, monthNeed: perWeek * FIXTURE_WEEKS_IN_MONTH, allocated, spent, available, cover });
const monthly = (id: string, name: string, perMonth: number, allocated: number, spent: number, available: number, cover: number): SeedLeaf =>
  ({ id, name, kind: 'normal', need: { kind: 'monthly', perMonth }, monthNeed: perMonth, allocated, spent, available, cover });
const single = (leaf: SeedLeaf): SeedCategory => ({ id: leaf.id, name: leaf.name, leaf });

/** The household's categories, made on each call: a function, so a production build drops them with the rest of the fixtures. */
const seedGroups = (): SeedGroup[] => [
  { id: 'bills', name: 'Bills', categories: [
    { id: 'utilities', name: 'Utilities', items: [
      bill('power', 'Electricity', 42000, 3, '2027-01-19', 14000, 14000, 28000, 9),
      bill('gas', 'Gas', 16000, 2, '2026-12-22', 8000, 8000, 16000, 10),
      bill('water', 'Water', 31000, 3, '2027-02-08', 10334, 6000, 16332, 5),
      bill('internet', 'Internet', 8900, 1, '2026-12-18', 8900, 8900, 8900, 5),
    ] },
    single(bill('rates', 'Council rates', 114000, 6, '2027-02-15', 19000, 19000, 76000, 7)),
    single(bill('insurance', 'Home and car insurance', 18600, 1, '2026-12-28', 18600, 18600, 18600, 6)),
    single(bill('streaming', 'Streaming', 2299, 1, '2026-12-14', 2299, 2299, 2299, 8)),
    // Paid on 9 December, so the next one is due in January.
    single(bill('phones', 'Phones', 6500, 1, '2027-01-09', 6500, 6500, 0, 4, 6500)),
    single(bill('rego', 'Car registration', 78000, 12, '2027-05-03', 6500, 0, 45500, 3)),
  ] },
  { id: 'living', name: 'Living', categories: [
    single(weekly('groceries', 'Groceries', 40000, 160000, 43280, 116720, 3)),
    single(weekly('fuel', 'Fuel', 7000, 28000, 9415, 18585, 3)),
    single(weekly('eating', 'Eating out', 8000, 32000, 36550, -4550, 0)),
    single(monthly('household', 'Household', 15000, 10000, 3900, 6100, 2)),
    // A fortnightly need, so the monthly buffer counts both kinds (SPEC 2.2): 120.00 a fortnight is 240.00 in December.
    single({ id: 'cleaner', name: 'Cleaner', kind: 'normal', need: { kind: 'fortnightly', perFortnight: 12000 }, monthNeed: 24000, allocated: 24000, spent: 12000, available: 12000, cover: 3 }),
  ] },
  // A payment group per kind, as the server keeps them (PaymentCategories.CreateForAsync, found by SystemKind).
  { id: 'debt', name: 'Loans', systemKind: 'loanPayments', categories: [
    single({ id: 'homeloan', name: 'Home loan repayment', kind: 'loanPayment', need: { kind: 'monthly', perMonth: 320000 }, monthNeed: 320000, allocated: 320000, spent: 0, available: 320000, cover: 6, dueDate: '2026-12-21' }),
  ] },
  { id: 'cards', name: 'Cards', systemKind: 'cardPayments', categories: [
    single({ id: 'cardpay', name: 'Credit card payment', kind: 'cardPayment', need: null, monthNeed: 0, allocated: 0, spent: 0, available: 123905, cover: 6 }),
  ] },
  { id: 'later', name: 'Later', categories: [
    single(monthly('holiday', 'Holiday', 30000, 30000, 0, 184000, 6)),
    single({ ...monthly('buffer', 'Rainy day', 20000, 20000, 0, 310000, 6), need: { kind: 'monthly', perMonth: 20000, mode: 'setAside' } }),
    single(monthly('gifts', 'Christmas and gifts', 10000, 10000, 21480, 38520, 6)),
    // The budget's monthly buffer (FIXTURE_BUFFER_ID): no need of its own, holding 1,700.00, nothing allocated in December.
    single({ id: 'monthly-buffer', name: 'Monthly buffer', kind: 'normal', need: null, monthNeed: 0, allocated: 0, spent: 0, available: 170000, cover: 0 }),
  ] },
];

/** The household's nominated monthly buffer (SPEC 4.9). */
export const FIXTURE_BUFFER_ID = 'monthly-buffer';

const sched = (over: Partial<Schedule>): Schedule => ({
  pattern: 'monthlyOnDay', anchor: null, everyN: 1, dayOfMonth: null, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none', ...over,
});

/** Who each bill is paid to, where the mock-up names one. */
const BILL_PAYEE: Record<string, string> = { streaming: 'Reelhouse', internet: 'Wattle Broadband', phones: 'Southern Mobile', gas: 'Evergas' };

/**
 * A need by a date stored in a shape the need window no longer builds as it is: monthly with a weekend rule (offered,
 * keeping its rule until the date or repeat changes). The trial budget's Storage unit is the other kept state.
 */
// A function, not a constant: a production build keeps a top-level call as a side effect, so its data would ship
// (AGENTS.md). The production build's fixture guard caught this one on 3 December 2026.
const storedBefore = (): Record<string, Partial<SeedScheduledItem>> => ({
  internet: { schedule: sched({ anchor: '2026-12-01', everyN: 1, dayOfMonth: 18, weekendRule: 'nextWeekday' }) },
});

/** A scheduled item as the invented server stores it; it gains its budget's id when it is handed out. */
export type SeedScheduledItem = Omit<ScheduledItem, 'budgetId'>;

export function seedScheduledItems(): SeedScheduledItem[] {
  const STORED_BEFORE = storedBefore();
  const bills: SeedScheduledItem[] = seedGroups().flatMap((g) => g.categories.flatMap((c) => c.items ?? (c.leaf ? [c.leaf] : [])))
    .flatMap((l) => l.need?.kind === 'bill' ? [{
      id: 'si-' + l.id, kind: 'bill' as const, name: BILL_PAYEE[l.id] ?? l.name, amountCents: l.need.amount, categoryId: l.id,
      startDate: '2026-01-01', schedule: sched({ anchor: l.need.due.slice(0, 8) + '01', everyN: l.need.everyMonths, dayOfMonth: Number(l.need.due.slice(8, 10)) }),
      isActive: true, mode: 'topUp' as const, nextDue: l.need.due, ...STORED_BEFORE[l.id],
    }] : []);
  return [
    ...bills,
    { id: 'si-pay-jordan', kind: 'pay', name: 'Jordan', amountCents: 245000, categoryId: null, startDate: '2026-01-08',
      schedule: sched({ pattern: 'everyNWeeks', anchor: '2026-12-17', everyN: 2 }), isActive: true, mode: null, nextDue: '2026-12-17' },
    { id: 'si-pay-alex', kind: 'pay', name: 'Alex', amountCents: 790000, categoryId: null, startDate: '2026-01-01',
      schedule: sched({ pattern: 'monthlyNthWeekday', anchor: '2026-01-01', nth: 'last', weekday: 'friday', offsetDays: 5 }), isActive: true, mode: null, nextDue: '2026-12-30' },
  ];
}

/**
 * A loan's stored terms, as the server's `LoanTerms`. `ownNextDue` is the loan's next repayment while its payment category
 * shows no need by a date (`LoanTerms.OwnNextDue`): one holder at a time, so null while a need by a date is shown.
 */
export type SeedLoan = Omit<LoanTerms, 'nextDue'> & { ownNextDue: string | null };
export type SeedAccount = Omit<Account, 'budgetId' | 'balanceCents' | 'clearedBalanceCents' | 'toApproveCents' | 'notClearedCents' | 'hasTransactions' | 'attentionCount' | 'loan' | 'bankFeed' | 'bankFeedStopped' | 'owingTodayCents'>
  & { loan: SeedLoan | null; /** A loan's rates before its current one (SPEC 4.25), oldest first. */ pastRates?: LoanRateRequest[]; opening?: number;
    /** A tracking account's valuations (SPEC 4.29), oldest first: [date, cents]. */ valuations?: [string, number][] };

export const SEED_ACCOUNTS: SeedAccount[] = [
  { id: 'everyday', name: 'Everyday', group: 'cash', trackingKind: null, isClosed: false, paymentCategoryId: null, lastReconciledAt: '2026-11-30T17:00:00', loan: null },
  { id: 'bills', name: 'Bills account', group: 'cash', trackingKind: null, isClosed: false, paymentCategoryId: null, lastReconciledAt: '2026-11-30T17:00:00', loan: null, opening: 295000 },
  { id: 'offset', name: 'Offset', group: 'cash', trackingKind: null, isClosed: false, paymentCategoryId: null, lastReconciledAt: '2026-11-30T17:00:00', loan: null, opening: 2150000 },
  { id: 'card', name: 'Credit card', group: 'credit', trackingKind: null, isClosed: false, paymentCategoryId: 'cardpay', lastReconciledAt: '2026-11-30T17:00:00', loan: null, opening: -128455 },
  { id: 'mortgage', name: 'Home loan', group: 'loan', trackingKind: null, isClosed: false, paymentCategoryId: 'homeloan', lastReconciledAt: null, opening: -41230000,
    loan: { rateBasisPoints: 550, repaymentCents: 320000, frequency: 'monthly', offsetAccountId: 'offset', ownNextDue: '2026-12-21' },
    pastRates: [{ fromDate: '2024-03-01', rateBasisPoints: 625 }, { fromDate: '2025-03-01', rateBasisPoints: 600 }, { fromDate: '2025-06-01', rateBasisPoints: 575 }, { fromDate: '2026-10-01', rateBasisPoints: 550 }] },
  { id: 'super-a', name: 'Super, Alex', group: 'tracking', trackingKind: 'super', isClosed: false, paymentCategoryId: null, lastReconciledAt: null, loan: null,
    valuations: [['2025-12-31', 6812926], ['2026-01-31', 6992868], ['2026-02-28', 7153811], ['2026-03-31', 7144350], ['2026-04-30', 7077886], ['2026-05-31', 7317366],
      ['2026-06-30', 7510174], ['2026-07-31', 7727827], ['2026-08-31', 7902377], ['2026-09-30', 7952060], ['2026-10-31', 8200197], ['2026-11-30', 8420000]] },
  { id: 'super-j', name: 'Super, Jordan', group: 'tracking', trackingKind: 'super', isClosed: false, paymentCategoryId: null, lastReconciledAt: null, loan: null,
    valuations: [['2025-12-31', 5007262], ['2026-01-31', 5138342], ['2026-02-28', 5255449], ['2026-03-31', 5247362], ['2026-04-30', 5197425], ['2026-05-31', 5372176],
      ['2026-06-30', 5512642], ['2026-07-31', 5671332], ['2026-08-31', 5798374], ['2026-09-30', 5833785], ['2026-10-31', 6014793], ['2026-11-30', 6175000]] },
  { id: 'home', name: 'Home, valuation', group: 'tracking', trackingKind: 'property', isClosed: false, paymentCategoryId: null, lastReconciledAt: null, loan: null,
    // As mockups/assets/common.js VALUATIONS.home; the last two match the reports' recorded budget.
    valuations: [['2018-05-14', 61000000], ['2020-06-30', 64000000], ['2022-06-30', 71200000], ['2024-06-30', 73800000],
      ['2025-12-31', 75000000], ['2026-03-31', 76200000], ['2026-09-30', 78000000]] },
  { id: 'oldsave', name: 'Old savings', group: 'cash', trackingKind: null, isClosed: true, paymentCategoryId: null, lastReconciledAt: null, loan: null, opening: 0 },
];

/** A stored row. The flags the server works out (needsAttention, needsCategory) are added when it is read; isBalancing marks reconcile's balancing row. */
/**
 * A stored row. `isBalancing` and `lone` are the fixture's own notes, never sent. The fixtures hold no pair ids and their seed
 * transfers keep only one leg, so a lone transfer leg (the server's loneLeg, TransferPairs) is one stored as `lone`: seeded so
 * (FixtureOptions.loneLegs), until a write makes it an ordinary row or a whole transfer.
 */
export type SeedTransaction = Omit<Transaction, 'runningBalanceCents' | 'budgetId' | 'needsAttention' | 'needsCategory' | 'countsToCategorise' | 'countsForAttention' | 'tickGivesCategory' | 'undoStepId' | 'transferCategory' | 'loneLeg' | 'proposedMatch' | 'matchRole' | 'assistantMark'>
  & { isBalancing?: boolean; lone?: boolean; match?: SeedMatch; bankImportId?: string };

/**
 * A typed row a bank row was matched with (SPEC 4.19), as the server's BankMatch keeps it: the typed date, state and approval
 * before the match, and the bank row's date, amount, payee words and memo, for Unmatch. A fixture note, never sent. A seed row's
 * `bankImportId` is the bank feed import id it holds (a matched row, or a bank row still on its own).
 */
export interface SeedMatch {
  date: string; state: TransactionState; needsApproval: boolean; bankDate: string; amountCents: number; payeeName: string; memo: string;
  /** False when the other leg already held an import id, so the match moved no date and Unmatch moves none back. */
  dateMoved: boolean;
}

let n = 0;
const t = (accountId: string, date: string, payeeName: string | null, amountCents: number, state: TransactionState, over: Partial<SeedTransaction> = {}): SeedTransaction => ({
  id: `t${++n}`, accountId, date, amountCents, payeeId: null, payeeName, categoryId: null, categoryName: null, memo: '', state,
  needsApproval: false, isIncome: false, isStartingBalance: false, transferAccountId: null, splits: [],
  ...over,
});
const c = (id: string, name: string) => ({ categoryId: id, categoryName: name });

export function seedTransactions(): SeedTransaction[] {
  n = 0;
  const everyday: SeedTransaction[] = [
    t('everyday', '2026-11-01', 'Starting balance', 124935, 'reconciled', { isStartingBalance: true }),
    t('everyday', '2026-11-27', 'Harvest Lane Grocer', -18420, 'reconciled', c('groceries', 'Groceries')),
    t('everyday', '2026-11-30', null, -60000, 'reconciled', { transferAccountId: 'bills' }),
    t('everyday', '2026-12-02', 'Pay, Alex', 790000, 'cleared', { isIncome: true }),
    t('everyday', '2026-12-02', null, -500000, 'cleared', { transferAccountId: 'offset' }),
    t('everyday', '2026-12-03', 'Pay, Jordan', 245000, 'cleared', { isIncome: true }),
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
    t('everyday', '2026-12-09', 'Southern Mobile', -6500, 'uncleared', c('phones', 'Phones')),
    t('everyday', '2026-12-09', 'Harvest Lane Grocer', -16730, 'uncleared', { needsApproval: true }),
    t('everyday', '2026-12-10', 'EFTPOS 4471 Bayside News', -1250, 'uncleared', { needsApproval: true }),
    t('everyday', '2026-12-10', 'Evergas', -17130, 'uncleared', { ...c('gas', 'Gas'), needsApproval: true, memo: 'Quarterly bill to 30 November, invented account 0000 0000, supply and usage charges' }),
  ];
  const openings = SEED_ACCOUNTS.filter((a) => a.opening !== undefined)
    .map((a) => t(a.id, '2026-11-01', 'Starting balance', a.opening ?? 0, 'reconciled', { isStartingBalance: true }));
  // The card's own spending, for All accounts (owner, 2 December 2026): swimming lessons filed under Household, two of them
  // reconciled. After the openings, so the rows above keep their ids.
  const card: SeedTransaction[] = [
    t('card', '2026-11-14', 'Bayside Aquatic Centre', -2450, 'reconciled', { ...c('household', 'Household'), memo: 'Swimming lessons, term 4' }),
    t('card', '2026-11-28', 'Bayside Aquatic Centre', -2450, 'reconciled', { ...c('household', 'Household'), memo: 'Swimming lessons, term 4' }),
    t('card', '2026-12-04', 'Saltbush Kitchen', -4870, 'cleared', c('eating', 'Eating out')),
    t('card', '2026-12-05', 'Bayside Aquatic Centre', -2450, 'cleared', { ...c('household', 'Household'), memo: 'Swimming lessons, term 4' }),
  ];
  return [...everyday, ...openings, ...card];
}

/** Everything one invented budget starts with (SPEC 4.10: each budget is a complete, separate set of data). */
export interface BudgetSeed {
  groups: SeedGroup[];
  scheduled: SeedScheduledItem[];
  txns: SeedTransaction[];
  accounts: SeedAccount[];
  unallocated: number;
  priorities: [string, Priority][];
  /** The whole-budget panel's invented averages (SPEC 4.46); left out, the budget has no whole month yet. */
  averages?: FixtureAverages;
  weekCountWeekday: Weekday;
  /** Other names payees answer to (SPEC 4.12), as [payee's name, other name]. */
  otherPayeeNames?: [string, string][];
  /** Payees no transaction uses, with the category each suggests: something Budget settings can delete. */
  unusedPayees?: string[];
  /** Categories flagged as the monthly buffer (SPEC 4.9); more than one puts none in effect. */
  bufferIds?: string[];
  /** Categories that start hidden. */
  hiddenIds?: string[];
  /** Payees copied from another budget (SPEC 4.43): each with its choice and other names. */
  payees?: { name: string; categoryChoice: CategoryChoice; otherNames: string[] }[];
  /** Payee rules copied from another budget (SPEC 4.43), naming their payee by its name. */
  payeeRules?: { kind: PayeeRuleKind; text: string; payee: string }[];
}

/** The household from the mock-ups. */
export function householdSeed(): BudgetSeed {
  return {
    groups: seedGroups(), scheduled: seedScheduledItems(), txns: seedTransactions(), accounts: structuredClone(SEED_ACCOUNTS),
    unallocated: FIXTURE_UNALLOCATED, weekCountWeekday: 'friday', bufferIds: [FIXTURE_BUFFER_ID],
    otherPayeeNames: [['Harvest Lane Grocer', 'HARVEST LANE GROCER 0417'], ['Harvest Lane Grocer', 'Harvest Lane Gr Bayside'], ['Southern Mobile', 'STHN MOBILE PTY']],
    unusedPayees: ['Driftwood Picture Framers'],
    priorities: [['homeloan', 'critical'], ['insurance', 'critical'], ['streaming', 'flexible'], ['holiday', 'flexible'], ['buffer', 'savings']],
    averages: { months: 12, incomeCents: 1_298_000, byCategory: { groceries: 129_600, eating: 68_000, fuel: 37_600, household: 24_000, 'monthly-buffer': 0 } },
  };
}

/**
 * A second, smaller invented budget, so switching budgets can be tried: different names, ids and figures from the
 * household's, so anything shown from the wrong budget is easy to spot.
 */
export function trialSeed(): BudgetSeed {
  let k = 0;
  const tx = (accountId: string, date: string, payeeName: string | null, amountCents: number, state: TransactionState, over: Partial<SeedTransaction> = {}): SeedTransaction => ({
    ...t(accountId, date, payeeName, amountCents, state, over), id: `tt${++k}`,
  });
  return {
    groups: [
      { id: 'tr-day', name: 'Day to day', categories: [
        single(weekly('tr-food', 'Food and drink', 9000, 36000, 12050, 23950, 2)),
        single(monthly('tr-hobbies', 'Hobbies', 5000, 5000, 1890, 3110, 3)),
        // Stored every 2 weeks before the need window stopped offering it: a repeat kept as it is, shown by its words.
        single(bill('tr-storage', 'Storage unit', 9500, 1, '2026-12-18', 9500, 9500, 9500, 2)),
        // 300.00 carried into December against 50.00 by the 18th: a need by a date with a surplus, so its target is -250.00.
        single(bill('tr-locker', 'Gym locker', 5000, 1, '2026-12-18', 0, 0, 30000, 6)),
        // The mock-up's hidden Gym (mockups/assets/common.js): a name already used, by a category that is hidden.
        single({ id: 'tr-gym', name: 'Gym', kind: 'normal', need: null, monthNeed: 0, allocated: 0, spent: 0, available: 0, cover: 0 }),
      ] },
      { id: 'tr-debt', name: 'Cards', systemKind: 'cardPayments', categories: [
        single({ id: 'tr-cardpay', name: 'Store card payment', kind: 'cardPayment', need: null, monthNeed: 0, allocated: 0, spent: 0, available: 2400, cover: 2 }),
      ] },
    ],
    scheduled: [
      { id: 'si-tr-pay', kind: 'pay', name: 'Casual work', amountCents: 180000, categoryId: null, startDate: '2026-11-06',
        schedule: sched({ pattern: 'everyNWeeks', anchor: '2026-12-18', everyN: 2 }), isActive: true, mode: null, nextDue: '2026-12-18' },
      { id: 'si-tr-storage', kind: 'bill', name: 'Storage unit', amountCents: 9500, categoryId: 'tr-storage', startDate: '2026-06-05',
        schedule: sched({ pattern: 'everyNWeeks', anchor: '2026-12-18', everyN: 2 }), isActive: true, mode: 'topUp', nextDue: '2026-12-18' },
      { id: 'si-tr-locker', kind: 'bill', name: 'Gym locker', amountCents: 5000, categoryId: 'tr-locker', startDate: '2026-06-18',
        schedule: sched({ anchor: '2026-12-01', dayOfMonth: 18 }), isActive: true, mode: 'topUp', nextDue: '2026-12-18' },
    ],
    txns: [
      tx('tr-spending', '2026-11-01', 'Starting balance', 120000, 'reconciled', { isStartingBalance: true }),
      tx('tr-card', '2026-11-01', 'Starting balance', -15000, 'reconciled', { isStartingBalance: true }),
      tx('tr-spending', '2026-12-04', 'Casual work', 180000, 'cleared', { isIncome: true }),
      tx('tr-spending', '2026-12-05', 'Paperbark Bakery', -1850, 'cleared', c('tr-food', 'Food and drink')),
      // Typed on 7 December; the bank's row came on 8 December and was matched with it (SPEC 4.19): a proposed match, waiting.
      tx('tr-spending', '2026-12-08', 'Kingfisher Craft Supplies', -1890, 'uncleared', { ...c('tr-hobbies', 'Hobbies'), needsApproval: true,
        bankImportId: 'bank-feed:trial-kingfisher',
        match: { date: '2026-12-07', state: 'uncleared', needsApproval: false, bankDate: '2026-12-08', amountCents: -1890, payeeName: 'KINGFISHER CRAFT 042', memo: 'EFTPOS 0042', dateMoved: true } }),
      // The bank's row for the bakery on 5 December arrived dated 9 December, too far apart to match on arrival: Merge joins them.
      tx('tr-spending', '2026-12-09', 'PAPERBARK BAKERY 7', -1850, 'uncleared', { needsApproval: true, bankImportId: 'bank-feed:trial-paperbark', memo: 'EFTPOS 0007' }),
      tx('tr-card', '2026-12-09', 'Paperbark Bakery', -2400, 'uncleared', c('tr-food', 'Food and drink')),
    ],
    accounts: [
      { id: 'tr-spending', name: 'Spending', group: 'cash', trackingKind: null, isClosed: false, paymentCategoryId: null, lastReconciledAt: null, loan: null },
      { id: 'tr-card', name: 'Store card', group: 'credit', trackingKind: null, isClosed: false, paymentCategoryId: 'tr-cardpay', lastReconciledAt: null, loan: null },
    ],
    unallocated: 61000, weekCountWeekday: 'thursday', priorities: [], hiddenIds: ['tr-gym'],
  };
}

/** A budget just created: nothing in it. */
export function emptySeed(): BudgetSeed {
  return { groups: [], scheduled: [], txns: [], accounts: [], unallocated: 0, priorities: [], weekCountWeekday: 'friday' };
}
