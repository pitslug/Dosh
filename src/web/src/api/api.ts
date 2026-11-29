// One function per endpoint in docs/SPEC.md section 4. The HTTP client and the
// fixtures both implement this interface.
import type {
  Account, AuthConfig, BudgetMonth, BulkRequest, BulkResult, Category, CategoryGroup, CategoryGroupRequest,
  CategoryRequest, CreateAccountRequest, CreateTransactionRequest, CreateUserRequest, FundUnderfundedResult, Id,
  IngestRequest, IngestResult, IsoMonth, LoginRequest, Me, Mode, NeedRequest, Payee, ReconcileRequest,
  ReconcileResult, Register, RegisterQuery, Runway, Scale, ScheduledItem, ScheduledItemRequest, Settings,
  SetupRequest, Transaction, UpdateAccountRequest, UpdateTransactionRequest, UpdateUserRequest, UserSummary,
} from './types';

export interface Api {
  // 4.1 Sign-in
  getAuthConfig(): Promise<AuthConfig>;
  setup(body: SetupRequest): Promise<void>;
  login(body: LoginRequest): Promise<void>;
  logout(): Promise<void>;
  getMe(): Promise<Me>;
  /** GET /auth/oidc/start is a browser redirect, so this returns its URL rather than fetching it. */
  oidcStartUrl(returnUrl: string): string;
  listUsers(): Promise<UserSummary[]>;
  createUser(body: CreateUserRequest): Promise<UserSummary>;
  updateUser(id: Id, body: UpdateUserRequest): Promise<UserSummary>;

  // 4.2 Accounts
  listAccounts(): Promise<Account[]>;
  createAccount(body: CreateAccountRequest): Promise<Account>;
  updateAccount(id: Id, body: UpdateAccountRequest): Promise<Account>;
  closeAccount(id: Id): Promise<Account>;
  reopenAccount(id: Id): Promise<Account>;
  reconcileAccount(id: Id, body: ReconcileRequest): Promise<ReconcileResult>;

  // 4.3 Categories, needs and scheduled items
  listCategories(): Promise<CategoryGroup[]>;
  createCategoryGroup(body: CategoryGroupRequest): Promise<CategoryGroup>;
  updateCategoryGroup(id: Id, body: CategoryGroupRequest): Promise<CategoryGroup>;
  createCategory(body: CategoryRequest): Promise<Category>;
  updateCategory(id: Id, body: CategoryRequest): Promise<Category>;
  deleteCategory(id: Id): Promise<void>;
  setNeed(categoryId: Id, body: NeedRequest): Promise<void>;
  listScheduledItems(): Promise<ScheduledItem[]>;
  createScheduledItem(body: ScheduledItemRequest): Promise<ScheduledItem>;
  updateScheduledItem(id: Id, body: Partial<ScheduledItemRequest>): Promise<ScheduledItem>;
  deleteScheduledItem(id: Id): Promise<void>;

  // 4.4 Transactions
  getRegister(accountId: Id, query: RegisterQuery): Promise<Register>;
  createTransaction(body: CreateTransactionRequest): Promise<Transaction>;
  updateTransaction(id: Id, body: UpdateTransactionRequest): Promise<Transaction>;
  deleteTransaction(id: Id): Promise<void>;
  bulkTransactions(body: BulkRequest): Promise<BulkResult>;
  searchPayees(query: string): Promise<Payee[]>;

  // 4.5 Ingest
  ingest(accountId: Id, body: IngestRequest): Promise<IngestResult>;

  // 4.6 Budget
  getBudget(month: IsoMonth, scale: Scale, mode: Mode): Promise<BudgetMonth>;
  setAllocation(month: IsoMonth, categoryId: Id, allocatedCents: number): Promise<BudgetMonth>;
  fundUnderfunded(month: IsoMonth, categoryIds?: Id[]): Promise<FundUnderfundedResult>;
  getRunway(month: IsoMonth, scale: Scale): Promise<Runway>;

  // 4.7 Settings
  getSettings(): Promise<Settings>;
  updateSettings(body: Settings): Promise<Settings>;
}

/** An error response from the API, carrying the problem details' human `detail`. */
export class ApiError extends Error {
  readonly status: number;
  constructor(status: number, message: string) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
  }
}
