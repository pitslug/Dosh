// Types for the API contract in docs/SPEC.md section 4 (with 4.8 and 4.9). JSON
// is camelCase, enums are camelCase strings, money is integer cents in fields
// ending Cents, dates are yyyy-MM-dd and months yyyy-MM. Where the spec and the
// server differ, these follow the server (src/Api).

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
  /** On a 403 for a change that needs a fresh sign-in: what the server will accept as proof (SPEC 4.1a). */
  freshSignIn?: FreshSignIn;
  /** A fixed code for a refusal the client acts on, such as `budget_not_found` (SPEC 4.10). */
  code?: string;
  /** On a 409 `plan-changed` from an import's Apply (SPEC 4.11): the new report, from which nothing was applied. */
  report?: ImportReport;
}

/** The four words of a 403's `freshSignIn`; only `http.ts` reads them from an answer. The two with a code are SPEC 4.45's. */
export type FreshSignIn = 'password' | 'oidc' | 'code' | 'password_and_code';

/**
 * What a person typed to confirm it is them (SPEC 4.45): the password, a code from their authenticator app or a backup code,
 * or both. It travels as one value from `FreshProof` to the call, in the body's `proof`; `http.ts` alone turns it into
 * `currentPassword` and the `X-Sign-In-Code` header.
 */
export interface SignInProof { password?: string; code?: string }

// ---------- 4.1 Sign-in ----------

/**
 * GET /version (SPEC 4.16 and 4.36): the version of the running app, as the server was built with it; `latest`, a newer
 * release (or Windows test build) when there is one above it, otherwise null; `releaseUrl`, its release page (null for a test
 * build); whether this is a server or the Windows app; `canInstall`, whether the person reading may press Install now
 * (the Windows app, an update ready, an administrator); `canCheck` and `lastCheck`, Check for updates (owner, 19 December 2026).
 */
export interface VersionView {
  version: string;
  latest: string | null;
  releaseUrl: string | null;
  installKind: 'server' | 'windows';
  canInstall: boolean;
  /** Whether the person reading may press Check for updates (SPEC 4.36): an administrator, where this copy checks. */
  canCheck: boolean;
  /** The last check's end (UTC, to the millisecond) and outcome, for an administrator only; otherwise null. */
  lastCheck: LastCheck | null;
  /** The oldest phone app this server works with (SPEC 4.41). The website never reads it; a server before 1.2.0 sends none. */
  oldestApp?: string;
}

export interface LastCheck { at: string; outcome: 'upToDate' | 'found' | 'failed' | 'downloading' | 'downloadFailed' }

export interface AuthConfig {
  appName: string;
  passwordEnabled: boolean;
  oidcEnabled: boolean;
  oidcLabel: string;
  needsSetup: boolean;
  /** The single sign-on button's icon (SPEC 4.1c), or null. Shown only on that button. */
  oidcIconUrl: string | null;
  /** The server can hand a single sign-on to the phone app (SPEC 4.41). Left out by an older server. */
  appSignIn?: boolean;
  /** The server holds the phone version on the web at `/phone/` (SPEC 4.44); the Windows app never does. Left out by an older server, which holds none. */
  phoneVersion?: boolean;
}

export interface SetupRequest { username: string; displayName: string; password: string }
/** `code` only in a request made after `second_factor_needed` (SPEC 4.45). */
export interface LoginRequest { username: string; password: string; code?: string }
/**
 * The signed-in user. `hasOidc` is a link under the current issuer. `lastSignedInAt` is the start of their
 * latest session (UTC), not when they last used the app; null if never.
 */
export interface Me { id: Id; username: string; displayName: string; isAdmin: boolean; hasPassword: boolean; hasOidc: boolean; lastSignedInAt: string | null }

export interface UserSummary {
  id: Id;
  username: string;
  displayName: string;
  isAdmin: boolean;
  isDisabled: boolean;
  hasPassword: boolean;
  hasOidc: boolean;
  /** Two-step sign-in is on (SPEC 4.45). */
  hasSecondFactor: boolean;
  /** UTC; null if they have never signed in. */
  lastSignedInAt: string | null;
  /** The day they last used the app (`yyyy-MM-dd`, the server's day); null if not since the day was first kept. */
  lastUsedOn: string | null;
  /** The budgets they have been given (SPEC 4.10), each with its access (4.39). An administrator sees every budget whatever this holds. */
  budgets: BudgetGrant[];
}

// ---------- 4.10 Budgets ----------

/** What a person given a budget may do in it (SPEC 4.39). A budget left out of a list is no access. */
export type BudgetAccess = 'view' | 'edit';
export interface BudgetGrant { budgetId: Id; access: BudgetAccess }

/** One budget in the instance: a complete, separate set of household data. */
export interface Budget {
  id: Id; name: string; weekCountWeekday: Weekday; createdAt: string;
  /** The YNAB plan this budget was imported from (SPEC 4.11), or null. Older servers leave it out: treat that as null. */
  importSourceId?: string | null;
  /** Whether the caller may change it (SPEC 4.39): true for an administrator. Read in a budget's pages only through `useCanEdit`. */
  canEdit: boolean;
}

/** POST /budgets `from` (SPEC 4.43): the budget a new one starts from, and what it keeps of it (at least one). */
export interface CopyFrom { budgetId: Id; categories: boolean; payees: boolean }

/** What a new budget took from another, counts only (SPEC 4.43). `leftOut` counts needs and pays that could not come. */
export interface CopiedCounts { groups: number; categories: number; needs: number; pays: number; payees: number; rules: number; leftOut: number }

/** The answer to POST /budgets: the budget, with `copied` only when it started from another (SPEC 4.43). */
export type CreatedBudget = Budget & { copied?: CopiedCounts };

// ---------- 4.1b People, invites and your own account ----------

/** PATCH /auth/me. A password needs a fresh sign-in; nothing sent here can clear one. */
export interface UpdateMeRequest { displayName?: string; password?: string; proof?: SignInProof }

// ---------- 4.45 Two-step sign-in ----------

/** GET /auth/me/second-factor. `unavailable`: password sign-in is off, or the person has no password. */
export interface SecondFactorView { state: 'on' | 'off' | 'unavailable'; backupCodesLeft: number }
/** The answer to Start: the one time the secret leaves the server. Held in the dialog's state and nowhere else. */
export interface SecondFactorStart { secret: string; uri: string }
/** Ten backup codes, given once. Held in the dialog's state and nowhere else. */
export interface BackupCodes { backupCodes: string[] }

/** An invite is not a user: it has no username until it is accepted. Dates are UTC. */
/** `creatorLapsed`: whoever made (or last renewed) the link can no longer invite, or made it in an earlier term as administrator, so it cannot be used; making a new link revives it. */
export interface Invite { id: Id; displayName: string; isAdmin: boolean; expiresAt: string; createdAt: string; isExpired: boolean; creatorLapsed: boolean; budgets: BudgetGrant[] }
export interface CreateInviteRequest { displayName: string; isAdmin: boolean; proof?: SignInProof; budgets?: BudgetGrant[] }
/** The token is given once, straight after creating or renewing, and never again. */
export interface InviteWithToken { invite: Invite; token: string }
export interface InviteLookup { displayName: string; suggestedUsername: string; passwordEnabled: boolean; oidcEnabled: boolean; oidcLabel: string; oidcIconUrl: string | null }
export interface AcceptInviteRequest { token: string; username: string; displayName?: string; password: string }
export interface InviteOidcStartRequest { token: string; username: string; displayName?: string }
// ---------- Bank feed (admin, docs/SPEC.md 4.17) ----------

/**
 * GET /bank-feed, and the answer of both writes. The key address is built by the server from the request; the three texts
 * and `addressWarning` are the server's words, shown as they come, so the client keeps no copy of them.
 */
export interface BankFeed {
  keys: 'none' | 'ready' | 'unreadable';
  /** False when the signing keys are not kept in the data directory: the server refuses to make bank feed keys. */
  keysInDataDir: boolean;
  jwksUrl: string;
  /**
   * The key to paste into openfeed instead of giving it `jwksUrl`: exactly the text that address serves. Null unless
   * `keys` is ready.
   */
  jwksText: string | null;
  /** Why openfeed may not reach the key address (and that the key can be pasted instead), or null. */
  addressWarning: string | null;
  /** The Replace question. */
  keysExistQuestion: string;
  keysNotKeptText: string;
  keysUnreadableText: string;
  /** The two IDs openfeed's developer portal shows (docs/SPEC.md 4.18, Set-up); "" when unset. */
  clientId: string;
  appId: string;
  /** Keys ready and both IDs stored: an admin can connect a bank. The client works nothing out. */
  connectReady: boolean;
}

/** PUT /bank-feed/app: both always sent; two empty strings clear them. Answers the GET shape. */
export interface BankFeedApp { clientId: string; appId: string }

// ---------- Bank feed: connecting, linking and pulling (docs/SPEC.md 4.18) ----------

/** The bank's own figures for a linked account, as last read: for display only. */
export interface BankFeedFigures { currentCents: Cents | null; availableCents: Cents | null; limitCents: Cents | null; unavailable: boolean }

/**
 * The link view: Sync now's and the link's answer, and an account's `bankFeed` on the account list for an admin. `state` is
 * the connection's when it is not working, otherwise the link's; `words` are the server's for that state, shown as they come.
 */
export interface BankFeedLinkView {
  state: 'working' | 'reconnectNeeded' | 'sharingStopped' | 'creditsOut' | 'notUpdating' | 'noLongerShared' | 'awaitingConsent';
  words: string;
  stopped: boolean;
  /** The last successful pull, or null before one. */
  lastSyncAt: string | null;
  /** The first date the feed brings in; it can only move earlier (PATCH /accounts/{id}/bank-link). */
  startDate: IsoDate;
  /** The bank account, as the stored link names it (never its id). */
  institution: string | null;
  name: string;
  maskedNumber: string | null;
  /** Where to top up openfeed credits, only while the state is `creditsOut`. */
  topUpUrl: string | null;
  bank: BankFeedFigures;
}

/** GET /bank-feed/connections: one person's sharing at openfeed with this budget. */
export interface BankConnection {
  id: Id;
  state: string;
  /** The server's words for the state. */
  stateWords: string;
  since: string;
  institutions: string[];
  links: { accountId: Id; accountName: string }[];
}

/** POST /bank-feed/bank-accounts: an unlinked bank account of a working connection, with its live balance as served. */
export interface BankAccountChoice {
  connectionId: Id;
  bankAccountId: string;
  name: string;
  maskedNumber: string | null;
  institution: string | null;
  closed: boolean;
  currentCents: Cents | null;
  availableCents: Cents | null;
  limitCents: Cents | null;
  balanceReadAt: string | null;
  balanceUnavailable: boolean;
}

/** PUT /accounts/{id}/bank-link, and `bankLink` on POST /accounts. */
export interface BankLinkRequest { connectionId: Id; bankAccountId: string; startDate: IsoDate }

/**
 * PATCH /accounts/{id}/bank-link's answer (move the start date earlier): the link view, how many rows came in, and what
 * happened to the starting balance so the account's balance stays as it was.
 */
export interface BankLinkMoved { link: BankFeedLinkView; added: number; startingBalance: 'moved' | 'removed' | 'written' | 'unchanged' }

/** POST /bank-feed/keys: `replace` must be true when readable keys exist. Needs a fresh sign-in. */
export interface BankFeedKeysRequest { replace: boolean; proof?: SignInProof }

// ---------- 4.40 AI assistant ----------
/**
 * GET /assistant, and the answer of its writes: the budget's read-only key (never the key itself). With none, `keyId` and the
 * last three are null. The address and its sentence are the server's, judged from the request; `reach` says what it can be used for.
 */
export interface AssistantView {
  keyId: Id | null;
  address: string;
  addressWords: string;
  reach: 'computer' | 'network' | 'http' | 'internet';
  includePayees: boolean;
  /** It may give a category to bank rows waiting for approval, and approve them (SPEC 4.42). Never true while `includePayees` is false. */
  mayChange: boolean;
  madeOn: IsoDate | null;
  madeBy: string | null;
  lastUsedOn: IsoDate | null;
}
/**
 * POST /assistant/key: `replaces` is the key on screen, or null for the first one. `includePayees`, and `mayChange` with it
 * (SPEC 4.42), are sent only with null: a new key keeps the stored settings. Needs a fresh sign-in.
 */
export interface AssistantKeyRequest { replaces: Id | null; includePayees?: boolean; mayChange?: boolean; proof?: SignInProof }
/** The only answer that ever holds the key. */
export interface AssistantKeyMade { key: string; assistant: AssistantView }
/** PUT /assistant/payees: turning them on needs a fresh sign-in. */
export interface AssistantPayeesRequest { keyId: Id; includePayees: boolean; proof?: SignInProof }
/**
 * PUT /assistant/changes (SPEC 4.42): let it categorise and approve. Turning it on needs a fresh sign-in, and payees: 409
 * `assistant_needs_payees` while they are off. Turning payees off turns it off too.
 */
export interface AssistantChangesRequest { keyId: Id; mayChange: boolean; proof?: SignInProof }
/**
 * What the AI assistant changed on a row and nobody has checked (SPEC 4.42), while it still shows: it set the category
 * (`categorised`), approved it (`approved`) or both, on the day `on`.
 */
export interface AssistantMark { id: Id; what: 'approved' | 'categorised' | 'both'; on: IsoDate }
/** POST /transactions/assistant-checked: the marks of the ticked rows (1 to 5,000). Records no undo step. */
export interface AssistantCheckedRequest { markIds: Id[] }
/** How many of the marks named were removed; one already gone is no error. */
export interface AssistantChecked { checked: number }

// ---------- 4.1a Sign-in settings ----------

/** A setting's effective value and whether the server's environment fixed it (then it cannot be changed here). */
export interface SettingValue<T> { value: T; fromEnvironment: boolean }

export interface SignInSettings {
  passwordEnabled: SettingValue<boolean>;
  oidc: {
    issuer: SettingValue<string | null>;
    clientId: SettingValue<string | null>;
    scopes: SettingValue<string>;
    label: SettingValue<string>;
    autoCreate: SettingValue<boolean>;
    /** Whether a client secret is stored. The secret itself is never returned. */
    secretSet: boolean;
    secretFromEnvironment: boolean;
    /** The address to give the provider as the redirect or callback. */
    callbackUrl: string;
    /** People connected under the current issuer. */
    linkedUsers: number;
  };
  /** False when the signing keys are not kept in the data folder: no secret can be stored and password sign-in cannot be turned off. */
  keysInDataDir: boolean;
  warnings: string[];
  /** The single sign-on button's icon, the same address as `oidcIconUrl` in the sign-in config; null when there is none. */
  iconUrl: string | null;
  /** The settings version these values were read at. A save sends it back and is refused (`settings_changed`) if someone else saved since. */
  version: number;
}

/**
 * PUT /auth/settings: only the fields being changed. Null clears a field back to its default. `version` is the one the
 * form was read with; a 409 with code `settings_changed` means someone else saved since.
 */
export interface SignInSettingsUpdate {
  version: number;
  proof?: SignInProof;
  passwordEnabled?: boolean;
  oidc?: {
    issuer?: string | null;
    clientId?: string | null;
    clientSecret?: string | null;
    scopes?: string | null;
    label?: string | null;
    autoCreate?: boolean;
  };
}

export interface ProviderTest { ok: boolean; detail: string }

/** Creating a person needs the acting administrator's fresh sign-in (`proof`, or a recent single-sign-on confirmation). */
export interface CreateUserRequest { username: string; displayName: string; password?: string; isAdmin: boolean; proof?: SignInProof }
/** Setting a password, making an administrator or turning someone back on needs the same proof; renaming, demoting and turning off do not. */
export interface UpdateUserRequest { displayName?: string; isAdmin?: boolean; isDisabled?: boolean; password?: string; proof?: SignInProof }

// ---------- 4.2 Accounts ----------

export type AccountGroup = 'cash' | 'credit' | 'loan' | 'tracking';
export type TrackingKind = 'property' | 'super' | 'investment' | 'other';
export type LoanFrequency = 'weekly' | 'fortnightly' | 'monthly';

export interface LoanTerms {
  /** Today's rate. Null only if the loan has no rate on or before today. */
  rateBasisPoints: number | null;
  repaymentCents: Cents;
  frequency: LoanFrequency;
  /**
   * The repayment need's next date (SPEC 4.2): the need is the only holder of the loan's schedule. Null when the loan's
   * payment category has no need by a date (the owner removed it or chose a weekly, fortnightly or monthly need).
   */
  nextDue: IsoDate | null;
  offsetAccountId: Id | null;
}
export interface LoanTermsRequest {
  /** With a loan's first terms; otherwise sent only when the person changed it, and left out the rate stays. */
  rateBasisPoints?: number;
  repaymentCents: Cents;
  frequency: LoanFrequency;
  /** Required with a loan's first terms; otherwise sent only when the owner moves the next repayment (SPEC 4.8). */
  nextDue?: IsoDate;
  offsetAccountId: Id | null;
}

/** One of a loan's rates over time (SPEC 4.25), listed oldest first; it holds until the next one starts. */
export interface LoanRate { id: Id; fromDate: IsoDate; rateBasisPoints: number }
export type LoanRateRequest = Omit<LoanRate, 'id'>;
/** POST /accounts/{id}/bank-link/loan: the loan's figures at its bank, each null or empty when the bank gives none. */
export interface LoanAtBank {
  rates: { rateBasisPoints: number; kind: 'fixed' | 'variable' | null }[];
  minRepaymentCents: Cents | null;
  frequency: LoanFrequency | null;
  nextRepayment: IsoDate | null;
}

export interface Account {
  id: Id;
  /** The budget this account belongs to (SPEC 4.10). Writes about it go there. */
  budgetId: Id;
  name: string;
  group: AccountGroup;
  trackingKind: TrackingKind | null;
  balanceCents: Cents;
  clearedBalanceCents: Cents;
  /** Rows waiting for approval, 0 on a tracking account; cleared + to approve + not cleared = balance (SPEC 4.20). */
  toApproveCents: Cents;
  notClearedCents: Cents;
  isClosed: boolean;
  hasTransactions: boolean;
  /** Transactions waiting for approval or a category (SPEC 4.2). Always 0 on a tracking account. */
  attentionCount: number;
  paymentCategoryId: Id | null;
  /** Timestamp of the last reconciliation, or null. */
  lastReconciledAt: string | null;
  loan: LoanTerms | null;
  /** The feed view (docs/SPEC.md 4.18) for an admin; null for a member or an account with no feed. */
  bankFeed: BankFeedLinkView | null;
  /** The feed is stopped, for everyone: the side panel's dot turns red. */
  bankFeedStopped: boolean;
  /** A loan's amount owing from its rows dated today or earlier, the loan simulator's start balance (SPEC 4.2, 4.27); null on any other kind. */
  owingTodayCents: Cents | null;
}

export interface CreateAccountRequest {
  name: string;
  group: AccountGroup;
  trackingKind?: TrackingKind;
  openingCents: Cents;
  asAt: IsoDate;
  loan?: LoanTermsRequest;
  /** Admins only, a cash account, a card or a loan: the account and its bank feed in one write; the starting balance comes from the bank. */
  bankLink?: BankLinkRequest;
}

export interface UpdateAccountRequest {
  name?: string;
  group?: AccountGroup;
  trackingKind?: TrackingKind;
  loan?: LoanTermsRequest;
  rateFrom?: IsoDate;
}

export interface ReconcileRequest { bankBalanceCents: Cents; addBalancingTransaction: boolean }
/** `undoStepId` is null when nothing was reconciled (SPEC 4.14). */
export interface ReconcileResult { reconciled: boolean; differenceCents: Cents; lockedCount: number; undoStepId: Id | null }

/** A tracking account's value on a date (SPEC 4.8, valuations): what an add or an edit answers. */
export interface Valuation { id: Id; date: IsoDate; amountCents: Cents }
export interface ValuationRequest { date: IsoDate; amountCents: Cents }
/** `PATCH /valuations/{id}` (SPEC 4.29): a field left out stays as stored. */
export type ValuationEdit = Partial<ValuationRequest>;
/** One row of the history: its change and growth a year from the next older row, both null on the oldest. */
export interface ValuationHistoryRow { id: Id; date: IsoDate; amountCents: Cents; changeCents: Cents | null; growthBp: number | null }
/**
 * `GET /accounts/{id}/valuations` (SPEC 4.29): a tracking account's valuations as a history, newest first, with the value
 * today, a year ago and the growth a year since the first. Every figure is the server's; the client works none of them out.
 */
export interface ValuationHistory {
  valueCents: Cents;
  latestDate: IsoDate | null;
  yearAgo: { date: IsoDate; valueCents: Cents } | null;
  yearChangeCents: Cents | null;
  growthBp: number | null;
  growthSince: IsoDate | null;
  valuations: ValuationHistoryRow[];
}

// ---------- 4.3 Categories, needs and scheduled items ----------

export type CategoryKind = 'normal' | 'cardPayment' | 'loanPayment';

/** What is funded first when money is short (SPEC 4.6), in this order. `important` is the default. Money put away (4.46) is `criticalSavings`, or `savings`: flexible, a goal nothing funds unasked. */
export type Priority = 'critical' | 'criticalSavings' | 'important' | 'flexible' | 'savings';
export type SavingsPriority = Extract<Priority, 'criticalSavings' | 'savings'>;
/** The priorities of a category for spending: savings is its own side of the need window (SPEC 4.46). */
export type SpendingPriority = Exclude<Priority, SavingsPriority>;
/** `buffer` is a word of the budget read only (SPEC 4.9): the monthly buffer's synthesised need, never stored. */
export type NeedKind = 'weekly' | 'fortnightly' | 'monthly' | 'bill' | 'buffer';

/**
 * How a need treats money left over (SPEC 2.2): `topUp` (the default) counts it towards the amount; `setAside` adds
 * the full amount whatever is left over, building a balance. A need by a date has one too (SPEC 4.15).
 */
export type NeedMode = 'topUp' | 'setAside';

/**
 * SPEC 4.9: `scheduledItemId` is set for a need by a date (`kind: bill`) and null otherwise; its amount is each
 * date's. `mode` is set for every kind. `monthFigureCents` (the budget read only, SPEC 4.6): for a weekly, fortnightly or
 * monthly need, the viewed month's figure before money left over, which the explain panel says; null otherwise.
 */
export interface NeedValue { kind: NeedKind; amountCents: Cents; mode: NeedMode | null; scheduledItemId: Id | null; monthFigureCents?: Cents | null }
export type Need = NeedValue | null;

export interface CategoryItem {
  id: Id;
  budgetId: Id;
  name: string;
  kind: CategoryKind;
  sortOrder: number;
  isHidden: boolean;
  priority: Priority;
  need: Need;
  /** The stored nomination as the budget's monthly buffer (SPEC 4.9); whether it is in effect is the budget read's `buffer`. */
  isMonthlyBuffer: boolean;
}
export interface Category extends CategoryItem { items: CategoryItem[] }
/** The card and loan payment groups' system kind (SPEC 4.8): such a group is never deleted. */
export type PaymentGroupKind = 'cardPayments' | 'loanPayments';
/** `systemKind`: the card or loan payment group, null for any other (SPEC 4.9, "Deleting a group"). */
export interface CategoryGroup { id: Id; name: string; sortOrder: number; categories: Category[]; systemKind: PaymentGroupKind | null }

/** What POST and PATCH /category-groups return. */
export interface CategoryGroupSummary { id: Id; name: string; sortOrder: number; systemKind: PaymentGroupKind | null }
/**
 * Merging a category (SPEC 4.9, "Merging a category"): what moves (a split counts once), how many of those rows are
 * reconciled, the months of allocations, and what becomes of the need. The preview's answer and the merge's are the same shape.
 */
export interface MergeView {
  sourceId: Id; intoId: Id; transactionCount: number; reconciledCount: number; allocationMonths: number;
  need: 'none' | 'moves' | 'targetKeepsOwn' | 'targetTakesNone' | 'targetTakesNoOneOff' | 'targetIsSavings';
}
/** `expectedTransactions` and `expectedReconciled`: the preview's counts the person was asked about (`merge_changed` when no longer true). */
export interface MergeRequest { intoId: Id; expectedTransactions?: number; expectedReconciled?: number }
/** What POST and PATCH /categories return. */
export interface CategorySummary extends CategoryItem { groupId: Id; parentId: Id | null }

export interface CategoryGroupRequest { name?: string; sortOrder?: number }
/** PUT /categories/order (SPEC 4.32): with `parentId` null, every top-level category of the group; otherwise every line item under it; `from` as the client saw them. */
export interface CategoryOrderRequest { groupId: Id; parentId: Id | null; ids: Id[]; from: Id[] }
/** PUT /accounts/order (SPEC 4.32): one group's open accounts in their new order, and `from`, as the client saw them before the move. */
export interface AccountOrderRequest { group: AccountGroup; ids: Id[]; from: Id[] }
/** `holdExistingAs`: "Name what is there" (SPEC 4.9), the name for the parent's history; sent only after a `category_has_history` refusal. */
export interface CreateCategoryRequest { groupId: Id; parentId?: Id; name: string; sortOrder?: number; holdExistingAs?: string }
/** PATCH /categories/{id}: any of these; `parentId: null` moves a line item back to the top level. */
export interface UpdateCategoryRequest { groupId?: Id; parentId?: Id | null; name?: string; sortOrder?: number; isHidden?: boolean; priority?: Priority; isMonthlyBuffer?: boolean; holdExistingAs?: string }

// A category's need: one read, one write (SPEC 4.9, "A category's need"). The read and the write take the same shape.
/** `byDate` is a need by a date (`bill` in the budget read). */
export type NeedChoice = 'none' | 'weekly' | 'fortnightly' | 'monthly' | 'byDate';
/**
 * `months`: monthly on a day, every 1 to 120 months. `keep`: whatever is stored, kept exactly. `once`: a need by a date that
 * does not repeat, on its date, saving from `saveFrom`.
 */
export type NeedRepeat = 'months' | 'keep' | 'once';
/** Read only. `words` describes a stored repeat the window no longer offers (`offered: false`). */
export interface NeedStoredRepeat { offered: boolean; words: string | null; weekendRule: 'previousWeekday' | 'nextWeekday' | null; daysAfter: number }
export interface NeedByDate {
  scheduledItemId: Id; nextDue: IsoDate; repeat: NeedRepeat; everyMonths: number | null; dayOfMonth: number | null; isActive: boolean; stored: NeedStoredRepeat;
  /** Read only: the stored schedule has no date left (`nextDue` is then its start date). */
  ended: boolean;
  /**
   * Read only: the schedule's own date of the occurrence `nextDue` is, before a weekend rule or offset moved it (the date a
   * changed repeat starts from). The same as `nextDue` when nothing moves it, and when `ended`.
   */
  baseDue: IsoDate;
  /** For a one-off (`repeat: once`), the month saving starts (yyyy-MM); null for a need that repeats. */
  saveFrom: string | null;
}
/**
 * Read only. The loan's terms (null when it is not a repayment or has no terms yet), and which of the two things that make
 * a need by a date follow them still hold: its amount, its schedule (`followsLoan` is both).
 */
export interface NeedLoan {
  isRepayment: boolean; followsLoan: boolean; repaymentCents: Cents | null; frequency: LoanFrequency | null; amountFollows: boolean; scheduleFollows: boolean;
}
/**
 * GET and PUT /categories/{id}/need. `loan` and the `mayHold` fields are read only. `mayHold: false` says the category may
 * hold no need but `none`: `mayHoldCode` is the code a write of another kind gets, `mayHoldDetail` its words. `revision` is
 * the server's stamp of what is stored, sent back with every PUT (a stale one is refused, `need_changed`). `unreadable`:
 * what is stored holds a word the app does not know; the read says `none` and a write replaces it.
 */
export interface CategoryNeed {
  kind: NeedChoice; amountCents: Cents; mode: NeedMode; priority: Priority; byDate: NeedByDate | null; loan: NeedLoan;
  mayHold: boolean; mayHoldCode: 'buffer_takes_no_need' | 'need_on_card_payment' | 'need_on_parent' | null; mayHoldDetail: string | null;
  revision: string; unreadable: boolean;
  /** Read only: today's month (yyyy-MM) by the server's clock, where a new one-off saves from and the earliest a new or changed save-from month may be. */
  saveFromDefault: string;
}
/**
 * The need by a date in a write: `keep` echoes `scheduledItemId`. `dayOfMonth` left out means the stored day for an echo,
 * and the day of `nextDue` only for a rebuild (SPEC 4.9).
 */
export interface NeedByDateWrite {
  scheduledItemId?: Id | null; nextDue?: IsoDate | null; repeat: NeedRepeat; everyMonths?: number | null; dayOfMonth?: number | null; isActive?: boolean;
  /** With `repeat: once` only: the month saving starts (yyyy-MM), no later than the date's month. */
  saveFrom?: string | null;
}
export interface NeedWrite { kind: NeedChoice; amountCents?: Cents; mode?: NeedMode; priority?: Priority; byDate?: NeedByDateWrite | null; revision?: string }
/** The PUT's body; null is `none`. */
export type NeedRequest = NeedWrite | null;
/**
 * How the need by a date a write would store repeats, in the read's terms: `everyMonths` and `dayOfMonth` for a pattern the
 * window offers, otherwise `words`; the weekend rule it keeps (null for none) and its offset in days (before when negative).
 */
export interface NeedPreviewRepeat {
  everyMonths: number | null; dayOfMonth: number | null; words: string | null; weekendRule: 'previousWeekday' | 'nextWeekday' | null; daysAfter: number;
  /** For a one-off, the month saving starts (yyyy-MM); null for a need that repeats. */
  saveFrom: string | null;
}
/** POST /categories/{id}/need/preview: what the write would store, worked out by the server. */
export interface NeedPreview {
  nextDates: IsoDate[]; schedule: { everyMonths: number; dayOfMonth: number } | null; rebuilds: boolean; dropsWeekendRule: boolean; dropsDaysAfter: boolean;
  /** On a loan's payment category with terms: whether the need asks for at least the loan's repayments over a year; null elsewhere. */
  coversLoan: boolean | null;
  /** The amount the write would store (0 for none) and how its need by a date repeats (null for none): with `nextDates`, all the sentence says. */
  amountCents: Cents; repeats: NeedPreviewRepeat | null;
}


/** GET /categories/{id}/transactions: recent rows and split lines in a category, newest first. */
export interface CategoryTransaction { id: Id; budgetId: Id; date: IsoDate; payeeName: string | null; amountCents: Cents; accountId: Id }

export type ScheduledItemKind = 'bill' | 'pay';
/** `once` is a need by a date that does not repeat: made only in the need window, never through the scheduled-items door. */
export type SchedulePattern = 'everyNWeeks' | 'monthlyOnDay' | 'monthlyLastDay' | 'monthlyNthWeekday' | 'twiceMonthly' | 'once';
export type WeekendRule = 'none' | 'previousWeekday' | 'nextWeekday';
export type WeekOfMonth = 'first' | 'second' | 'third' | 'fourth' | 'last';

/** SPEC 4.9 schedule JSON. Fields the pattern does not use are null. */
export interface Schedule {
  pattern: SchedulePattern;
  /** A date; for monthly patterns the server stores the first day of its month. */
  anchor: IsoDate | null;
  everyN: number | null;
  dayOfMonth: number | null;
  secondDayOfMonth: number | null;
  nth: WeekOfMonth | null;
  weekday: Weekday | null;
  offsetDays: number | null;
  weekendRule: WeekendRule | null;
}

export interface ScheduledItem {
  id: Id;
  budgetId: Id;
  kind: ScheduledItemKind;
  name: string;
  /** Zero or more; the sign comes from the kind. */
  amountCents: Cents;
  categoryId: Id | null;
  /** The first occurrence that counts. */
  startDate: IsoDate;
  schedule: Schedule;
  isActive: boolean;
  /** Top up or set aside for a need by a date; always null for a pay (SPEC 4.9). */
  mode: NeedMode | null;
  /** The first occurrence on or after today and the start date; null when inactive. Nothing is ever overdue. */
  nextDue: IsoDate | null;
}
export type ScheduledItemRequest = Omit<ScheduledItem, 'id' | 'budgetId' | 'nextDue'>;

/** POST /scheduled-items/preview (coming to the server; not in SPEC yet). */
export interface SchedulePreviewRequest { startDate: IsoDate; schedule: Schedule; count?: number }
export interface SchedulePreview { dates: IsoDate[] }

// ---------- 4.4 Transactions ----------

export type TransactionState = 'uncleared' | 'cleared' | 'reconciled';

export interface SplitLine { id: Id; categoryId: Id | null; categoryName: string | null; amountCents: Cents; memo: string }

/**
 * `onWriteCategoryId` and its name (review B2, 4 December 2026): for a loan payment, the loan's payment category when a hand
 * write would store it (TransactionShape.LoanPaymentOnWrite); null when a write keeps what is stored (a reconciled cash leg, a
 * closed loan) and on anything but a loan payment.
 */
export interface TransferCategory {
  categoryId: Id | null; categoryName: string | null; isIncome: boolean; fixed: boolean; onWriteCategoryId: Id | null; onWriteCategoryName: string | null;
  /** For a loan payment, the loan's payment category: the one category a person may name for it (review A2, A3); null otherwise. */
  paymentCategoryId: Id | null; paymentCategoryName: string | null;
  /** That category is hidden (a closed loan's): the register names it "Use {name} (hidden)" (owner, 4 December 2026). */
  paymentCategoryHidden: boolean;
}

/** A register row as both registers show it (SPEC 4.4): everything but the running total, which belongs to one account. */
export interface TransactionBase {
  id: Id;
  budgetId: Id;
  accountId: Id;
  date: IsoDate;
  amountCents: Cents;
  payeeId: Id | null;
  payeeName: string | null;
  categoryId: Id | null;
  categoryName: string | null;
  /** Empty when there is none. */
  memo: string;
  state: TransactionState;
  needsApproval: boolean;
  /** Waiting for approval or a category, by the server's rule (SPEC 4.4). The client works out neither flag. */
  needsAttention: boolean;
  /** No category in the sense of SPEC 3; a transfer leg counts its other leg's category. */
  needsCategory: boolean;
  /**
   * Counted in what is left to categorise (SPEC 4.4): `needsCategory`, except the loan leg of a transfer with cash, counted
   * on its cash leg (owner, 3 December 2026). The register's banner counts it; the client works it out from nothing.
   */
  countsToCategorise: boolean;
  /** Counted as waiting for the person (SPEC 4.4): the to-do filter shows these and `attentionCount` counts them. */
  countsForAttention: boolean;
  /**
   * A tick gives the row the category it waits for (review A2, 4 December 2026): a loan payment that a hand write gives the
   * loan's payment category. `tickCheck` reads it, and the row says "Tick to approve".
   */
  tickGivesCategory: boolean;
  /**
   * A transfer leg whose other side is missing (owner, 5 December 2026; SPEC 2.4, 4.4): the budget counts it as the ordinary
   * row it is, so `transferCategory` is null and its own category or income is its effect; choosing a category (or income)
   * makes it an ordinary row. The register says so and offers a category; the client works none of it out.
   */
  loneLeg: boolean;
  /**
   * A bank row matched with this typed row, still waiting for approval (SPEC 4.19): the register shows the link icon ("Matched with
   * a bank transaction") and offers Unmatch. Approving it by any path accepts the match.
   */
  proposedMatch: boolean;
  /**
   * The part the row may play in Merge (SPEC 4.19): `bank` (a bank feed row still waiting, not itself a match), `typed` (typed by
   * hand, not reconciled, not a starting balance or balancing row) or null. Merge is offered for two ticked rows, one of each, on one
   * account with one amount; the server judges the rest.
   */
  matchRole: 'bank' | 'typed' | null;
  /** What the AI assistant changed on it and nobody has checked (SPEC 4.42), or null. The register shows a small "AI". */
  assistantMark: AssistantMark | null;
  isIncome: boolean;
  isStartingBalance: boolean;
  transferAccountId: Id | null;
  /**
   * A transfer's budget effect, the same on both legs whichever leg stores it (SPEC 4.4): between cash and a loan or
   * tracking account the cash leg's category or income (both empty when none is set), `fixed` between cash and a loan
   * (its category is the loan's payment category, which every hand write gives it; owner, 4 December 2026); between cash and
   * a card the card's payment category, `fixed`. Null on a transfer with no budget effect and on a row that is not a transfer.
   */
  transferCategory: TransferCategory | null;
  splits: SplitLine[];
  /** On the answer to POST and PATCH: the undo step that write recorded, or null (SPEC 4.14). Always null in lists. */
  undoStepId: Id | null;
  /**
   * On the answer to a PATCH that sent `approveIfReady` (SPEC 4.4): true when this request approved the row, false when
   * it did not; null (or absent) on every other answer and in lists. The client says "approved" only on true.
   */
  approvedNow?: boolean | null;
  /**
   * On a tick's answer: it gave a past loan payment its payment category in a way that would have moved allocations, which a tick
   * never does, so they stayed where they were (SPEC 4.4; owner to confirm).
   */
  allocationsStayed?: boolean;
  /**
   * On the answer to a write that sent `moveAllocations`: what it applied of past months' allocations, from its own plan (SPEC 4.4):
   * the months moved (none for No) and the months left out. Toasts are worded only from this, never from a preview.
   */
  allocationMoves?: AllocationMoves | null;
  /**
   * On a PATCH's answer: the payee rule the edit made automatically (SPEC 4.12, "Payee rules", "Made automatically"), null when it
   * made none and always in lists. The toast is worded only from this.
   */
  ruleMade?: RuleMade | null;
  /** On a PATCH's answer: the payment the edit taught the row's payee (SPEC 4.24), null when it taught none. The toast is worded only from this. */
  paymentLearned?: PaymentLearned | null;
}

/** The payee an edit set to be a payment, and the card or loan it pays (SPEC 4.24). */
export interface PaymentLearned { payeeName: string; accountName: string }

/** A payee rule an edit made (SPEC 4.12): its kind and text, the payee it points to, and how many other waiting rows moved there. */
export interface RuleMade { kind: PayeeRuleKind; text: string; payeeName: string; moved: number }

/** A row of an account's register: with its running total. */
export interface Transaction extends TransactionBase { runningBalanceCents: Cents }

/** A row of All accounts (SPEC 4.4): the register's row without a running total, with its account's name. */
export interface AllAccountsRow extends TransactionBase { accountName: string }

/**
 * GET /transactions (SPEC 4.4, All accounts). `category` is a category id, `none` (rows needing a category), `income`
 * (Unallocated rows) or `assistant` (rows the AI assistant changed that nobody has checked, SPEC 4.42); `transfers: 'hide'` leaves every leg of a whole transfer out of the list and the totals (a lone leg, an
 * ordinary row in the budget, stays).
 */
export interface AllAccountsQuery {
  category?: string; payeeId?: Id; accountId?: Id; from?: IsoDate; to?: IsoDate; search?: string; attention?: boolean;
  transfers?: 'hide' | 'show'; offset?: number; limit?: number;
}
/** One page; the totals cover every row the filters match, the two banner counts every open account whatever the filters. */
export interface AllAccountsList {
  transactions: AllAccountsRow[]; totalCount: number;
  /**
   * The server's fingerprint of every row the filters match, not the page (SPEC 4.4): opaque, sent back unchanged with
   * `expectedCount` by the filter form of the bulk change, so a row leaving and another joining since this read refuses.
   */
  fingerprint: string;
  outCents: Cents; inCents: Cents; toApproveCount: number; toCategoriseCount: number;
  /** Rows on open accounts the AI assistant changed that nobody has checked (SPEC 4.42), whatever the filters. */
  assistantCount: number;
  nextOffset: number | null;
}

/** An account's register: real transactions only (SPEC 4.15). */
export interface Register { transactions: Transaction[] }
export interface RegisterQuery { from?: IsoDate; to?: IsoDate; includeReconciled?: boolean }

export interface SplitRequest { categoryId: Id; amountCents: Cents; memo?: string }

/** POST /transactions/merge (SPEC 4.19): the bank row and the typed row it becomes. */
export interface MergeTransactionsRequest { bankId: Id; typedId: Id }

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

/** The field edits PATCH /transactions/{id} takes. Null clears a field. */
export interface EditTransactionRequest {
  accountId?: Id;
  date?: IsoDate;
  amountCents?: Cents;
  payeeName?: string | null;
  categoryId?: Id | null;
  memo?: string;
  isIncome?: boolean;
  transferAccountId?: Id | null;
  splits?: SplitRequest[];
  /** Clears or un-clears the row with the edit, judged by the shape rule as the edit leaves it (SPEC 4.4). */
  cleared?: boolean;
  /**
   * Sent only by the edit row's Save on a row waiting for approval: the server also approves and clears it if it may
   * then be cleared, and otherwise saves it still waiting. The client never decides which.
   */
  approveIfReady?: boolean;
  /**
   * The person's Yes to "Move past allocations too?" (owner, 5 December 2026; SPEC 4.4): past months' allocations move with
   * the category change in the same write and undo step. The server works out what moves; the client sends no figure.
   */
  moveAllocations?: boolean;
}

/**
 * What a category change would move of past months' allocations (SPEC 4.4, "Moving the allocations too"): the server's preview,
 * per past month whose moves the calculation proved change no figure, oldest first, each category's allocation change (below zero
 * taken from it, above zero given to it); and `leftOut`, each past month whose moves would change a figure, so whose allocations were left where they were,
 * with the server's words. No months: nothing moves, and nothing is asked.
 */
export interface AllocationMoves {
  months: { month: IsoMonth; changes: { categoryId: Id; name: string; changeCents: Cents }[] }[];
  leftOut: { month: IsoMonth; words: string }[];
}

/**
 * PATCH takes field edits, or { state }, or { unlock: true } on its own; `unlock: true` with field edits is Unlock and save (owner,
 * 8 December 2026): the reconciled row is unlocked and the edit saved in one write.
 */
export type UpdateTransactionRequest = (EditTransactionRequest & { unlock?: true }) | { state: 'uncleared' | 'cleared' };

export type BulkAction = 'clear' | 'unclear' | 'setCategory' | 'delete';
/**
 * The All accounts read's filters in a bulk body (SPEC 4.4): the same fields and words as its query, all text
 * (`attention: 'true'`), no paging. The server reads them with the read's own code.
 */
export interface BulkFilter {
  category?: string; payeeId?: Id; accountId?: Id; from?: IsoDate; to?: IsoDate; search?: string; attention?: 'true' | 'false'; transfers?: 'hide' | 'show';
}
/**
 * The rows by `ids`, or, for setCategory only, every row the filter matches when the write is made, refused (409
 * `bulk_count_changed`) unless there are still `expectedCount` of them, the count the person was shown, and they still have
 * the `fingerprint` the read on screen gave (the same rows, none changed since). setCategory takes a
 * `categoryId`, or `isIncome: true` for Unallocated (SPEC 4.4), never both.
 */
export type BulkTarget = { categoryId: Id; isIncome?: never } | { isIncome: true; categoryId?: never };
export type BulkRequest = (
  | ({ ids: Id[]; action: BulkAction } & Partial<BulkTarget>)
  | ({ filter: BulkFilter; expectedCount: number; fingerprint: string; action: 'setCategory' } & BulkTarget)
) & {
  /** setCategory only: the person's Yes to "Move past allocations too?" (SPEC 4.4). */
  moveAllocations?: boolean;
};
/**
 * `undoStepId` is null when `changed` is 0. setCategory counts what it leaves alone: `unchanged` (already in that
 * category), transfers, splits and starting balances, and to Unallocated `skippedNoIncome`: rows off a cash account, which take
 * no income. `deletedIds`: for delete, the ids sent that were deleted (a
 * transfer's other leg is not listed); empty for every other action.
 */
export interface BulkResult {
  changed: number; skippedReconciled: number; skippedNoCategory: number; undoStepId: Id | null; deletedIds: Id[];
  unchanged: number; skippedTransfers: number; skippedSplits: number; skippedStartingBalances: number; skippedNoIncome: number;
  /** Clear and unclear: as a tick's `allocationsStayed` (SPEC 4.4; owner to confirm). */
  allocationsStayed?: boolean;
  /** setCategory that sent `moveAllocations`: what it applied, as on a PATCH's answer. */
  allocationMoves?: AllocationMoves | null;
}
/** DELETE /transactions/{id} (SPEC 4.14). */
export interface DeleteResult { undoStepId: Id | null }

// ---------- 4.14 Undo and redo ----------

export type UndoStepKind = 'register' | 'allocation';
/**
 * The answer to POST /undo-steps/{id}/undo and /redo. `transactionIds` are the top-level rows of the step that exist
 * afterwards (empty for an allocation step); `months` the months of its allocations (empty for a register step).
 */
export interface UndoResult { id: Id; kind: UndoStepKind; isUndone: boolean; transactionIds: Id[]; months: IsoMonth[] }

/** A category used with a payee: how many of its rows and split lines use it. A null id is income (Unallocated). */
export interface UsedCategory { categoryId: Id | null; count: number }
/**
 * GET /payees?query=: a payee and its `usedCategories`, the register's Suggested list (SPEC 4.12): every category used with
 * it in this budget, hidden ones left out, most used first, then the most recently used, then by id.
 */
/** How a payee's category is read from its history (SPEC 4.12, "The payee's category"): the most used, or the last used. */
export type CategoryChoice = 'mostUsed' | 'lastUsed';
/** `usedCategories` comes in the order of the payee's `categoryChoice`, so the first the box offers is its category. */
export interface Payee { id: Id; name: string; categoryChoice: CategoryChoice; usedCategories: UsedCategory[] }
/** One of a payee's other names: a name it also answers to, besides the one shown (SPEC 4.12). */
export interface PayeeOtherName { id: Id; name: string }
/**
 * GET /payees/all: a payee as Budget settings shows it. A split counts once in `transactionCount`. `unused` is the server's
 * rule for delete (no row of any kind names it, split lines included, no rule points to it and it is set to no payment), never worked out from `transactionCount`.
 */
export interface PayeeDetail {
  id: Id; name: string; categoryChoice: CategoryChoice; transactionCount: number; unused: boolean; otherNames: PayeeOtherName[];
  /** The payee rules pointing to it (SPEC 4.12, "Payee rules"), by kind (equals first), then text. A rule keeps a payee from being unused. */
  rules: PayeeRuleView[];
  /** The card or loan it is set to pay (SPEC 4.24, "Payments from the bank"), or null. Such a payee is never unused. */
  paymentAccountId: Id | null;
}
/** How a payee rule's text is compared with the name a bank sends: the whole name, or anywhere in it. */
export type PayeeRuleKind = 'equals' | 'contains';
/** A payee rule as the Payees window shows it. */
export interface PayeeRuleView { id: Id; kind: PayeeRuleKind; text: string }
/** What adding or changing a rule answers: the rule's payee, and how many rows waiting for approval the rules moved. */
export interface PayeeRuleAnswer { payee: PayeeDetail; applied: number }
/** PATCH /payee-rules/{id}: an omitted field is left as it is. */
export interface UpdatePayeeRuleRequest { kind?: PayeeRuleKind; text?: string; payeeId?: Id }

/** POST /payees/delete-unused: how many payees were deleted. */
export interface DeleteUnusedPayeesResult { deletedCount: number }
/** PATCH /payees/{id}: an omitted field is left as it is. */
export interface UpdatePayeeRequest { name?: string; categoryChoice?: CategoryChoice; paymentAccountId?: Id | null }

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

// ---------- 4.31 Bank file import ----------

export type BankFileDateOrder = 'dayMonthYear' | 'yearMonthDay' | 'monthDayYear';
/** A CSV's columns (`CsvColumns`): indexes from 0; Amount, or Out and/or In; `width` the number of columns confirmed (2 to 50). */
export interface BankFileColumns {
  hasHeadings: boolean; date: number; amount: number | null; out: number | null; in: number | null; description: number; note: number | null;
  dateOrder: BankFileDateOrder; reverseAmounts: boolean; width: number;
}
/** What a file holds and what an import would do with it. `counts.rows` equals the sum of the other five. */
export interface FileImportPreview {
  format: 'csv' | 'ofx';
  columns: BankFileColumns | null;
  columnsGuessed: boolean;
  /** Plain words naming the first row the columns cannot read; then there is no `planHash`. */
  columnsProblem: string | null;
  /** A CSV's first five lines, split into cells as they are in the file. */
  firstLines: string[][];
  firstDate: IsoDate | null;
  lastDate: IsoDate | null;
  counts: { rows: number; new: number; alreadyHere: number; deletedEarlier: number; skippedZero: number; skippedFeed: number };
  /** The bank feed's newest posted date, only when rows were skipped for it. */
  feedThrough: IsoDate | null;
  /** At most 500 of the rows deleted earlier; `counts.deletedEarlier` counts them all. */
  deleted: { date: IsoDate; payeeText: string; amountCents: Cents }[];
  planHash: string | null;
}
/** The file goes as the `file` part; `columns` only when the person changed them. */
export interface FileImportPreviewRequest { file: Blob; columns?: BankFileColumns }
export interface FileImportRequest extends FileImportPreviewRequest { planHash: string; restoreDeleted: boolean }
export interface FileImportResult { imported: number; restored: number; matched: number; alreadyHere: number; skippedFeed: number; skippedZero: number }

// ---------- 4.6 Budget ----------

export type Scale = 'week' | 'fortnight' | 'month' | 'year';
export type Mode = 'now' | 'plan';
export type FigureStatus = 'covered' | 'short' | 'overspent';

/**
 * F of SPEC 4.6 and 4.9. `neededCents` (Now) and `planCents` (Plan) are at the
 * requested scale; every other figure is the real month's.
 */
export interface Figures {
  neededCents: Cents;
  monthNeededCents: Cents;
  planCents: Cents;
  allocatedCents: Cents;
  activityCents: Cents;
  availableCents: Cents;
  underfundedCents: Cents;
  /** What it would be underfunded by were its need not snoozed for the month (SPEC 4.47); 0 when it is not. */
  snoozedCents: Cents;
  cashOverspentCents: Cents;
  creditOverspentCents: Cents;
  /** Whole weeks funded from today; null when there is no need. */
  fundedWeeks: number | null;
  status: FigureStatus;
}

/**
 * A category's need by a date (SPEC 4.9). `nextDue` is its first date on or after today. The rest describe the viewed
 * month's cycle and are all null when the month is in no cycle: `dueDate` (in today's month, the first of the cycle's
 * dates still to come), `dueCount` (its dates in the due month), `targetCents`, `assignedCents` (what has been assigned
 * towards it, the month's own allocation included; a display figure only) and `monthsLeft` (this month included).
 */
export interface BudgetBill {
  scheduledItemId: Id;
  amountCents: Cents;
  nextDue: IsoDate | null;
  dueDate: IsoDate | null;
  dueCount: number | null;
  targetCents: Cents | null;
  assignedCents: Cents | null;
  monthsLeft: number | null;
}

/**
 * What each quick funding option would set a leaf category's allocation to in the month viewed. The last-month and
 * average figures are null when there is no earlier month; averages cover `averageMonths` months.
 */
export interface Funding {
  toNeededCents: Cents;
  /** How far the allocation is above the month's Needed; 0 with no need. */
  overfundedCents: Cents;
  /** The allocation "Trim back to this month's Needed" sets (allocated less `overfundedCents`); null with no need. */
  trimToCents: Cents | null;
  /** What "Take back what is left" takes: the smaller of Available and the allocation, never below zero. */
  takeBackCents: Cents;
  /** The allocation "Take back what is left" sets (allocated less `takeBackCents`). */
  takeBackToCents: Cents;
  lastMonthAllocatedCents: Cents | null;
  lastMonthSpentCents: Cents | null;
  averageAllocatedCents: Cents | null;
  averageSpentCents: Cents | null;
  averageMonths: number;
  /** Fund shortfall: the allocation that adds the larger of what the need still asks and the overspend. Equals the allocation when there is neither. */
  toCoverShortfallCents: Cents;
  /**
   * What "Fund this week / fortnight / month" would add at the read's scale (SPEC 2.3, "Funding a period"), and the
   * months it adds to (at most two, the viewed month first; empty when it adds nothing). Applied only with fund-period.
   */
  periodAddCents: Cents;
  periodParts: PeriodPart[];
  /** The same for Fund to Plan (`to: plan`). */
  planAddCents: Cents;
  planParts: PeriodPart[];
  /**
   * What fund underfunded may take from this category for others (SPEC 2.2, "Spare"; `fromCategoryId`, 4.6): 0 when it is
   * not a source (a payment category, a hidden one).
   */
  spareCents: Cents;
  /**
   * The Plan month figure for funding (owner, 3 December 2026): for a weekly or fortnightly need the Plan rounded up to the
   * cent, otherwise the Plan; 0 for the monthly buffer and with no need. It is what Fund to Plan funds to for a weekly,
   * fortnightly or monthly need; for a need by a date Fund to Plan is Fund to Needed, so there it is only the Plan. The panel
   * always draws a Plan box: for a weekly or fortnightly need a button showing `planFundCents`; for any other need a plain
   * box showing `planCents`, as the Plan column does.
   */
  planFundCents: Cents;
  /**
   * What is allocated to this category in every month after the one viewed, added up (SPEC 4.9, owner 4 December 2026):
   * a hide sets each of those allocations to zero, so Hide's question names it.
   */
  laterAllocatedCents: Cents;
  /**
   * Whether any month after the one viewed holds an allocation to this category, judged per row: allocations adding up to
   * zero still count, and a hide still clears them.
   */
  hasLaterAllocations: boolean;
  /**
   * "Put what's left here" (SPEC 4.46), on flexible savings alone, null on anything else: what it adds, all that Unallocated can
   * give (0 with nothing left), and the allocation it sets.
   */
  restCents: Cents | null;
  restToCents: Cents | null;
}

/** What funding a period adds to one month. */
export interface PeriodPart { month: IsoMonth; addCents: Cents }

export interface BudgetCategory {
  id: Id;
  name: string;
  kind: CategoryKind;
  isHidden: boolean;
  priority: Priority;
  need: Need;
  bill: BudgetBill | null;
  figures: Figures;
  /** Quick funding figures; null for a category that holds line items. */
  funding: Funding | null;
  /** Line items. They never have items of their own. */
  items: BudgetCategory[];
}

/**
 * A group of the month. `systemKind`: the card or loan payment group. What hiding the whole group would do, from the write's
 * own rule (SPEC 4.6, "Hide a group"): `returnOnHideCents` back to Unallocated from the viewed month, `laterAllocatedCents`
 * allocated in later months (signed), and `hasLaterAllocations` whether any later month holds one (per allocation).
 */
export interface BudgetGroup {
  id: Id; name: string; totals: Figures; categories: BudgetCategory[];
  systemKind: PaymentGroupKind | null; returnOnHideCents: Cents; laterAllocatedCents: Cents; hasLaterAllocations: boolean;
}

export interface BudgetPay { scheduledItemId: Id; name: string; amountCents: Cents; nextDate: IsoDate | null }

export interface WeeksToPay { name: string; date: IsoDate; weeks: number }

/**
 * One date in the Board's coming-up strip, from the server: every date of a pay or a need by a date from today to 21
 * days ahead, by date then name; nothing is overdue. Money in is positive, money out negative. A need is named after
 * its category and `covered` says whether what has been assigned towards it covers this date; a pay's is null.
 */
export interface ComingUpEntry {
  kind: 'pay' | 'bill'; scheduledItemId: Id; categoryId: Id | null; name: string; date: IsoDate; amountCents: Cents; covered: boolean | null;
}

/**
 * Getting started (SPEC 4.38): which of the six steps the budget has done, as at today whatever month is viewed, what
 * today's month still has to give a job (0 unless Unallocated is above zero), and whether the suggested list is offered.
 * The client works none of it out.
 */
export interface GettingStarted {
  accounts: boolean; pay: boolean; envelopes: boolean; needs: boolean; allocated: boolean; spending: boolean;
  stillNeedsAJobCents: Cents; offersSuggestedList: boolean;
}

/** What `POST /categories/starter` added (SPEC 4.38). */
export interface StarterResult { groupCount: number; categoryCount: number }

/** Days of cash on the month read (SPEC 4.30). Every figure is the server's. */
export interface DaysOfCash { days: number; dailySpendCents: Cents; fromDate: IsoDate; toDate: IsoDate }

/**
 * The whole budget's panel (SPEC 4.46): the viewed month, the plan at the month and the average of the last whole months, in whole
 * dollars that already add up. A figure is null where there is none. The client adds nothing up.
 */
export interface WholeBudgetFigures { monthCents: Cents | null; planCents: Cents | null; averageCents: Cents | null }
export type WholeBudgetLevelName = 'critical' | 'important' | 'flexible' | 'noNeed' | 'savings';
/** `categoryId` is null for Hidden categories and for Uncategorised, which are not one category. */
export interface WholeBudgetItem extends WholeBudgetFigures { categoryId: Id | null; name: string }
export interface WholeBudgetLevel extends WholeBudgetFigures { level: WholeBudgetLevelName; items: WholeBudgetItem[] }
export interface WholeBudget {
  make: WholeBudgetFigures; spend: WholeBudgetFigures; levels: WholeBudgetLevel[]; save: WholeBudgetLevel | null; leftOver: WholeBudgetFigures;
  /** How many whole months the averages cover; 0 for none. */
  averageMonths: number;
  overspentCount: number; shortCount: number;
}

export interface BudgetMonth {
  /** The budget these figures are for (SPEC 4.10): writes from the page go to it, never to the budget in the address. */
  budgetId: Id;
  month: IsoMonth;
  scale: Scale;
  mode: Mode;
  unallocatedCents: Cents;
  incomeCents: Cents;
  futureDrawCents: Cents;
  cashOverspentCents: Cents;
  /** Spending waiting for a category. Shown when not zero. */
  uncategorisedCents: Cents;
  /** Pay and costs at the Plan scale. */
  planPayCents: Cents;
  planCostsCents: Cents;
  /** Null when no category has a need: there is nothing to be funded ahead for. */
  fundedAhead: { weeks: number; until: IsoDate } | null;
  /**
   * Days of cash (SPEC 4.30): cash held as at today, divided by the average daily spending over the last 90 days (or since
   * the first transaction), in whole days. Reads today, never the viewed month. Null when there is not enough spending
   * to judge: the page shows a dash and "Not enough spending yet".
   */
  daysOfCash: DaysOfCash | null;
  /** Getting started's facts (SPEC 4.38), on every budget. */
  gettingStarted: GettingStarted;
  /** The panel shown while no category is chosen (SPEC 4.46). */
  wholeBudget: WholeBudget;
  weeksInMonth: number;
  weekCountWeekday: Weekday;
  weeksToPay: WeeksToPay | null;
  pays: BudgetPay[];
  comingUp: ComingUpEntry[];
  groups: BudgetGroup[];
  /** On the answer to PUT /budget/{month}/categories/{id} and POST /budget/{month}/moves: the undo step it recorded, null when the amount did not change. Always null on GET. */
  undoStepId: Id | null;
  /** The monthly buffer for the viewed month (SPEC 4.9), or null when no category is nominated. */
  buffer: BudgetBuffer | null;
  /**
   * Fund underfunded over visible leaves (SPEC 4.6): the total underfunded, which `belowZero` would add, and what the
   * default press would add from Unallocated (the smaller of the month's and today's). The client works neither out.
   */
  fund: { underfundedCents: Cents; fromUnallocatedCents: Cents; untilPay: FundUntilPay | null };
}

/**
 * Fund until next pay over visible leaves (owner, 6 December 2026; SPEC 2.3, 4.9): the soonest pay strictly after today, its
 * date, the last day funded (the day before it), what funding every leaf through that day adds (`belowZero`) and what the
 * default purse would add. Null unless the viewed month is today's and a pay is set up. The client works none of it out.
 */
export interface FundUntilPay { payName: string; payDate: IsoDate; throughDate: IsoDate; totalCents: Cents; fromUnallocatedCents: Cents }

/** POST /budget/{month}/fund-until-pay (SPEC 4.6). `funded` and `leftShort` are per category, added up over the months; `parts` each month's add. */
export interface FundUntilPayResult {
  allocatedCents: Cents;
  /** The last day funded: the day before the next pay. */
  through: IsoDate;
  funded: { categoryId: Id; amountCents: Cents }[];
  leftShort: { categoryId: Id; amountCents: Cents }[];
  parts: { categoryId: Id; month: IsoMonth; addCents: Cents }[];
  month: BudgetMonth;
  /** Null when nothing was added. */
  undoStepId: Id | null;
}

// ---------- 4.9 The monthly buffer ----------

/** Why the nominated category is not in effect as the buffer (SPEC 4.9), checked in this order. */
export type BufferNotInEffect = 'hidden' | 'hasItems' | 'notNormal' | 'hasNeed' | 'several';

/**
 * The monthly buffer in the budget read (SPEC 2.2, 4.9). `monthCents` is signed: positive in a short month (what it puts
 * in), negative in a long one (what it draws). Release is the ordinary PUT of `releaseSetToCents`. When it is not in
 * effect every figure is null and both lists are empty. All the server's figures; the client works nothing out.
 */
export interface BudgetBuffer {
  categoryId: Id;
  inEffect: boolean;
  notInEffect: BufferNotInEffect | null;
  monthCents: Cents | null;
  parts: { categoryId: Id; planCents: Cents; baseCents: Cents; differenceCents: Cents }[];
  releaseCents: Cents | null;
  releaseSetToCents: Cents | null;
  holdsCents: Cents | null;
  outlook: { month: IsoMonth; changeCents: Cents; holdsAfterCents: Cents; isLong: boolean }[];
  lowestCents: Cents | null;
  lowestMonth: IsoMonth | null;
}

/** POST /budget/{month}/fund-period (SPEC 4.6): fund the period on screen to Needed (the default) or to Plan. */
export interface FundPeriodRequest { categoryId: Id; scale: Scale; to: 'needed' | 'plan' }
/** `undoStepId` is null and `parts` empty when there was nothing to add. */
export interface FundPeriodResult { allocatedCents: Cents; parts: PeriodPart[]; month: BudgetMonth; undoStepId: Id | null }

/** What made a change to a month's allocation (SPEC 4.6, "Changes this month"). */
export type AllocationChangeKind = 'set' | 'movedOut' | 'movedIn' | 'fundedUnderfunded' | 'fundedPeriod' | 'undone' | 'redone' | 'fundedOthers' | 'returnedOnHide' | 'movedWithSpending' | 'fundedUntilPay';
/**
 * One line of a category's moves list, newest first. A `fundedUnderfunded` change names the category the money came from
 * (null: Unallocated); `fundedOthers` is that category's own change, naming none. Every line carries the server's figures before and after and the
 * difference. A `change` is a recorded change; a `gap` is a change the list cannot explain (an import, or something before
 * the list began, between two rows or after the newest); `opening` is what the category held before the list began;
 * `older`, in place of `opening` when there are more changes than are shown, is what the older changes (not shown) add up to.
 * On a change, a null `otherCategoryId` is Unallocated, and an id with a null `otherCategoryName` a category since deleted.
 */
export interface MoveLine {
  line: 'change' | 'gap' | 'opening' | 'older';
  id: Id | null; at: string | null; kind: AllocationChangeKind | null;
  beforeCents: Cents; afterCents: Cents; deltaCents: Cents;
  otherCategoryId: Id | null; otherCategoryName: string | null;
}
/** GET /budget/{month}/categories/{id}/moves: at most 200 changes, with the allocation as stored now. */
export interface CategoryMoves { month: IsoMonth; categoryId: Id; allocatedCents: Cents; lines: MoveLine[] }

/** POST /budget/{month}/moves (SPEC 4.6): a null side is Unallocated. */
export interface MoveRequest { fromCategoryId: Id | null; toCategoryId: Id | null; amountCents: Cents }

/**
 * What a hide did (POST /budget/{month}/hide, SPEC 4.6): the viewed month's Available it returned to Unallocated, the later
 * months' allocations it set to zero (added up), the viewed month, and the undo step of those changes (null when it changed
 * no allocation: a hide alone is not undone).
 */
export interface HideResult { returnedCents: Cents; laterCents: Cents; month: BudgetMonth; undoStepId: Id | null }
/** What hiding a group did (SPEC 4.6): as a hide, added up over every leaf it cleared, and how many categories it hid. */
export interface HideGroupResult { returnedCents: Cents; laterCents: Cents; hiddenCount: number; month: BudgetMonth; undoStepId: Id | null }

export interface FundUnderfundedResult {
  /** Null when nothing was allocated (SPEC 4.14). */
  undoStepId: Id | null;
  allocatedCents: Cents;
  funded: { categoryId: Id; amountCents: Cents }[];
  /** Categories it could not fund in full, and by how much they are still short. */
  leftShort: { categoryId: Id; amountCents: Cents }[];
  month: BudgetMonth;
  /**
   * With `fromCategoryId`: the source's own `underfundedCents` in the month as the write read it (0 when it is not short);
   * null (or absent) without one (SPEC 4.6).
   */
  sourceUnderfundedCents?: Cents | null;
}

export interface RunwayPay { scheduledItemId: Id; name: string; amountCents: Cents }

export interface Runway {
  /** `pays` are the pays landing in the period, by first date then name; `payCents` is their total. */
  periods: { start: IsoDate; end: IsoDate; label: string; payCents: Cents; pays: RunwayPay[] }[];
  /** A row with `isParent` is a category with line items: its cells are the server's sums of its line items' rows. */
  rows: { categoryId: Id; name: string; availableCents: Cents; isParent: boolean; cells: { neededCents: Cents; funded: boolean; hasBill: boolean }[] }[];
  fundedUntil: IsoDate;
}

// ---------- 4.7 Settings ----------

export interface Settings { weekCountWeekday: Weekday }

// ---------- 4.11 Import from YNAB ----------

/** A budget in YNAB that the pasted token can read (YNAB's API calls it a plan). Months are `yyyy-MM-dd` or null. */
export interface ImportPlanChoice { id: string; name: string; firstMonth: string | null; lastMonth: string | null }

/** Every import call carries the token in its body, never in a URL. The client never keeps the token (SPEC 4.11). */
export interface ImportPreviewRequest { token: string; planId: string; replaceAllocations?: boolean; paymentCategories?: ImportPaymentCategoryChoice[] }
/** The owner's choice of a YNAB category as a new card's or loan's payment category: both are YNAB's ids. */
export interface ImportPaymentCategoryChoice { accountId: string; categoryId: string }
export interface ImportApplyRequest extends ImportPreviewRequest { planHash: string }

export interface ImportKindCounts { created: number; updated: number; deleted: number; leftAlone: number }
export interface ImportReportCounts {
  accounts: ImportKindCounts; categoryGroups: ImportKindCounts; categories: ImportKindCounts; transactions: ImportKindCounts; allocations: ImportKindCounts;
}
/** One listed item: a stable code (grouped on screen) and the server's own words. */
export interface ImportReportItem { code: string; text: string; sourceId?: string | null }
/** An account's balance here after the plan against YNAB's, with the causes of any difference in words. */
export interface ImportBalanceLine { account: string; hereCents: number; sourceCents: number; causes: string[] }
/** A category whose Available this month differs from YNAB's: for information only. */
export interface ImportAvailableLine { category: string; hereCents: number; sourceCents: number }
/**
 * An account whose transactions in YNAB do not add up to YNAB's balance: a warning, not a stop. It comes across as its
 * transactions stand; `text` is the server's words for the owner. `matchesPart` is 'cleared' or 'uncleared' when the
 * transactions add up to that part of the balance instead.
 */
export interface ImportUnbalancedLine {
  accountId: string; account: string; transactionsCents: number; sourceCents: number; differenceCents: number;
  unapproved: number; matchesPart: 'cleared' | 'uncleared' | null; hereCents: number; text: string;
}
/** What an import will do (a preview) or did (an apply). Apply sends back `planHash` from the preview on screen. */
export interface ImportReport {
  planHash: string;
  firstImport: boolean;
  applied: boolean;
  counts: ImportReportCounts;
  items: ImportReportItem[];
  balances: ImportBalanceLine[];
  /** Accounts whose transactions in YNAB do not add up to YNAB's balance, on every preview where the gap still matters here. */
  unbalanced: ImportUnbalancedLine[];
  available: ImportAvailableLine[];
  /** Each new card or loan no category matched by name, in YNAB's order, with the choice this report was made with. */
  paymentChoices: ImportPaymentChoice[];
  /** Every YNAB category this run would otherwise create as an ordinary one, in YNAB's order. */
  paymentCandidates: ImportPaymentCandidate[];
}
export interface ImportPaymentChoice { accountId: string; accountName: string; kind: 'card' | 'loan'; categoryId: string | null }
/** `groupName` is the group it would have gone to here; `hidden` is whether YNAB hides it. */
export interface ImportPaymentCandidate { categoryId: string; name: string; groupName: string; hidden: boolean }

// ---------- 4.27 Loan simulator ----------
// The inputs are one body for a run, a saved scenario and the start from a loan; every box may be empty (null).

export type SimFrequency = 'weekly' | 'fortnightly' | 'monthly';
export interface SimDatedAmount { date: IsoDate | null; cents: number | null }
export interface SimRateChange { date: IsoDate | null; rateBasisPoints: number | null; fromLoan: boolean }
export interface SimBonus { cents: number | null; firstDate: IsoDate | null; growthBp: number | null; to: 'loan' | 'offset' }
/** `accountId` (SPEC 4.27): the open property tracking account whose value was copied in; null when typed in. */
export interface SimProperty { valueCents: number | null; growthBp: number | null; accountId?: Id | null }
export interface SimHeadroom { cents: number | null; maxLvrBp: number | null; byDate: IsoDate | null }
export interface SimRecycling {
  on: boolean; shareBp: number | null; fixedYearCents: number | null; maxLvrBp: number | null; rateBasisPoints: number | null;
  yieldBp: number | null; growthBp: number | null; taxBp: number | null;
}
export interface SimulationInputs {
  balanceCents: number | null;
  rateBasisPoints: number | null;
  frequency: SimFrequency | null;
  startDate: IsoDate | null;
  firstRepayment: IsoDate | null;
  termMonths: number | null;
  minimumCents: number | null;
  offsetCents: number | null;
  offsetMonthlyCents: number | null;
  repaymentCents: number | null;
  lumpSums: SimDatedAmount[] | null;
  rateChanges: SimRateChange[] | null;
  advanced: boolean | null;
  repaymentGrowthBp: number | null;
  offsetGrowthBp: number | null;
  bonus: SimBonus | null;
  redraws: SimDatedAmount[] | null;
  property: SimProperty | null;
  headroom: SimHeadroom | null;
  recycling: SimRecycling | null;
}

/** Whole months between two dates. */
export interface SimDuration { years: number; months: number }
export interface SimTerm { periods: number; endDate: IsoDate; minimumCents: number }
export interface SimTiles {
  paidOff: IsoDate | null; paidOffIn: SimDuration | null; effectivelyPaidOff: IsoDate | null; minimumPaidOff: IsoDate | null; cleared: boolean;
  timeSaved: SimDuration; totalInterestCents: number; minimumTotalInterestCents: number; interestSavedCents: number;
  repaymentNowCents: number; minimumNowCents: number; aboveMinimumCents: number;
}
export interface SimPoint {
  date: IsoDate; balanceCents: number; offsetCents: number; netOwingCents: number; interestToDateCents: number; paidToDateCents: number;
  propertyCents: number; splitCents: number; portfolioCents: number; lvrBp: number | null;
}
export interface SimSeries { minimum: SimPoint[]; strategy: SimPoint[]; withoutRecycling: SimPoint[] | null; holdingBack: SimPoint[] | null }
export interface SimMilestones {
  effectivelyPaidOff: IsoDate | null; paidOff: IsoDate | null; below75: IsoDate | null; below50: IsoDate | null; below25: IsoDate | null;
  offsetHalf: IsoDate | null; totalRepaidCents: number; interestShareBp: number;
}
export interface SimYear {
  fy: number; repaidCents: number; interestCents: number; principalCents: number; closingCents: number; offsetCents: number;
  netOwingCents: number; propertyCents: number; lvrBp: number | null; splitCents: number; portfolioCents: number;
}
export interface SimPropertyAt { date: IsoDate; valueCents: number; lvrBp: number; equityCents: number }
export interface SimPropertyResult { today: SimPropertyAt; in5Years: SimPropertyAt; atPayoff: SimPropertyAt; usableTodayCents: number; usableIn5YearsCents: number }
export interface SimHeadroomResult {
  fitsOn: IsoDate | null; fitsIn: SimDuration | null; headroomThenCents: number | null; lvrAfterBp: number | null; bestCents: number; bestOn: IsoDate;
  byDate: IsoDate | null; byDateCents: number | null; byDateValueCents: number | null; byDateDebtCents: number | null; byDateLvrBp: number | null;
  series: { date: IsoDate; headroomCents: number }[];
}
export interface SimSellDown {
  date: IsoDate; in: SimDuration; portfolioCents: number; cgtCents: number; splitCents: number; netHomeLoanCents: number;
  comparedWith: IsoDate; change: SimDuration & { earlier: boolean };
}
export interface SimRecyclingResult {
  paidOffWithout: IsoDate | null; paidOffChange: SimDuration & { later: boolean }; portfolioCents: number; recycledCents: number; incomeCents: number;
  splitCents: number; splitInterestCents: number; refundsCents: number; taxPaidCents: number; outOfPocketCents: number;
  netPositionVsWithoutCents: number; sellDown: SimSellDown | null;
}
export interface SimIgnored { kind: 'lumpSum' | 'redraw' | 'rateChange'; date: IsoDate }
/** Everything a run answers (SPEC 4.27, "What a run answers"): every figure the page draws. */
export interface SimulationResult {
  term: SimTerm; tiles: SimTiles; series: SimSeries; milestones: SimMilestones; years: SimYear[];
  property: SimPropertyResult | null; headroom: SimHeadroomResult | null; recycling: SimRecyclingResult | null; ignored: SimIgnored[];
}
/** GET /accounts/{id}/loan-simulator/start: the Simple inputs from what the budget holds, and the boxes it could not fill. */
export interface SimulationStart { inputs: SimulationInputs; missing: ('rate' | 'repayment' | 'offset')[] }
export interface LoanScenarioListItem { id: Id; name: string; accountId: Id | null; accountName: string | null; updatedAt: string }
/** `inputs` is null when the stored inputs no longer read. */
export interface LoanScenario { id: Id; name: string; accountId: Id | null; revision: number; inputs: SimulationInputs | null }

// ---------- 4.28 Reports ----------
// Four reads over the budget's own figures; every figure, total, share, average, date and change is the server's.

/** The tabs of the reports page, which are also the report endpoints' names. */
export type ReportTab = 'profit-loss' | 'net-worth' | 'spending' | 'balances';
/**
 * A report's filters as the address holds them, under the API's own names, sent exactly as given. A filter left out is
 * undefined (the server's default); `accounts: ''` reads no account; a filter the address gives more than once is a list,
 * which the server refuses.
 */
export type ReportFilterValue = string | string[];
export interface ReportFilters { range?: ReportFilterValue; from?: ReportFilterValue; to?: ReportFilterValue; accounts?: ReportFilterValue; by?: ReportFilterValue; focus?: ReportFilterValue; month?: ReportFilterValue }
/** What every report answers first: the dates the server worked out, the accounts it read, and whether `all` was cut. */
export interface ReportBase { from: IsoDate; to: IsoDate; accountIds: Id[]; cut: boolean }
/** A month column, `yyyy-MM`; whole when the range covers it from its first day to its last. */
export interface ReportMonth { month: IsoMonth; whole: boolean }
/** A row's figures: one per month column, the total, and the average of the whole months (null with none). */
export interface ReportFigures { months: Cents[]; totalCents: Cents; averageCents: Cents | null }
export interface ReportIncomeRow extends ReportFigures { key: string; name: string }
export interface ReportSpendingRow extends ReportFigures { key: string; name: string; items: ReportSpendingRow[] | null }
export interface ReportSpendingGroup extends ReportFigures { groupId: Id; name: string; categories: ReportSpendingRow[] }
export interface ProfitLossReport extends ReportBase {
  months: ReportMonth[];
  income: ReportFigures & { rows: ReportIncomeRow[] };
  spending: ReportFigures & { groups: ReportSpendingGroup[]; uncategorised: (ReportFigures & { key: string }) | null };
  net: ReportFigures;
}
export interface NetWorthPoint { assetsCents: Cents; debtsCents: Cents; netCents: Cents }
export interface NetWorthAccount { accountId: Id; name: string; group: AccountGroup; isClosed: boolean; side: 'assets' | 'debts'; openingCents: Cents; months: Cents[] }
/** A part Net worth's table folds: its accounts and their figures, from the server, signed as its side shows them. */
export interface NetWorthPart { side: 'assets' | 'debts'; part: 'cash' | 'tracking' | 'open' | 'closed'; accountIds: Id[]; openingCents: Cents; months: Cents[] }
export interface NetWorthReport extends ReportBase {
  opening: NetWorthPoint & { date: IsoDate };
  months: (NetWorthPoint & { month: IsoMonth })[];
  accounts: NetWorthAccount[];
  parts: NetWorthPart[];
  changeCents: Cents;
}
export interface SpendingItem { key: string; name: string; totalCents: Cents; shareBp: number }
/** One spending line of the chosen item: a split line under its parent's id with its own memo; a refund is below zero. */
export interface SpendingTransaction {
  transactionId: Id; accountId: Id; accountName: string; date: IsoDate; payeeName: string; categoryName: string; memo: string; cents: Cents;
}
/** The chosen item's lines in one month column (`month`) or the whole range (null): `count` and `totalCents` cover every line, `rows` the newest 200. */
export interface SpendingTransactions { month: string | null; count: number; totalCents: Cents; rows: SpendingTransaction[] }
export interface SpendingFocus {
  key: string; name: string; months: (ReportMonth & { cents: Cents })[]; averageCents: Cents | null; transactions: SpendingTransactions;
}
export interface SpendingReport extends ReportBase { items: SpendingItem[]; totalCents: Cents; restCents: Cents; restCount: number; focus: SpendingFocus | null }
export interface BalancePoint { date: IsoDate; cents: Cents }
export interface BalancesReport extends ReportBase {
  accounts: { accountId: Id; name: string; group: AccountGroup; points: BalancePoint[] }[];
  combined: { points: BalancePoint[] };
}
export interface ReportAnswers { 'profit-loss': ProfitLossReport; 'net-worth': NetWorthReport; spending: SpendingReport; balances: BalancesReport }
