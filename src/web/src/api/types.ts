// Types for the API contract in docs/SPEC.md section 4. JSON is camelCase,
// enums are camelCase strings, money is integer cents in fields ending Cents,
// dates are yyyy-MM-dd and months yyyy-MM.

export type Cents = number;
/** yyyy-MM-dd */
export type IsoDate = string;
/** yyyy-MM */
export type IsoMonth = string;
export type Id = string;

export type Weekday = 'monday' | 'tuesday' | 'wednesday' | 'thursday' | 'friday' | 'saturday' | 'sunday';

/** RFC 7807 problem details. */
export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
}

// ---------- 4.1 Sign-in ----------

export interface AuthConfig {
  appName: string;
  passwordEnabled: boolean;
  oidcEnabled: boolean;
  oidcLabel: string;
  needsSetup: boolean;
}

export interface SetupRequest { username: string; displayName: string; password: string }
export interface LoginRequest { username: string; password: string }
export interface Me { id: Id; username: string; displayName: string; isAdmin: boolean }

export interface UserSummary {
  id: Id;
  username: string;
  displayName: string;
  isAdmin: boolean;
  isDisabled: boolean;
  hasPassword: boolean;
  hasOidc: boolean;
}
export interface CreateUserRequest { username: string; displayName: string; password?: string; isAdmin: boolean }
export interface UpdateUserRequest { displayName?: string; isAdmin?: boolean; isDisabled?: boolean; password?: string }

// ---------- 4.2 Accounts ----------

export type AccountGroup = 'cash' | 'credit' | 'loan' | 'tracking';
export type TrackingKind = 'property' | 'super' | 'investment';
export type LoanFrequency = 'weekly' | 'fortnightly' | 'monthly';

export interface LoanTerms {
  rateBasisPoints: number;
  repaymentCents: Cents;
  frequency: LoanFrequency;
  nextDue: IsoDate;
  offsetAccountId: Id | null;
}

export interface Account {
  id: Id;
  name: string;
  group: AccountGroup;
  trackingKind: TrackingKind | null;
  balanceCents: Cents;
  clearedBalanceCents: Cents;
  isClosed: boolean;
  hasTransactions: boolean;
  paymentCategoryId: Id | null;
  /** Timestamp of the last reconciliation, or null. */
  lastReconciledAt: string | null;
  loan: LoanTerms | null;
}

export interface CreateAccountRequest {
  name: string;
  group: AccountGroup;
  trackingKind?: TrackingKind;
  openingCents: Cents;
  asAt: IsoDate;
  loan?: LoanTerms;
}

export interface UpdateAccountRequest {
  name?: string;
  group?: AccountGroup;
  trackingKind?: TrackingKind;
  loan?: LoanTerms;
  rateFrom?: IsoDate;
}

export interface ReconcileRequest { bankBalanceCents: Cents; addBalancingTransaction: boolean }
export interface ReconcileResult { reconciled: boolean; differenceCents: Cents; lockedCount: number }

// ---------- 4.3 Categories, needs and scheduled items ----------

export type CategoryKind = 'normal' | 'cardPayment' | 'loanPayment';

export type Need =
  | { kind: 'weekly' | 'monthly'; amountCents: Cents }
  | { kind: 'bill'; scheduledItemId: Id }
  | null;

export interface CategoryItem {
  id: Id;
  name: string;
  kind: CategoryKind;
  sortOrder: number;
  isHidden: boolean;
  need: Need;
}
export interface Category extends CategoryItem { items: CategoryItem[] }
export interface CategoryGroup { id: Id; name: string; sortOrder: number; categories: Category[] }

export interface CategoryGroupRequest { name: string; sortOrder?: number }
export interface CategoryRequest { groupId: Id; parentId?: Id; name: string; sortOrder?: number }
export type NeedRequest = { kind: 'weekly' | 'monthly'; amountCents: Cents } | null;

export type ScheduledItemKind = 'bill' | 'pay';
export type SchedulePattern = 'everyNWeeks' | 'monthlyOnDay' | 'monthlyLastDay' | 'monthlyNthWeekday' | 'twiceMonthly';
export type WeekendRule = 'none' | 'previousWeekday' | 'nextWeekday';

export interface Schedule {
  pattern: SchedulePattern;
  anchor: IsoDate | null;
  everyN: number | null;
  dayOfMonth: number | null;
  secondDayOfMonth: number | null;
  /** 1 to 4, or 'last'. The contract does not say how Last is encoded. */
  nth: number | 'last' | null;
  weekday: Weekday | null;
  offsetDays: number | null;
  weekendRule: WeekendRule | null;
}

export interface ScheduledItem {
  id: Id;
  kind: ScheduledItemKind;
  name: string;
  amountCents: Cents;
  categoryId: Id | null;
  accountId: Id | null;
  schedule: Schedule;
  isActive: boolean;
  nextDue: IsoDate | null;
}
export type ScheduledItemRequest = Omit<ScheduledItem, 'id' | 'nextDue'>;

// ---------- 4.4 Transactions ----------

export type TransactionState = 'uncleared' | 'cleared' | 'reconciled';

export interface SplitLine { id: Id; categoryId: Id; categoryName: string; amountCents: Cents; memo: string | null }

export interface Transaction {
  id: Id;
  accountId: Id;
  date: IsoDate;
  amountCents: Cents;
  payeeId: Id | null;
  payeeName: string | null;
  categoryId: Id | null;
  categoryName: string | null;
  memo: string | null;
  state: TransactionState;
  needsApproval: boolean;
  isIncome: boolean;
  isStartingBalance: boolean;
  transferAccountId: Id | null;
  splits: SplitLine[];
  runningBalanceCents: Cents;
}

/** An expected row from a bill or pay that no real transaction has matched yet. */
export interface ExpectedRow { scheduledItemId: Id; date: IsoDate; name: string; amountCents: Cents; categoryId: Id | null }

export interface Register { transactions: Transaction[]; expected: ExpectedRow[] }
export interface RegisterQuery { from?: IsoDate; to?: IsoDate; includeReconciled?: boolean }

export interface SplitRequest { categoryId: Id; amountCents: Cents; memo?: string }

export interface CreateTransactionRequest {
  accountId: Id;
  date: IsoDate;
  amountCents: Cents;
  payeeName?: string;
  categoryId?: Id;
  memo?: string;
  cleared?: boolean;
  isIncome?: boolean;
  transferAccountId?: Id;
  splits?: SplitRequest[];
}

/** PATCH takes any of the create fields, or { state }, or { unlock: true }. */
export type UpdateTransactionRequest =
  | (Partial<Omit<CreateTransactionRequest, 'categoryId'>> & { categoryId?: Id | null })
  | { state: TransactionState }
  | { unlock: true };

export type BulkAction = 'clear' | 'unclear' | 'setCategory' | 'delete';
export interface BulkRequest { ids: Id[]; action: BulkAction; categoryId?: Id }
export interface BulkResult { changed: number; skippedReconciled: number; skippedNoCategory: number }

export interface Payee { id: Id; name: string; lastCategoryId: Id | null }

// ---------- 4.5 Ingest ----------

export interface IngestRequest {
  source: string;
  transactions: { importId: string; date: IsoDate; amountCents: Cents; payeeName: string; memo?: string }[];
}
export interface IngestResult {
  created: number;
  duplicates: number;
  results: { importId: string; status: 'created' | 'duplicate' | 'previouslyDeleted'; transactionId: Id | null }[];
}

// ---------- 4.6 Budget ----------

export type Scale = 'week' | 'fortnight' | 'month' | 'year';
export type Mode = 'now' | 'plan';
export type FigureStatus = 'covered' | 'short' | 'overspent';

export interface Figures {
  neededCents: Cents;
  planCents: Cents;
  allocatedCents: Cents;
  activityCents: Cents;
  availableCents: Cents;
  underfundedCents: Cents;
  /** Whole weeks funded from today; null when there is no need. */
  fundedWeeks: number | null;
  status: FigureStatus;
}

export interface BudgetCategory {
  id: Id;
  name: string;
  kind: CategoryKind;
  need: Need;
  dueDate: IsoDate | null;
  figures: Figures;
  /** Line items. They never have items of their own. */
  items: BudgetCategory[];
}

export interface BudgetGroup { id: Id; name: string; totals: Figures; categories: BudgetCategory[] }

export interface BudgetPay { scheduledItemId: Id; name: string; amountCents: Cents; nextDate: IsoDate }

export interface BudgetMonth {
  month: IsoMonth;
  scale: Scale;
  mode: Mode;
  unallocatedCents: Cents;
  incomeCents: Cents;
  fundedAhead: { weeks: number; until: IsoDate | null };
  weeksInMonth: number;
  weekCountWeekday: Weekday;
  pays: BudgetPay[];
  groups: BudgetGroup[];
}

export interface FundUnderfundedResult {
  allocatedCents: Cents;
  funded: { categoryId: Id; amountCents: Cents }[];
  month: BudgetMonth;
}

export interface Runway {
  periods: { start: IsoDate; end: IsoDate; label: string; payCents: Cents }[];
  rows: { categoryId: Id; cells: { neededCents: Cents; funded: boolean; hasBill: boolean }[] }[];
  fundedUntil: IsoDate | null;
}

// ---------- 4.7 Settings ----------

export interface Settings { weekCountWeekday: Weekday }
