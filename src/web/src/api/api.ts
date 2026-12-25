// One function per endpoint in docs/SPEC.md section 4. The HTTP client and the
// fixtures both implement this interface. Instance endpoints are on `Api`; the
// budget-data endpoints (under /api/budgets/{budgetId}, SPEC 4.10) are on the
// `BudgetApi` that `forBudget(id)` returns.
import type {
  AssistantChangesRequest, AssistantChecked, AssistantCheckedRequest, AssistantKeyMade, AssistantKeyRequest, AssistantPayeesRequest, AssistantView,
  Account, AccountOrderRequest, CategoryOrderRequest, AllAccountsList, AllAccountsQuery, AllocationMoves, AuthConfig, Budget, BudgetGrant, CopyFrom, CreatedBudget, BudgetMonth, BulkRequest, BulkResult, MergeTransactionsRequest, CategoryGroup, CategoryGroupRequest, CategoryGroupSummary,
  CategorySummary, StarterResult, CategoryTransaction, CreateAccountRequest, CreateCategoryRequest, CreateTransactionRequest,
  CreateUserRequest, DeleteResult, FundUnderfundedResult, FundUntilPayResult, HideResult, MoveRequest, UndoResult, Id, IngestRequest, IngestResult, IsoMonth, LoginRequest, Me, Mode, NeedRequest,
  Payee, PayeeDetail, DeleteUnusedPayeesResult, UpdatePayeeRequest, PayeeRuleKind, PayeeRuleAnswer, UpdatePayeeRuleRequest, ProviderTest, ReconcileRequest, SchedulePreview, SchedulePreviewRequest, SignInSettings, SignInSettingsUpdate, ReconcileResult, Register, RegisterQuery, Runway, Scale, ScheduledItem, ScheduledItemRequest,
  Settings, SetupRequest, Transaction, UpdateAccountRequest, UpdateCategoryRequest, UpdateTransactionRequest, EditTransactionRequest,
  UpdateUserRequest, UserSummary, Valuation, VersionView, ValuationEdit, ValuationHistory, ValuationRequest,
  FundPeriodRequest, FundPeriodResult, CategoryMoves,
  CategoryNeed, NeedPreview, HideGroupResult, MergeRequest, MergeView,
  BankFeed, BankFeedKeysRequest, BankFeedApp, BankAccountChoice, BankConnection, BankFeedLinkView, BankLinkMoved, LoanAtBank, LoanRate, LoanRateRequest, BankLinkRequest,
  LoanScenario, LoanScenarioListItem, SimulationInputs, SimulationResult, SimulationStart, ReportAnswers, ReportFilters, ReportTab,
  FileImportPreview, FileImportPreviewRequest, FileImportRequest, FileImportResult,
  FreshSignIn, SignInProof, SecondFactorView, SecondFactorStart, BackupCodes, ImportApplyRequest, ImportPlanChoice, ImportPreviewRequest, ImportReport, ProblemDetails, AcceptInviteRequest, CreateInviteRequest, Invite, InviteLookup, InviteOidcStartRequest, InviteWithToken, UpdateMeRequest,
} from './types';

export interface Api {
  /** The budget-data endpoints of one budget. */
  forBudget(budgetId: Id): BudgetApi;

  /** 4.16: the running version, for the side panel. Signed in only. A check for updates aborts a read past its deadline. */
  getVersion(signal?: AbortSignal): Promise<VersionView>;
  /**
   * 4.36: Install, on Windows with an update ready, administrators only; 202 once the tray has taken the request, with
   * `from` (the server's own running version) and `version` (the one the tray installs).
   */
  installUpdate(): Promise<{ from: string; version: string }>;
  /**
   * 4.36: Check for updates, administrators only; 202 once a check is asked for (at most once a minute), with `since`, the
   * server's moment for it. The version read's `lastCheck` then says how it ended once its `at` is at or after `since`.
   */
  checkForUpdates(): Promise<{ since: string }>;
  /** 4.36: whether the server answers GET /api/health at all; false on any failure, never throws. */
  serverAnswers(): Promise<boolean>;
  /** 4.36: the version read while installing; a 401 is thrown as it is, without sending the browser to sign in. */
  pollVersion(): Promise<VersionView>;

  // 4.10 Budgets
  /** The budgets the caller may see, by name. */
  listBudgets(): Promise<Budget[]>;
  /** With `from`, the budget starts from another (SPEC 4.43); send it only when a budget is chosen and something is ticked. */
  createBudget(name: string, from?: CopyFrom): Promise<CreatedBudget>;
  renameBudget(id: Id, name: string): Promise<Budget>;
  /** Needs the name typed exactly and a fresh sign-in. */
  deleteBudget(id: Id, body: { confirmName: string; proof?: SignInProof }): Promise<void>;
  /** Replaces the budgets a person has been given, each with its access; giving more than they have needs a fresh sign-in (SPEC 4.39). Returns the user as GET /users does. */
  setUserBudgets(userId: Id, body: { budgets: BudgetGrant[]; proof?: SignInProof }): Promise<UserSummary>;

  // 4.1 Sign-in
  getAuthConfig(): Promise<AuthConfig>;
  setup(body: SetupRequest): Promise<void>;
  login(body: LoginRequest): Promise<void>;
  /** The phone app's swap of a single sign-on code for a session (SPEC 4.41). The website never calls it. */
  appSession(body: { code: string; verifier: string }): Promise<void>;
  logout(): Promise<void>;
  /** POST /auth/logout/everywhere: ends every session of the signed-in person, this one included (SPEC 4.1d). */
  logoutEverywhere(): Promise<void>;
  /** The session check on load. Rejects with a 401 ApiError when signed out, without redirecting. */
  getMe(): Promise<Me>;
  /** GET /auth/oidc/start is a browser redirect, so this returns its URL rather than fetching it. */
  oidcStartUrl(returnUrl: string): string;
  listUsers(): Promise<UserSummary[]>;
  createUser(body: CreateUserRequest): Promise<UserSummary>;
  updateUser(id: Id, body: UpdateUserRequest): Promise<UserSummary>;

  // 4.1a Sign-in settings (admin) and the signed-in user's own single-sign-on link
  getSignInSettings(): Promise<SignInSettings>;
  updateSignInSettings(body: SignInSettingsUpdate): Promise<SignInSettings>;
  testSignInProvider(issuer: string): Promise<ProviderTest>;
  /** 4.1c: the file goes as the raw body; the server decides its kind from the bytes. No fresh sign-in. */
  uploadSignInIcon(file: Blob): Promise<SignInSettings>;
  removeSignInIcon(): Promise<SignInSettings>;
  /** GET /auth/oidc/reauth/start is a browser redirect: the single-sign-on proof of a fresh sign-in. */
  oidcReauthUrl(returnUrl: string): string;
  /** "Connect single sign-on": returns the address to send the browser to. Needs a fresh sign-in, like a settings change. */
  startOidcLink(body: { proof?: SignInProof; returnUrl: string }): Promise<{ url: string }>;
  unlinkOidc(body: { proof?: SignInProof }): Promise<void>;

  // 4.1b People, invites and your own account
  /** Your own name, or your own password (which needs a fresh sign-in). Returns the GET /auth/me shape. */
  updateMe(body: UpdateMeRequest): Promise<Me>;
  // 4.45 Two-step sign-in
  getSecondFactor(): Promise<SecondFactorView>;
  /** Needs a fresh sign-in; a new secret each time, replacing one not yet confirmed. */
  startSecondFactor(body: { proof?: SignInProof }): Promise<SecondFactorStart>;
  /** Turns it on, ends every other session and answers the ten backup codes, once. */
  confirmSecondFactor(code: string): Promise<BackupCodes>;
  /** Ten new ones, every old one gone. Needs a fresh sign-in. */
  newBackupCodes(body: { proof?: SignInProof }): Promise<BackupCodes>;
  /** Needs the password and a code. */
  turnOffSecondFactor(body: { proof?: SignInProof }): Promise<void>;
  /** For someone else, by an administrator. Returns the user as GET /users does. */
  turnOffSecondFactorFor(userId: Id, body: { proof?: SignInProof }): Promise<UserSummary>;
  listInvites(): Promise<Invite[]>;
  createInvite(body: CreateInviteRequest): Promise<InviteWithToken>;
  renewInvite(id: Id, body: { proof?: SignInProof }): Promise<InviteWithToken>;
  cancelInvite(id: Id): Promise<void>;
  /** Anonymous. The token travels only in the body, never in a URL. */
  lookupInvite(token: string): Promise<InviteLookup>;
  acceptInvite(body: AcceptInviteRequest): Promise<void>;
  /** Anonymous: returns the provider address for the browser to go to. */
  startInviteOidc(body: InviteOidcStartRequest): Promise<{ url: string }>;

  // Bank feed (admin; docs/SPEC.md 4.17)
  getBankFeed(): Promise<BankFeed>;
  /** Makes (or, with `replace`, replaces) the bank feed keys. Needs a fresh sign-in. Answers the GET shape. */
  makeBankFeedKeys(body: BankFeedKeysRequest): Promise<BankFeed>;
  /** The two IDs openfeed's developer portal shows (docs/SPEC.md 4.18). Answers the GET shape. */
  setBankFeedApp(body: BankFeedApp): Promise<BankFeed>;
}

/** Everything under /api/budgets/{budgetId}: one budget's data (SPEC 4.10). */
export interface BudgetApi {
  readonly budgetId: Id;

  // 4.2 Accounts
  listAccounts(): Promise<Account[]>;
  createAccount(body: CreateAccountRequest): Promise<Account>;
  updateAccount(id: Id, body: UpdateAccountRequest): Promise<Account>;
  closeAccount(id: Id): Promise<Account>;
  reopenAccount(id: Id): Promise<Account>;
  /** Saves one group's open accounts in their new order, whole (SPEC 4.32); 409 `order_changed` when the list is not exactly them. */
  orderAccounts(body: AccountOrderRequest): Promise<void>;
  /** A loan's rates (SPEC 4.25): each answers the list as it then stands, oldest first. Adding replaces the one starting that day. */
  listLoanRates(accountId: Id): Promise<LoanRate[]>;
  addLoanRate(accountId: Id, body: LoanRateRequest): Promise<LoanRate[]>;
  removeLoanRate(accountId: Id, rateId: Id): Promise<LoanRate[]>;
  reconcileAccount(id: Id, body: ReconcileRequest): Promise<ReconcileResult>;
  /** A tracking account's valuations as a history (SPEC 4.29). */
  getValuations(accountId: Id): Promise<ValuationHistory>;
  addValuation(accountId: Id, body: ValuationRequest): Promise<Valuation>;
  editValuation(id: Id, body: ValuationEdit): Promise<Valuation>;
  deleteValuation(id: Id): Promise<void>;

  // 4.18 Bank feed (admin)
  /** Starts connecting a bank: the address to send the browser to. openfeed returns to `returnTo` (a page of this budget). */
  connectBank(body: { returnTo: string }): Promise<{ authorizationUrl: string }>;
  listBankConnections(): Promise<BankConnection[]>;
  /** Removes a connection and its links; every imported row stays. */
  removeBankConnection(id: Id): Promise<void>;
  /** The unlinked bank accounts of working connections, read live. */
  listBankAccounts(): Promise<BankAccountChoice[]>;
  linkBank(accountId: Id, body: BankLinkRequest): Promise<BankFeedLinkView>;
  /** Moves a link's start date earlier, bringing in the bank's rows from the gap. */
  moveBankStart(accountId: Id, body: { startDate: string }): Promise<BankLinkMoved>;
  /** Stops the account's feed; every imported row stays. */
  unlinkBank(accountId: Id): Promise<void>;
  /** The loan's figures at its bank, read live (SPEC 4.25). */
  readLoanAtBank(accountId: Id): Promise<LoanAtBank>;
  /** Sync now. */
  syncBank(accountId: Id): Promise<BankFeedLinkView>;

  // 4.40 AI assistant (admin): this budget's read-only key. Each write names the key on screen; 409 `assistant_changed` when it is not the working one.
  getAssistant(): Promise<AssistantView>;
  makeAssistantKey(body: AssistantKeyRequest): Promise<AssistantKeyMade>;
  setAssistantPayees(body: AssistantPayeesRequest): Promise<AssistantView>;
  turnOffAssistant(): Promise<void>;
  /** 4.42: let it categorise and approve; needs payees (409 `assistant_needs_payees`), and a fresh sign-in to turn on. */
  setAssistantChanges(body: AssistantChangesRequest): Promise<AssistantView>;
  /** 4.42 Checked: removes the marks named (someone who can edit). Records no undo step. */
  assistantChecked(body: AssistantCheckedRequest): Promise<AssistantChecked>;

  // 4.27 Loan simulator: a projection that reads loans and writes only scenarios.
  /** Runs the inputs; reads and writes nothing. A refusal is a 400 `simulation_invalid` with words naming the box. */
  runLoanSimulation(inputs: SimulationInputs, signal?: AbortSignal): Promise<SimulationResult>;
  /** The Simple inputs from what the budget holds about one of its loans, and the boxes it could not fill. */
  startLoanSimulation(accountId: Id): Promise<SimulationStart>;
  listLoanScenarios(): Promise<LoanScenarioListItem[]>;
  getLoanScenario(id: Id): Promise<LoanScenario>;
  /** 409 `scenario_name_taken`, `scenario_limit` or `scenario_busy`; 400 for a name or account refused. */
  createLoanScenario(body: { name: string; accountId: Id | null; inputs: SimulationInputs }): Promise<LoanScenario>;
  /** Written with the revision it was opened at: 409 `scenario_changed` when stale, `scenario_name_taken` for a name in use. */
  replaceLoanScenario(id: Id, body: { name: string; inputs: SimulationInputs; revision: number }): Promise<LoanScenario>;
  deleteLoanScenario(id: Id): Promise<void>;

  // 4.28 Reports: four reads that change nothing. A refusal is a 400 `bad_query` whose words the page shows.
  getReport<T extends ReportTab>(tab: T, filters: ReportFilters, signal?: AbortSignal): Promise<ReportAnswers[T]>;

  // 4.3 Categories, needs and scheduled items
  listCategories(): Promise<CategoryGroup[]>;
  createCategoryGroup(body: CategoryGroupRequest & { name: string }): Promise<CategoryGroupSummary>;
  updateCategoryGroup(id: Id, body: CategoryGroupRequest): Promise<CategoryGroupSummary>;
  createCategory(body: CreateCategoryRequest): Promise<CategorySummary>;
  /** Adds the suggested list (SPEC 4.38) to a budget with no category of its own; otherwise 409 `starter_has_categories`. */
  addStarterCategories(): Promise<StarterResult>;
  updateCategory(id: Id, body: UpdateCategoryRequest): Promise<CategorySummary>;
  deleteCategory(id: Id): Promise<void>;
  /** Saves every group in its new order, whole (SPEC 4.32), with `from`, the groups as the client saw them; 409 `order_changed` when the list is not exactly them or `from` is stale. */
  orderCategoryGroups(ids: Id[], from: Id[]): Promise<void>;
  /** Saves a group's top-level categories, or a category's line items, in their new order, whole (SPEC 4.32). */
  orderCategories(body: CategoryOrderRequest): Promise<void>;
  /** Deletes a group with no categories at all (SPEC 4.9); a payment group never. */
  deleteCategoryGroup(id: Id): Promise<void>;
  /** Runs the merge's rules and saves nothing: what would move, or the refusal the merge would give. */
  previewMergeCategory(id: Id, intoId: Id): Promise<MergeView>;
  /** Merges `id` into `body.intoId` (SPEC 4.9, "Merging a category"): one write, not undone. */
  mergeCategory(id: Id, body: MergeRequest): Promise<MergeView>;
  /** A category's need, read and written as one (SPEC 4.9). The PUT answers with the need as stored. */
  getNeed(categoryId: Id): Promise<CategoryNeed>;
  setNeed(categoryId: Id, body: NeedRequest): Promise<CategoryNeed>;
  /** Runs the PUT's own code without saving: the dates and schedule it would store. */
  previewNeed(categoryId: Id, body: NeedRequest): Promise<NeedPreview>;
  categoryTransactions(categoryId: Id, limit?: number): Promise<CategoryTransaction[]>;
  listScheduledItems(): Promise<ScheduledItem[]>;
  createScheduledItem(body: ScheduledItemRequest): Promise<ScheduledItem>;
  updateScheduledItem(id: Id, body: Partial<ScheduledItemRequest>): Promise<ScheduledItem>;
  deleteScheduledItem(id: Id): Promise<void>;
  /** The first occurrences on or after startDate (default 6, at most 24). An invalid schedule is a 400 with the reason. */
  previewSchedule(body: SchedulePreviewRequest): Promise<SchedulePreview>;

  // 4.4 Transactions
  getRegister(accountId: Id, query: RegisterQuery, signal?: AbortSignal): Promise<Register>;
  /** All accounts: every open account's rows, filtered and paged, with totals (bad_query 400, filter_not_found 404). */
  listAllTransactions(query: AllAccountsQuery): Promise<AllAccountsList>;
  createTransaction(body: CreateTransactionRequest): Promise<Transaction>;
  updateTransaction(id: Id, body: UpdateTransactionRequest): Promise<Transaction>;
  /** `unlock`: Unlock and delete on a reconciled row (owner, 8 December 2026): the unlock and the delete are one write. */
  deleteTransaction(id: Id, unlock?: boolean): Promise<DeleteResult>;
  bulkTransactions(body: BulkRequest): Promise<BulkResult>;
  /**
   * Merge (SPEC 4.19): the typed row becomes the match of the bank row, which goes; answers the typed row with its undo step.
   * A pair that does not qualify is a 400 `merge_not_possible` naming the first rule broken.
   */
  mergeTransactions(body: MergeTransactionsRequest): Promise<Transaction>;
  /** Unmatch (SPEC 4.19): the typed row as it was, the bank row back on its own; anything but a proposed match is a 409 `unmatch_not_possible`. */
  unmatchTransaction(id: Id): Promise<Transaction>;
  /** What a PATCH would move of past months' allocations (SPEC 4.4): the write's own code, nothing saved; its refusals too. */
  previewTransactionMoves(id: Id, body: EditTransactionRequest): Promise<AllocationMoves>;
  /** What a bulk setCategory would move of past months' allocations (SPEC 4.4), nothing saved; its refusals too. */
  previewBulkMoves(body: BulkRequest): Promise<AllocationMoves>;

  // 4.14 Undo and redo: only the caller's own steps; neither takes a body.
  undoStep(id: Id): Promise<UndoResult>;
  redoStep(id: Id): Promise<UndoResult>;
  searchPayees(query: string): Promise<Payee[]>;

  // 4.12 Managing payees (anyone who can see the budget)
  /** Every payee, by name, with its transaction count and other names. */
  listAllPayees(): Promise<PayeeDetail[]>;
  updatePayee(id: Id, body: UpdatePayeeRequest): Promise<PayeeDetail>;
  /** Moves every row and name of `id` to `intoId` and deletes `id`. Returns the payee merged into. */
  mergePayee(id: Id, intoId: Id): Promise<PayeeDetail>;
  /** Refused (409) while any transaction uses it. */
  deletePayee(id: Id): Promise<void>;
  /** Deletes every payee the server marks `unused`, with its names, in one save; a clash, or a number unused that is not `expectedCount` (409 `unused_count_changed`), deletes nothing. */
  deleteUnusedPayees(expectedCount: number): Promise<DeleteUnusedPayeesResult>;
  /** Refused (409) for the payee's own name. */
  removePayeeName(id: Id, nameId: Id): Promise<PayeeDetail>;
  /** Adds a payee rule (SPEC 4.12, "Payee rules"); a kind and text another rule has is 409 `payee_rule_exists`. Applies the rules to waiting rows. */
  addPayeeRule(payeeId: Id, kind: PayeeRuleKind, text: string): Promise<PayeeRuleAnswer>;
  updatePayeeRule(id: Id, body: UpdatePayeeRuleRequest): Promise<PayeeRuleAnswer>;
  /** Removes a rule; moves no row. */
  deletePayeeRule(id: Id): Promise<void>;

  // 4.31 Bank file import: multipart, the file as the `file` part. A preview writes nothing.
  previewFileImport(accountId: Id, body: FileImportPreviewRequest): Promise<FileImportPreview>;
  /** A different plan is 409 `file_import_changed`; a pull on the account's bank feed is 409 `bank_feed_busy`. No undo step. */
  importFile(accountId: Id, body: FileImportRequest, signal?: AbortSignal): Promise<FileImportResult>;

  // 4.5 Ingest
  ingest(accountId: Id, body: IngestRequest): Promise<IngestResult>;

  // 4.6 Budget
  getBudget(month: IsoMonth, scale: Scale, mode: Mode): Promise<BudgetMonth>;
  setAllocation(month: IsoMonth, categoryId: Id, allocatedCents: number, scale?: Scale, mode?: Mode): Promise<BudgetMonth>;
  /** Moves money between two categories, or one and Unallocated, in the month named: one undo step. Never refused for want of money. */
  moveMoney(month: IsoMonth, body: MoveRequest, scale?: Scale, mode?: Mode): Promise<BudgetMonth>;
  /**
   * Hides a category, clearing it out from the month named on (SPEC 4.6, "Hide"): that month's Available and every later
   * month's allocation go back to Unallocated (one undo step), in one write with the hide.
   */
  hideCategory(month: IsoMonth, categoryId: Id, scale?: Scale, mode?: Mode): Promise<HideResult>;
  /** Hides every shown category of a group, clearing each out from the month named on as a hide does: one write (SPEC 4.6). */
  hideCategoryGroup(month: IsoMonth, groupId: Id, scale?: Scale, mode?: Mode): Promise<HideGroupResult>;
  /**
   * `belowZero` funds every target in full and lets Unallocated go below zero, by the person's choice; `fromCategoryId`
   * takes the money from that category's spare instead of Unallocated (SPEC 4.6). Never both.
   */
  fundUnderfunded(month: IsoMonth, categoryIds?: Id[], scale?: Scale, mode?: Mode, belowZero?: boolean, fromCategoryId?: Id): Promise<FundUnderfundedResult>;
  /**
   * Fund until next pay (SPEC 4.6): only in today's month; `belowZero` funds everything, `fromCategoryId` takes the money from
   * that category's spare. Never both. The server works every figure out. One undo step.
   */
  fundUntilPay(month: IsoMonth, mode?: Mode, belowZero?: boolean, fromCategoryId?: Id): Promise<FundUntilPayResult>;
  /** Funds the period on screen (SPEC 4.6): `month` and `body.scale` are the read's; the server works the parts out. One undo step. */
  fundPeriod(month: IsoMonth, body: FundPeriodRequest, mode?: Mode): Promise<FundPeriodResult>;
  getRunway(month: IsoMonth, scale: Scale): Promise<Runway>;
  /** The changes made to one category's allocation in the month, newest first, with the lines that prove the chain. */
  categoryMoves(month: IsoMonth, categoryId: Id): Promise<CategoryMoves>;

  // 4.7 Settings
  updateSettings(body: Settings): Promise<Settings>;

  // 4.11 Import from YNAB (admin only). The token goes straight from its form field into the body and nowhere else.
  ynabPlans(token: string): Promise<ImportPlanChoice[]>;
  /** Writes nothing. */
  ynabPreview(body: ImportPreviewRequest): Promise<ImportReport>;
  /** A 409 `plan-changed` applied nothing and carries the new report in `ApiError.problem.report`. */
  ynabApply(body: ImportApplyRequest, signal?: AbortSignal): Promise<ImportReport>;
}

/** An error response from the API, carrying the problem details' human `detail`. */
export class ApiError extends Error {
  readonly status: number;
  /** Set on a 403 that asks for a fresh sign-in: what proof the server wants. */
  readonly freshSignIn: FreshSignIn | null;
  /** The problem's fixed `code`, if it had one (for example `budget_not_found`). */
  readonly code: string | null;
  /** The whole problem body, for a refusal that carries more than words (an import's `plan-changed` report). */
  readonly problem: ProblemDetails | null;
  constructor(status: number, message: string, freshSignIn: FreshSignIn | null = null, code: string | null = null, problem: ProblemDetails | null = null) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.freshSignIn = freshSignIn;
    this.code = code;
    this.problem = problem;
  }
}

/** The code on the 404 for a budget that does not exist or that the caller may not see (SPEC 4.10). */
export const BUDGET_NOT_FOUND = 'budget_not_found';

/** The code on the 403 for a write by someone who may only view the budget (SPEC 4.39). */
export const BUDGET_VIEW_ONLY = 'budget_view_only';

/**
 * The codes on a refused undo or redo (SPEC 4.14) that mean that step can never be used: the client shows the detail and
 * drops the step. Any other refusal keeps it.
 */
export const UNDO_DROP_CODES: readonly string[] = ['undo_step_gone', 'undo_stale', 'undo_refused'];
export const isUndoStepDead = (e: unknown): boolean => e instanceof ApiError && e.code !== null && UNDO_DROP_CODES.includes(e.code);

const TOO_MANY_CODES = 'second_factor_tries';
const CODE_REFUSALS: readonly (string | null)[] = ['second_factor_wrong', TOO_MANY_CODES, 'second_factor_unreadable'];

/** Whether an error refuses the code just sent (SPEC 4.45), so another may be typed, a backup code included. */
export const isCodeRefused = (e: unknown) => e instanceof ApiError && CODE_REFUSALS.includes(e.code);
/** Whether an error asks for a fresh sign-in, or refuses the code of one: the request stays held and the question open. */
export const asksForProof = (e: unknown): e is ApiError => e instanceof ApiError && ((e.status === 403 && e.freshSignIn !== null) || e.code === TOO_MANY_CODES);

/** Whether an error says the budget itself is gone or out of sight, as opposed to an ordinary missing row. */
export function isBudgetNotFound(e: unknown): boolean {
  return e instanceof ApiError && e.status === 404 && e.code === BUDGET_NOT_FOUND;
}

/** The words to show for a failed request: the server's own detail, or a plain fallback when it never answered. */
export function errorText(e: unknown, fallback = 'Could not reach the server. Try again.'): string {
  return e instanceof ApiError ? e.message : fallback;
}
