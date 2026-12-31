// An in-memory implementation of the API, for development and review without
// the server. It returns the same shapes as the server and follows its rules
// closely enough to drive every screen; it is not the engine, its budget
// figures are canned, and its schedule preview dates are invented.
import { isSavings } from '../../budget/logic';
import { ApiError, BUDGET_NOT_FOUND, BUDGET_VIEW_ONLY, type Api, type BudgetApi } from '../api';
import type {
  Account, AuthConfig, BankFeed, Budget, BudgetAccess, BudgetGrant, FreshSignIn, SignInProof, SignInSettings, SignInSettingsUpdate, BudgetBill, BudgetCategory, BudgetGroup, BudgetMonth, DaysOfCash, GettingStarted, StarterResult, CategoryGroup, CategoryItem, CategoryKind, CategorySummary, Figures, Funding, Mode,
  BudgetBuffer, BufferNotInEffect, CategoryChoice, CopiedCounts, ComingUpEntry, Need, Payee, PayeeDetail, PayeeOtherName, UsedCategory, Priority, ProblemDetails, Runway, Scale, Schedule, ScheduledItem, Transaction, UndoResult, UpdateTransactionRequest, UserSummary, Invite, Me, Weekday,
  AllAccountsList, AllAccountsQuery, AllocationMoves, EditTransactionRequest, BulkFilter, BulkRequest, BulkResult, AllocationChangeKind, MoveLine, LoanFrequency, LoanRate, LoanTermsRequest, TransactionState, HideResult,
  HideGroupResult, MergeView, PayeeRuleKind, PaymentLearned, RuleMade, VersionView, LastCheck, AssistantChecked, AssistantCheckedRequest, AssistantMark, IsoDate,
} from '../types';
import { fixtureYnabImport } from './ynabImport';
import { fixtureBankFeedLinks, type FixtureBankFeedLinksSeed } from './bankFeedLinks';
import { fixtureAssistant, type FixtureAssistantSeed } from './assistant';
import { fixtureLoanSimulator, owingToday, type FixtureScenarioSeed } from './loanSimulator';
import { fixtureReports } from './reports';
import { fixtureValuations } from './valuations';
import { fixtureFileImport, type FixtureFileImportSeed } from './fileImport';
import { datesFrom, isOccurrence, needEndpoints, SAVINGS_NEED, savingsRefusal, type FixtureBill } from './needs';
import { wholeBudgetView } from './wholeBudget';
import { bulkCategorySkip, orderRegister, takesBulkIncome } from '../../register/logic';
import { plainRowTakesNoCategory } from '../../register/entry';
import { fixtureSecondFactors, WORDS as TWO_STEP, type FixtureTwoStep } from './secondFactor';
import { refusePassword } from './obviousPassword';
import { addDays, countWeekday, monthTitle, parseIso, shortDate, startOfWeek, toIso } from '../../dates';
import { formatMoney } from '../../money';
import { RECONCILED_TEXT } from '../../labels';
import {
  emptySeed, FIXTURE_FUNDED_WEEKS, FIXTURE_MONTH, FIXTURE_TODAY, FIXTURE_WEEKS_IN_MONTH, householdSeed, trialSeed,
  type BudgetSeed, type SeedAccount, type SeedCategory, type SeedGroup, type SeedLeaf, type SeedLoan, type SeedScheduledItem, type SeedTransaction,
} from './seed';

/** Integer division rounded half away from zero. */
function roundDiv(a: number, b: number): number {
  const q = Math.floor(Math.abs(a) / b), r = Math.abs(a) % b;
  const v = r * 2 >= b ? q + 1 : q;
  return a < 0 ? -v : v;
}

/** Like the server (SPEC 2.2): half the amount for each nominated weekday in the month, a half cent rounded up. */
function fortnightMonthFigure(perFortnight: number, weeks: number): number {
  return Math.ceil((perFortnight * weeks) / 2);
}

/**
 * What falls due for a fortnightly need from start to end (both included): each touched month's figure split into one
 * share per nominated weekday (odd cents to the earliest), summing the shares whose weekday is in the period.
 */
function fortnightDueIn(perFortnight: number, start: Date, end: Date, weekday: Weekday): number {
  let total = 0;
  for (let m = new Date(start.getFullYear(), start.getMonth(), 1); m <= end; m = new Date(m.getFullYear(), m.getMonth() + 1, 1)) {
    const after = new Date(m.getFullYear(), m.getMonth() + 1, 1);
    const days: Date[] = [];
    for (let d = m; d < after; d = addDays(d, 1)) if (countWeekday(d, addDays(d, 1), weekday) === 1) days.push(d);
    const figure = fortnightMonthFigure(perFortnight, days.length);
    const each = Math.floor(figure / days.length), extra = figure % days.length;
    days.forEach((d, k) => { if (d >= start && d <= end) total += each + (k < extra ? 1 : 0); });
  }
  return total;
}

const clone = <T>(v: T): T => structuredClone(v);
const wait = <T>(v: T): Promise<T> => new Promise((resolve) => setTimeout(() => resolve(clone(v)), 60));
const fail = (status: number, detail: string, freshSignIn: FreshSignIn | null = null, code: string | null = null, problem: ProblemDetails | null = null): Promise<never> =>
  new Promise((_, reject) => setTimeout(() => reject(new ApiError(status, detail, freshSignIn, code, problem)), 60));


/** The server's bound on a move and on an allocation either way (SPEC 4.6), and its words. */
const MAX_CENTS = 1_000_000_000_000;
/** As the server's BudgetComputation.UntilPayMaxMonths (SPEC 2.3): a period ending further after today's month is no next pay. */
const UNTIL_PAY_MAX_MONTHS = 12;
const BEYOND_LARGEST = 'That amount is beyond the largest amount the app can hold.';
/** BankMatchWriter's words and codes (SPEC 4.19), copied exactly; `bankMatch.test.ts` reads the server's source to keep them so. */
export const MERGE_CODE = 'merge_not_possible';
export const UNMATCH_CODE = 'unmatch_not_possible';
/** TransactionRules.OtherLegReconciled, copied exactly. */
export const OTHER_LEG_RECONCILED = 'The other side of this transfer is reconciled. Unlock it before changing the transfer.';
export const UNMATCH_TEXT = 'Only a matched row still waiting for approval can be unmatched.';
/** IngestService's refusal of a bank-feed: import id on the ingest endpoint (SPEC 4.5), copied exactly. */
export const INGEST_BANK_FEED_REFUSAL = 'import IDs starting bank-feed: are kept for the bank feed.';
export const MERGE_TEXT = {
  notBank: 'The bank transaction did not come from a bank feed.',
  bankApproved: 'The bank transaction has already been approved.',
  bankIsMatch: 'The bank transaction is already matched with one typed by hand.',
  typedImported: 'The other transaction was not typed by hand: it came from an import or a bank feed.',
  typedSystem: "A starting balance or a reconcile's balancing transaction cannot be merged.",
  typedReconciled: 'The typed transaction is reconciled. Unlock it before merging.',
  accounts: 'The two transactions are on different accounts.',
  amounts: 'The two transactions have different amounts.',
  bankLegImported: 'The bank transaction is now a transfer with a row from a bank feed or an import, so it cannot be merged. Change it back to an ordinary transaction first.',
};
/** The monthly buffer's refusal codes (SPEC 4.9). */
const BUFFER_NOT_ALLOWED = 'buffer_not_allowed';
const BUFFER_TAKES_NO_NEED = 'buffer_takes_no_need';
const BUFFER_TAKES_NO_ITEMS = 'buffer_takes_no_items';
const BUFFER_STAYS_SHOWN = 'buffer_stays_shown';
/** A merge whose counts are no longer the ones the person was asked about (SPEC 4.9, "Merging a category"). */
const MERGE_CHANGED = 'merge_changed';
/** The suggested list (SPEC 4.38), as the server's `StarterCategories`: its code, refusal and groups in order. */
const STARTER_HAS_CATEGORIES = 'starter_has_categories';
const STARTER_HAS_CATEGORIES_TEXT = 'This budget already has categories, so the suggested list was not added. Add more in Categories.';
const STARTER: [group: string, categories: string[]][] = [
  ['Bills', ['Rent or mortgage', 'Power', 'Water', 'Phone and internet', 'Insurance', 'Council rates']],
  ['Everyday', ['Groceries', 'Fuel and transport', 'Eating out', 'Household']],
  ['Goals', ['Emergency fund', 'Holiday', 'Christmas and gifts']],
];
const HAS_HISTORY = 'category_has_history';
/**
 * The one rule of the three order writes (ListOrder on the server, SPEC 4.32), with its status, code and words: 400 for no ids or
 * no `from`, then 409 `order_changed` unless `from` is the list in its current order (`listIds`) and the ids are exactly the
 * list (no repeat, none missing, none extra).
 */
const ORDER_CHANGED = 'order_changed';
function refuseOrder(listIds: readonly string[], ids: readonly string[] | undefined, from: readonly string[] | undefined): void {
  if (!ids || ids.length === 0) throw new ApiError(400, 'ids is required: every row of the list, in its new order.');
  if (!from) throw new ApiError(400, 'from is required: every row of the list, in the order you saw it.');
  if (from.length !== listIds.length || from.some((id, i) => id !== listIds[i])) {
    throw new ApiError(409, 'Something changed while this order was saving. Try again.', null, ORDER_CHANGED);
  }
  if (ids.length !== listIds.length || new Set(ids).size !== ids.length || !ids.every((id) => listIds.includes(id))) {
    throw new ApiError(409, 'Something changed while this order was saving. Try again.', null, ORDER_CHANGED);
  }
}
const NO_HISTORY = 'category_has_no_history';
export { FIXTURE_BACKUP_CODE } from './secondFactor';
export type SignInCase = 'both' | 'password' | 'sso' | 'code' | 'setup';
export const SIGN_IN_CASES: [SignInCase, string][] = [
  ['both', 'Password and single sign-on'], ['password', 'Password only'], ['sso', 'Single sign-on only'], ['code', 'Two-step sign-in'], ['setup', 'First run'],
];
const CASE_KEY = 'fixtures-sign-in-case';
const SIGNED_IN_KEY = 'fixtures-signed-in';

function store(): Storage | null {
  try { return window.sessionStorage; } catch { return null; }
}
export function getSignInCase(): SignInCase {
  const v = store()?.getItem(CASE_KEY);
  return v === 'password' || v === 'sso' || v === 'code' || v === 'setup' ? v : 'both';
}
export function setSignInCase(v: SignInCase): void { store()?.setItem(CASE_KEY, v); }

/** How sign-in is set up on the invented server: in the app's own settings, or fixed by the server's environment. */
export type SignInSetup = 'database' | 'environment';
export const SIGN_IN_SETUPS: [SignInSetup, string][] = [['database', 'Set up in the app'], ['environment', 'Fixed by the server']];
const SETUP_KEY = 'fixtures-sign-in-setup';
export function getSignInSetup(): SignInSetup { return store()?.getItem(SETUP_KEY) === 'environment' ? 'environment' : 'database'; }
export function setSignInSetup(v: SignInSetup): void { store()?.setItem(SETUP_KEY, v); }

/**
 * Who the invented server signs you in as: Alex, an administrator; Jordan, a member with no password; or Morgan, a financial
 * planner who can only view the household (SPEC 4.39).
 */
export type FixtureViewer = 'admin' | 'member' | 'viewer';
export const FIXTURE_VIEWERS: [FixtureViewer, string][] = [['admin', 'View as an administrator'], ['member', 'View as a member'], ['viewer', 'View as a viewer']];
const VIEWER_IDS: Record<FixtureViewer, string> = { admin: 'u1', member: 'u2', viewer: 'u4' };
const VIEWER_KEY = 'fixtures-viewer';
export function getViewer(): FixtureViewer {
  const v = store()?.getItem(VIEWER_KEY);
  return v === 'member' || v === 'viewer' ? v : 'admin';
}
export function setViewer(v: FixtureViewer): void { store()?.setItem(VIEWER_KEY, v); }

/**
 * Invite links that work in fixtures mode, for trying the landing page: open `/join#<token>` while signed out.
 * A link made in Settings works only until the page reloads, because the invented server lives in memory.
 */
export const FIXTURE_INVITE_TOKEN = 'fixture-invite-for-sam';
export const FIXTURE_EXPIRED_INVITE_TOKEN = 'fixture-invite-expired';

/**
 * The single sign-on button's icon (SPEC 4.1c) in fixtures mode, kept as a data address in session storage so it
 * survives signing out and reloading. The real server serves it from /api/auth/oidc/icon instead.
 */
const ICON_KEY = 'fixtures-sign-in-icon';
const ICON_MAX_BYTES = 64 * 1024;
const storedIcon = (): string | null => store()?.getItem(ICON_KEY) ?? null;

/** A rough copy of the server's rule: the kind comes from the bytes, never the file's name or type. */
export function fixtureImageKind(bytes: Uint8Array): string | null {
  const starts = (sig: number[], at = 0) => sig.every((b, i) => bytes[at + i] === b);
  if (starts([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a])) return 'image/png';
  if (starts([0xff, 0xd8, 0xff])) return 'image/jpeg';
  if (starts([0x52, 0x49, 0x46, 0x46]) && starts([0x57, 0x45, 0x42, 0x50], 8)) return 'image/webp';
  // TextDecoder drops a leading byte-order mark.
  const text = new TextDecoder().decode(bytes)
    .replace(/^<\?xml\s[\s\S]*?\?>/, '')
    .replace(/^(\s|<!--[\s\S]*?-->|<!DOCTYPE[^>]*>)*/, '');
  return /^<svg[\s/>]/.test(text) ? 'image/svg+xml' : null;
}

function readBytes(file: Blob): Promise<Uint8Array> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(new Uint8Array(reader.result as ArrayBuffer));
    reader.onerror = () => reject(new ApiError(400, 'The file could not be read.'));
    reader.readAsArrayBuffer(file);
  });
}

/** A mark the assistant left on a household row (SPEC 4.42), on the row's category and income as seeded. */
export interface FixtureAssistantMarkSeed { transactionId: string; gaveCategory: boolean; approved: boolean; on?: IsoDate }
/** One of each: approved with the category it gave (Pier Fish and Chips), approved only (Coastline Fuel), categorised only (Evergas). */
export const HOUSEHOLD_ASSISTANT_MARKS: readonly FixtureAssistantMarkSeed[] = [
  { transactionId: 't9', gaveCategory: true, approved: true },
  { transactionId: 't10', gaveCategory: false, approved: true },
  { transactionId: 't15', gaveCategory: true, approved: false },
];

/** The server's refusal of `PATCH /categories/{id}` with `isHidden: true` (`CategoryService.HideThroughHideWords`). */
const HIDE_THROUGH_HIDE = 'A category is hidden with Hide, which gives back the money it holds first. Use Hide on the budget page.';

export interface FixtureOptions {
  onUnauthorised?: () => void;
  /** As the HTTP client: called when a budget's routes answer the `budget_not_found` 404. */
  onBudgetNotFound?: (budgetId: string) => void;
  /** As the HTTP client: called when a write is refused because its caller may only view the budget (SPEC 4.39). */
  onBudgetViewOnly?: (budgetId: string, words: string) => void;
  signedIn?: boolean;
  viewer?: FixtureViewer;
  /**
   * Who has two-step sign-in on (SPEC 4.45), by user id, with how many backup codes are left. By default Morgan, with two
   * left. `backupCodes` names some of them; `unreadable`: the server has lost the key that protects the secret.
   */
  twoStep?: Record<string, FixtureTwoStep>;
  /** Tests only: handed a function that changes the signed-in person's access to a budget, as an administrator would from elsewhere. */
  giveAccess?: (give: (budgetId: string, access: BudgetAccess | null) => void) => void;
  /**
   * Tests only: handed, for each budget, a function that marks a category hidden holding whatever it holds, as data hidden
   * before Hide became the one way (owner, 21 December 2026) can be; no write makes that shape now.
   */
  hideHoldingMoney?: (budgetId: string, hide: (categoryId: string) => void) => void;
  /**
   * Tests only: transfers already brought across by an import, with no category on either leg. Hand entry refuses a
   * transfer that needs a category; an import is the only way such a row arrives, so a test seeds it here. `state` is the
   * first leg's (default uncleared): a reconciled one stands for a row reconciled before the category rule.
   */
  importedTransfers?: {
    budgetId: string; accountId: string; transferAccountId: string; date: string; amountCents: number; otherNeedsApproval?: boolean; state?: TransactionState;
    /** The category or income an import stored on the first leg (the cash side), as a loan payment from before 4 December 2026 may hold. */
    categoryId?: string | null; isIncome?: boolean;
  }[];
  /**
   * Tests only: transfer legs whose other side is missing (owner, 5 December 2026; SPEC 2.4): one row each, with no category.
   * No write by hand makes one, so a test seeds it here. `state` defaults to uncleared.
   */
  loneLegs?: { budgetId: string; accountId: string; transferAccountId: string; date: string; amountCents: number; state?: TransactionState }[];
  /**
   * Tests only: ordinary categories stored in a payment group before payment groups kept only payment categories (owner,
   * 21 December 2026). No write makes one now, so a test seeds it here, last in its group.
   */
  oldCategoriesInPaymentGroups?: { budgetId: string; groupId: string; id: string; name: string }[];
  /**
   * Tests only: rows the bank feed brought in (docs/SPEC.md 4.18), as `IngestService.AddFedAsync` stores them: uncleared and
   * waiting for approval, with the payee's last category. A payee such a row makes is provisional (SPEC 4.12). `paymentAccountId`: its payee
   * is already set to pay that card or loan, so money out of a cash account comes in as that payment (SPEC 4.24).
   */
  fedRows?: { budgetId: string; accountId: string; date: string; amountCents: number; payeeName: string; memo?: string; paymentAccountId?: string }[];
  /**
   * Tests only: given a reader of the date a loan's terms hold (`LoanTerms.OwnNextDue`) for each budget made, so a test can
   * check the one-holder rule (`keepOneLoanDate`), which no read shows while a need by a date holds the date.
   */
  peekLoanDates?: (budgetId: string, read: (accountId: string) => string | null | undefined) => void;
  /**
   * The loan simulator's saved scenarios (docs/SPEC.md 4.27) for each budget made: by default the household's one, Mortgage,
   * with the owner's example figures. `busyOnce`: tests only, the next save of a new scenario answers 409 `scenario_busy`.
   */
  loanScenarios?: { budgetId: string; scenarios?: FixtureScenarioSeed[]; busyOnce?: boolean }[];
  /**
   * Tests only: rows already in a category's moves list (SPEC 4.6, "Changes this month"), oldest first, each a set from
   * `before` to `after`, so a test of the list's cap need not make hundreds of writes.
   */
  seededMoves?: { budgetId: string; month: string; categoryId: string; before: number; after: number }[];
  /**
   * Tests only: allocations in months after the fixture month to categories the invented server otherwise keeps December
   * for only, so Hide's question can name them (`funding.laterAllocatedCents`) and the hide can clear them (SPEC 4.6,
   * "Hide"). Simplified: they never move Unallocated, here or when cleared.
   */
  laterAllocations?: { budgetId: string; categoryId: string; month: string; cents: number }[];
  /**
   * Tests only: answers the next undo or redo calls give instead of the real one, first first, each used once. The test
   * keeps the array and pushes to it. 'conflict' is the plain 409 of a clash at save; 'no-answer' a request that never
   * came back.
   */
  undoAnswers?: FixtureUndoAnswer[];
  /**
   * Where the invented server's bank feed starts (default: nothing set, no keys, keys kept, a public https address). Without
   * it, the preview switch's choice in session storage (`getBankFeedState`) decides.
   */
  bankFeed?: FixtureBankFeedSeed;
  /** Tests only: where the household's bank feed connections and links start (docs/SPEC.md 4.18). */
  bankFeedLinks?: FixtureBankFeedLinksSeed;
  /** Tests only: where the household's AI assistant starts (docs/SPEC.md 4.40). */
  assistant?: FixtureAssistantSeed;
  /**
   * What the AI assistant changed in the household and nobody has checked (docs/SPEC.md 4.42): none by default. The app run
   * on the fixtures passes `HOUSEHOLD_ASSISTANT_MARKS`, so All accounts shows the feature.
   */
  assistantMarks?: readonly FixtureAssistantMarkSeed[];
  /** Tests only: where the household's bank file import starts (docs/SPEC.md 4.31). */
  fileImport?: FixtureFileImportSeed;
  /**
   * A newer version for GET /version (SPEC 4.36), as a server's release check or the Windows app's update.json would give
   * it; by default none (`latest: null`). Without it, the preview choice in session storage (`getUpdatePreview`) decides.
   */
  latestVersion?: string;
  /** Whether the invented server is a server (the default) or the Windows app (SPEC 4.36). */
  installKind?: 'server' | 'windows';
  /**
   * What the invented check for updates finds (SPEC 4.36): up to date by default; `found` brings in `latestVersion`, or
   * 10.0.0; `off`, a copy that does not check; `downloading` and `downloadFailed`, the Windows tray's download: downloading
   * first, then found or download failed, each a read later.
   */
  updateCheck?: 'upToDate' | 'found' | 'failed' | 'off' | 'downloading' | 'downloadFailed';
}

export interface FixtureBankFeedSeed {
  keys?: 'none' | 'ready' | 'unreadable';
  keysInDataDir?: boolean;
  /** The address Settings was opened through: public https, a bare machine name over http, or a public name over http. */
  address?: 'public' | 'notPublic' | 'notHttps';
  /** The app IDs from openfeed's developer portal (docs/SPEC.md 4.18), stored as given. */
  clientId?: string;
  appId?: string;
}

/** The bank feed section's preview states in fixtures mode, as the mock-up's (plus an address openfeed could not reach). */
export type BankFeedState = 'new' | 'ready' | 'connect' | 'unreadable' | 'notkept' | 'notpublic';
export const BANK_FEED_STATES: [BankFeedState, string][] = [
  ['new', 'Not set up'], ['ready', 'Set up'], ['connect', 'Set up, IDs saved'], ['unreadable', 'Keys unreadable'], ['notkept', 'Keys not kept'], ['notpublic', 'Address not public'],
];
const BANK_FEED_KEY = 'fixtures-bank-feed';
export function getBankFeedState(): BankFeedState {
  const v = store()?.getItem(BANK_FEED_KEY);
  return BANK_FEED_STATES.find(([s]) => s === v)?.[0] ?? 'new';
}
export function setBankFeedState(v: BankFeedState): void { store()?.setItem(BANK_FEED_KEY, v); }
const bankFeedSeedOf = (state: BankFeedState): FixtureBankFeedSeed => ({
  new: {}, ready: { keys: 'ready' as const },
  connect: { keys: 'ready' as const, clientId: 'app-3f6c2a9e-0b41-4d7a-9c55-1e8f20d4b7a6', appId: '3f6c2a9e-0b41-4d7a-9c55-1e8f20d4b7a6' },
  unreadable: { keys: 'unreadable' as const },
  notkept: { keysInDataDir: false }, notpublic: { keys: 'ready' as const, address: 'notPublic' as const },
}[state]);
/** An invented key set, as the server's jwksText: one public key, members in the server's order; `n` names the pair made. */
const fixtureKeySet = (pair: number) => JSON.stringify({ keys: [{
  kty: 'RSA', use: 'sig', alg: 'PS256', kid: `fixture-kid-${pair}`, n: `fixture-modulus-${pair}-0vx7agoebGcQSuuPiLJXZptN9nndrQmbXEps2aiAFbWhM78LhWx4cbbfAAtVT86zwu1RK7aPFFxuhDR1L6tSoc`, e: 'AQAB',
}] });

// The bank feed's words and codes, as the server's (src/Api/BankFeed/BankFeedEndpoints.cs, PublicAddress.cs).
const BF_KEYS_EXIST = 'Replacing the keys stops every bank connection made with the old ones until each is made again. A key you pasted into openfeed must be pasted again.';
const BF_KEYS_NOT_KEPT = 'Bank feed keys cannot be made until the server keeps its signing keys. Set DATA_DIR to a kept volume first.';
const BF_KEYS_UNREADABLE = 'The bank feed keys can no longer be read. Set it up again.';
const BF_NOT_PUBLIC = 'This key address is not public, so openfeed cannot reach it. Open Settings through your public address, or paste the public key into openfeed instead.';
const BF_NOT_HTTPS = 'This key address is not HTTPS, so openfeed cannot use it. Open Settings through your public HTTPS address, or paste the public key into openfeed instead.';

/** As the server's `BankFeedEndpoints.AppRefusal`: the words for a refused pair of app IDs, or null. */
function bankFeedAppRefusal(rawClientId: unknown, rawAppId: unknown): string | null {
  if (typeof rawClientId !== 'string' || typeof rawAppId !== 'string') return 'Send both the client ID and the App ID. To clear them, send both empty.';
  const clientId = rawClientId.trim().toLowerCase(), appId = rawAppId.trim().toLowerCase();
  if (!clientId && !appId) return null;
  const uuid = '[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}';
  return new RegExp(`^app-${uuid}$`).test(clientId) && new RegExp(`^${uuid}$`).test(appId) ? null
    : "The client ID starts with app- and the App ID is the plain ID openfeed showed beside it. Copy both from openfeed's developer portal.";
}
const isClientId = (v: string) => /^app-[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/.test(v);
const isAppId = (v: string) => /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/.test(v);

export type FixtureUndoAnswer = 'undo_step_gone' | 'undo_stale' | 'undo_refused' | 'conflict' | 'no-answer';

/** The version the fixtures answer for GET /version: invented, so a screen showing it is plainly not a real build. */
export const FIXTURE_VERSION = '9.9.9-fixtures';
/** The invented repository whose release page a fixture update names (SPEC 4.36). */
const FIXTURE_RELEASES = 'https://github.com/fixture-owner/fixture-app/releases/tag/v';
/**
 * Fixtures mode: which update line to preview, set in session storage by hand (`fixtures-update`: `server` or `windows`),
 * as a newer release of 10.0.0. Read only when the options name no `latestVersion`.
 */
const UPDATE_PREVIEW_KEY = 'fixtures-update';
function getUpdatePreview(): Pick<FixtureOptions, 'latestVersion' | 'installKind'> {
  const v = store()?.getItem(UPDATE_PREVIEW_KEY);
  return v === 'server' || v === 'windows' ? { latestVersion: '10.0.0', installKind: v } : {};
}
/**
 * As the server's version read: a release page for a server's release, and for a Windows release only (never a test build);
 * `canInstall` for an administrator on Windows with an update ready (the invented tray is always there).
 */
function fixtureVersionView(options: FixtureOptions, isAdmin: boolean, lastCheck: LastCheck | null = null): VersionView {
  const chosen = options.latestVersion !== undefined ? options : { ...options, ...getUpdatePreview() };
  const installKind = chosen.installKind ?? 'server';
  const canCheck = isAdmin && options.updateCheck !== 'off';
  const checked = isAdmin ? lastCheck : null;
  const found = lastCheck?.outcome === 'found' ? chosen.latestVersion ?? '10.0.0' : null;
  const latest = chosen.latestVersion ?? found;
  const isRelease = latest !== null && /^(0|[1-9][0-9]*)[.](0|[1-9][0-9]*)[.](0|[1-9][0-9]*)$/.test(latest);
  const releaseUrl = latest === null ? null : installKind === 'server' || isRelease ? FIXTURE_RELEASES + latest : null;
  return { version: FIXTURE_VERSION, latest, releaseUrl, installKind, canInstall: installKind === 'windows' && latest !== null && isAdmin, canCheck, lastCheck: checked };
}
// Check for updates' refusal, as the server's (src/Api/About/UpdateCheckNow.cs), with the app name before it.
const UPDATE_CHECK_OFF = ' is set not to check for updates.';
// Install's refusals, as the server's (src/Api/About/UpdateInstall.cs).
const UPDATE_NOT_WINDOWS = 'Only the Windows app installs updates from here.';
const UPDATE_NOT_READY = 'No update is ready to install.';
/** The invented server's two budgets: the household from the mock-ups, and a small second one. */
export const FIXTURE_BUDGET_ID = 'b-home';

/** AccountService.TrackingKindFixedCode and its words (SPEC 4.29), pinned to the server's source by accountKind.test.ts. */
export const TRACKING_KIND_FIXED = 'tracking_kind_fixed';
export const TRACKING_KIND_FIXED_TEXT = 'A tracking account cannot change kind. Close it and add a new account.';
export const FIXTURE_SECOND_BUDGET_ID = 'b-trial';

/** The server's words (BudgetAccessFilter.ViewOnlyDetail, BudgetGrants.JudgeAsync), pinned by viewOnly.test.ts. */
const VIEW_ONLY_DETAIL = 'You can only view this budget.';
/** POST /transactions/assistant-checked with no mark ids or too many (SPEC 4.42); the page never sends it. */
const MARK_IDS_RANGE = 'markIds must name 1 to 5,000 marks.';
const GRANTS_MISSING = 'Say which budgets: budgets is required, and may be empty for none.';
const GRANTS_OLD = 'This page is from before an update. Reload it and try again.';
const GRANT_INCOMPLETE = 'Each budget needs its id and its access, view or edit.';
const GRANT_TWICE = 'Name each budget once only.';
/**
 * A budget's reads (its GETs) and the one write open to someone who may only view it: the simulator's run, which stores
 * nothing. The bank accounts list and a loan's figures at its bank are POSTs (each renews a token at openfeed), so not here.
 */
const OPEN_TO_VIEWERS: ReadonlySet<string> = new Set<keyof BudgetApi>([
  'listAccounts', 'listLoanRates', 'getValuations', 'listBankConnections', 'getAssistant', 'listCategories', 'getNeed', 'categoryTransactions',
  'listScheduledItems', 'getRegister', 'listAllTransactions', 'searchPayees', 'listAllPayees', 'getBudget', 'getRunway', 'categoryMoves',
  'startLoanSimulation', 'listLoanScenarios', 'getLoanScenario', 'getReport', 'runLoanSimulation',
]);

const occurrencesPerYear = (s: ScheduledItem): [number, number] =>
  s.schedule.pattern === 'once' ? [0, 1]
    : s.schedule.pattern === 'everyNWeeks' ? [52, s.schedule.everyN ?? 1] : s.schedule.pattern === 'twiceMonthly' ? [24, 1] : [12, s.schedule.everyN ?? 1];

export function createFixtureApi(options: FixtureOptions = {}): Api {
  let signedIn = options.signedIn ?? store()?.getItem(SIGNED_IN_KEY) === 'yes';
  let nextId = 1000;
  const newId = (prefix: string) => `${prefix}${++nextId}`;

  const setSignedIn = (v: boolean) => { signedIn = v; store()?.setItem(SIGNED_IN_KEY, v ? 'yes' : 'no'); };
  const onUnauthorised = options.onUnauthorised ?? (() => { /* the app shell redirects */ });
  const signedInOnly = <T>(fn: () => T | Promise<T>): Promise<T> => {
    if (!signedIn) { onUnauthorised(); return fail(401, 'Sign in first.'); }
    try {
      const v = fn();
      return v instanceof Promise ? v : wait(v);
    } catch (e) {
      return e instanceof ApiError ? fail(e.status, e.message, e.freshSignIn, e.code, e.problem) : Promise.reject(e);
    }
  };

  // "Now" for the invented server: mid-morning on the fixtures' day, local time.
  const fixtureNow = (): Date => { const d = parseIso(FIXTURE_TODAY); d.setHours(10, 30); return d; };
  const daysFromNow = (n: number, h = 10, m = 30): string => { const d = addDays(parseIso(FIXTURE_TODAY), n); d.setHours(h, m); return d.toISOString(); };
  // The day last used is the server's day (SPEC 4.1d), so the fixtures give their own day, not a moment.
  const dayFromNow = (n: number): string => toIso(addDays(parseIso(FIXTURE_TODAY), n));
  const factors = fixtureSecondFactors(options.twoStep ?? { u4: { left: 2 } });
  const users: UserSummary[] = [
    { id: 'u1', username: 'alex', displayName: 'Alex', isAdmin: true, isDisabled: false, hasPassword: true, hasOidc: false, hasSecondFactor: false, lastSignedInAt: daysFromNow(0, 9, 14), lastUsedOn: dayFromNow(0), budgets: [] },
    { id: 'u2', username: 'jordan', displayName: 'Jordan', isAdmin: false, isDisabled: false, hasPassword: false, hasOidc: true, hasSecondFactor: false, lastSignedInAt: daysFromNow(-7, 19, 2), lastUsedOn: dayFromNow(-2), budgets: [{ budgetId: FIXTURE_BUDGET_ID, access: 'edit' }] },
    { id: 'u3', username: 'riley', displayName: 'Riley', isAdmin: false, isDisabled: true, hasPassword: true, hasOidc: false, hasSecondFactor: false, lastSignedInAt: daysFromNow(-87, 8, 40), lastUsedOn: dayFromNow(-60), budgets: [{ budgetId: FIXTURE_BUDGET_ID, access: 'edit' }] },
    { id: 'u4', username: 'morgan', displayName: 'Morgan', isAdmin: false, isDisabled: false, hasPassword: true, hasOidc: false, hasSecondFactor: false, lastSignedInAt: daysFromNow(-4, 11, 25), lastUsedOn: dayFromNow(-4), budgets: [{ budgetId: FIXTURE_BUDGET_ID, access: 'view' }] },
  ];
  for (const u of users) u.hasSecondFactor = factors.isOn(u.id);
  let currentUserId = VIEWER_IDS[options.viewer ?? getViewer()];

  // ---------- invites (SPEC 4.1b) ----------
  // Only a token's owner ever sees it; the invented server keeps token -> invite id, standing in for the stored hash.
  type FixtureInvite = Omit<Invite, 'isExpired' | 'creatorLapsed'> & { createdBy: string };
  const INVITE_DAYS = 7;
  let invites: FixtureInvite[] = [
    { id: 'inv1', displayName: 'Sam', isAdmin: false, createdAt: daysFromNow(-2), expiresAt: daysFromNow(INVITE_DAYS - 2), createdBy: 'u1', budgets: [{ budgetId: FIXTURE_BUDGET_ID, access: 'edit' }] },
    { id: 'inv2', displayName: 'Casey', isAdmin: false, createdAt: daysFromNow(-20), expiresAt: daysFromNow(INVITE_DAYS - 20), createdBy: 'u1', budgets: [] },
  ];
  const tokens = new Map<string, string>([[FIXTURE_INVITE_TOKEN, 'inv1'], [FIXTURE_EXPIRED_INVITE_TOKEN, 'inv2']]);
  const DEAD_INVITE = 'This invite link is not valid. Ask for a new one.';
  // As the server: an invite whose creator is no longer an enabled administrator is listed as no longer working. The
  // fixtures model only that clause of the rule; they keep no administrator terms, so the epoch clause never applies here.
  const inviteView = ({ createdBy, ...i }: FixtureInvite): Invite => ({
    ...i, isExpired: new Date(i.expiresAt) <= fixtureNow(), creatorLapsed: !users.some((u) => u.id === createdBy && u.isAdmin && !u.isDisabled),
  });
  const newToken = (): string => {
    const bytes = new Uint8Array(32);
    crypto.getRandomValues(bytes);
    return btoa(String.fromCharCode(...bytes)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  };
  const issueToken = (inviteId: string): string => {
    for (const [t, id] of tokens) if (id === inviteId) tokens.delete(t);
    const t = newToken();
    tokens.set(t, inviteId);
    return t;
  };
  /** The one refusal for every bad token: unknown, expired, used or cancelled. */
  const liveInvite = (token: string): FixtureInvite => {
    const inv = invites.find((i) => i.id === tokens.get(token));
    if (!inv || inviteView(inv).isExpired) throw new ApiError(404, DEAD_INVITE);
    return inv;
  };
  const suggestUsername = (displayName: string): string => {
    const base = displayName.toLowerCase().replace(/[^a-z0-9._-]+/g, '') || 'user';
    let name = base;
    for (let n = 2; users.some((u) => u.username === name); n++) name = `${base}-${n}`;
    return name;
  };
  const checkJoin = (body: { token: string; username: string; displayName?: string }) => {
    if (signedIn) throw new ApiError(409, 'Sign out first, then open the invite link again.');
    const inv = liveInvite(body.token);
    const username = body.username.trim();
    if (!username) throw new ApiError(400, 'Choose a username.');
    if (body.displayName !== undefined && !body.displayName.trim()) throw new ApiError(400, 'Give your name.');
    if (users.some((u) => u.username.toLowerCase() === username.toLowerCase())) throw new ApiError(409, 'That username is already in use. Choose another.');
    return { inv, username, displayName: body.displayName?.trim() || inv.displayName };
  };
  const join = (inv: FixtureInvite, username: string, displayName: string, how: 'password' | 'oidc') => {
    // Like the server: the invite's budgets that still exist become the new person's.
    const given = inv.budgets.filter((g) => budgets.some((b) => b.id === g.budgetId)).map((g) => ({ ...g }));
    const u: UserSummary = { id: newId('u'), username, displayName, isAdmin: inv.isAdmin, isDisabled: false, hasPassword: how === 'password', hasOidc: how === 'oidc', hasSecondFactor: false, lastSignedInAt: fixtureNow().toISOString(), lastUsedOn: null, budgets: given };
    users.push(u);
    invites = invites.filter((i) => i !== inv);
    for (const [t, id] of tokens) if (id === inv.id) tokens.delete(t);
    currentUserId = u.id;
    setSignedIn(true);
  };
  const meView = (u: UserSummary): Me =>
    ({ id: u.id, username: u.username, displayName: u.displayName, isAdmin: u.isAdmin, hasPassword: u.hasPassword, hasOidc: u.hasOidc, lastSignedInAt: u.lastSignedInAt });

  // ---------- sign-in settings (SPEC 4.1a) ----------
  // What the app's own settings hold; in the "environment" set-up the server's values win and are fixed.
  const signIn = { passwordEnabled: true, issuer: null as string | null, clientId: null as string | null, scopes: null as string | null,
    label: null as string | null, autoCreate: false, secretSet: false };
  const ENV = { passwordEnabled: true, issuer: 'https://id.example.test', clientId: 'household-budget', secretSet: true };
  // The settings version, moved on by every save that changes something, as on the server.
  let signInVersion = 0;
  let reauthed = false;
  // Check for updates (SPEC 4.36): the invented check's records, each shown a read after the one before (the first a read
  // after the press, as a check takes a moment).
  let lastCheck: LastCheck | null = null;
  let checkRecords: LastCheck[] = [];
  let checkWait = 0;
  const versionRead = () => {
    if (checkWait > 0) checkWait--;
    else if (checkRecords.length > 0) lastCheck = checkRecords.shift() ?? null;
    return fixtureVersionView(options, me().isAdmin, lastCheck);
  };
  const me = (): UserSummary => {
    const u = users.find((x) => x.id === currentUserId);
    if (!u) throw new ApiError(401, 'Sign in first.');
    return u;
  };
  const requireAdmin = () => { if (!me().isAdmin) throw new ApiError(403, 'Only an administrator can do that.'); };
  const signInView = (): SignInSettings => {
    const env = getSignInSetup() === 'environment';
    const issuer = env ? ENV.issuer : signIn.issuer;
    const v = <T,>(value: T, fromEnvironment: boolean) => ({ value, fromEnvironment });
    return {
      passwordEnabled: v(env ? ENV.passwordEnabled : signIn.passwordEnabled, env),
      oidc: {
        issuer: v(issuer, env), clientId: v(env ? ENV.clientId : signIn.clientId, env),
        scopes: v(signIn.scopes ?? 'openid profile email', false), label: v(signIn.label ?? 'Single sign-on', false),
        autoCreate: v(signIn.autoCreate, false), secretSet: env ? ENV.secretSet : signIn.secretSet, secretFromEnvironment: env,
        callbackUrl: `${window.location.origin}/signin-oidc`, linkedUsers: issuer ? users.filter((u) => u.hasOidc).length : 0,
      },
      // The environment set-up also shows the notice for keys kept outside the data folder.
      keysInDataDir: !env,
      warnings: signIn.autoCreate ? ['Automatic account creation is on: anyone the provider lets use this client will get an account here.'] : [],
      iconUrl: storedIcon(),
      version: signInVersion,
    };
  };
  // ---------- bank feed (docs/SPEC.md 4.17) ----------
  const bfSeed = options.bankFeed ?? bankFeedSeedOf(getBankFeedState());
  const bankFeed = {
    keys: bfSeed.keys ?? 'none', pair: 1, keysInDataDir: bfSeed.keysInDataDir ?? true, address: bfSeed.address ?? 'public',
    clientId: bfSeed.clientId ?? '', appId: bfSeed.appId ?? '',
  };
  /** As the GET's connectReady: keys ready and both IDs stored in their shapes. */
  const connectReady = () => bankFeed.keys === 'ready' && isClientId(bankFeed.clientId) && isAppId(bankFeed.appId);
  const bankFeedView = (): BankFeed => {
    const origin = { public: 'https://budget.example.net', notPublic: 'http://budget', notHttps: 'http://budget.example.net' }[bankFeed.address];
    return {
      keys: bankFeed.keys, keysInDataDir: bankFeed.keysInDataDir,
      jwksUrl: `${origin}/.well-known/jwks.json`, jwksText: bankFeed.keys === 'ready' ? fixtureKeySet(bankFeed.pair) : null,
      addressWarning: { public: null, notPublic: BF_NOT_PUBLIC, notHttps: BF_NOT_HTTPS }[bankFeed.address],
      keysExistQuestion: BF_KEYS_EXIST, keysNotKeptText: BF_KEYS_NOT_KEPT, keysUnreadableText: BF_KEYS_UNREADABLE,
      clientId: bankFeed.clientId, appId: bankFeed.appId, connectReady: connectReady(),
    };
  };

  const passwordUsable = (u: UserSummary) => signInView().passwordEnabled.value && u.hasPassword;
  const requireTwoStepAvailable = () => { if (!passwordUsable(me())) throw new ApiError(409, TWO_STEP.unavailable, null, 'second_factor_unavailable'); };
  /**
   * The fresh sign-in rule: the current password while it is usable, otherwise a recent single-sign-on round trip. With
   * two-step sign-in on (SPEC 4.45), a code in the password's place, or, for the two changes that need `both`, the two
   * together, the password judged first.
   */
  const requireFresh = (proof: SignInProof | undefined, strength: 'fresh' | 'both' = 'fresh') => {
    const u = me();
    if (passwordUsable(u) && factors.isOn(u.id)) {
      const both = strength === 'both';
      if (!proof?.code || (both && !proof.password)) throw new ApiError(403, both ? TWO_STEP.both : TWO_STEP.code, both ? 'password_and_code' : 'code');
      if (both && proof.password === 'wrong') throw new ApiError(403, 'That is not your current password.', 'password_and_code');
      factors.fresh(u.id, proof.code, both ? 'password_and_code' : 'code');
      return;
    }
    if (passwordUsable(u)) {
      if (!proof?.password) throw new ApiError(403, 'Enter your current password to make this change.', 'password');
      if (proof.password === 'wrong') throw new ApiError(403, 'That is not your current password.', 'password');
      return;
    }
    if (!reauthed) throw new ApiError(403, 'Sign in again with single sign-on to make this change.', 'oidc');
  };
  const updateSignIn = (body: SignInSettingsUpdate): SignInSettings => {
    // The server's words and order: a version that is not a whole number is unreadable; one that is not current is stale.
    if (typeof body.version !== 'number' || !Number.isInteger(body.version) || body.version < 0) {
      throw new ApiError(400, 'The field version must be the whole number the settings were read with.');
    }
    if (body.version !== signInVersion) {
      throw new ApiError(409, 'The sign-in settings were changed by someone else while you were editing them. Reload and try again.', null, 'settings_changed');
    }
    const cur = signInView();
    // As the server judges it: by the values in effect (a cleared field is its default), and a secret sent always counts.
    const effective = (s: SignInSettings) => JSON.stringify([s.passwordEnabled.value, s.oidc.issuer.value, s.oidc.clientId.value, s.oidc.scopes.value,
      s.oidc.label.value, s.oidc.autoCreate.value, s.oidc.secretSet]);
    const before = effective(cur);
    const o = body.oidc ?? {};
    const fixed: [boolean, boolean, string][] = [
      ['passwordEnabled' in body, cur.passwordEnabled.fromEnvironment, 'Password sign-in'], ['issuer' in o, cur.oidc.issuer.fromEnvironment, 'The issuer'],
      ['clientId' in o, cur.oidc.clientId.fromEnvironment, 'The client id'], ['clientSecret' in o, cur.oidc.secretFromEnvironment, 'The client secret'],
    ];
    for (const [sent, env, name] of fixed) if (sent && env) throw new ApiError(409, `${name} is set by the server's environment and cannot be changed here.`);
    if (o.issuer && !o.issuer.startsWith('https://')) throw new ApiError(400, 'The issuer must be an https address.');
    const issuer = 'issuer' in o ? o.issuer ?? null : cur.oidc.issuer.value;
    const clientId = 'clientId' in o ? o.clientId ?? null : cur.oidc.clientId.value;
    if (body.passwordEnabled === false) {
      if (!issuer || !clientId) throw new ApiError(409, 'Password sign-in cannot be turned off until single sign-on is set up.');
      if (!cur.keysInDataDir) throw new ApiError(409, 'Password sign-in cannot be turned off while the signing keys are not being kept in the data folder.');
      if (!me().hasOidc) throw new ApiError(409, 'Connect your own account to single sign-on before turning password sign-in off.');
    }
    if (o.clientSecret && !cur.keysInDataDir) {
      throw new ApiError(409, 'A client secret cannot be stored while the signing keys are not being kept in the data folder: it could not be read back after a restart.');
    }
    const sensitive = 'passwordEnabled' in body || 'issuer' in o || 'clientId' in o || 'clientSecret' in o || 'autoCreate' in o;
    if (sensitive) requireFresh(body.proof);
    if (body.passwordEnabled !== undefined) signIn.passwordEnabled = body.passwordEnabled;
    if ('issuer' in o) {
      if (o.issuer !== cur.oidc.issuer.value && !('clientSecret' in o)) signIn.secretSet = false;
      signIn.issuer = o.issuer ?? null;
    }
    if ('clientId' in o) signIn.clientId = o.clientId ?? null;
    if ('clientSecret' in o) signIn.secretSet = !!o.clientSecret;
    if ('scopes' in o) signIn.scopes = o.scopes ?? null;
    if ('label' in o) signIn.label = o.label ?? null;
    if (o.autoCreate !== undefined) signIn.autoCreate = o.autoCreate;
    if (effective(signInView()) !== before || !!o.clientSecret) signInVersion++;
    reauthed = false;
    return signInView();
  };

  // ---------- budgets (SPEC 4.10) ----------
  // Whether each may be changed is the caller's (SPEC 4.39), added as it is read (`budgetFor`).
  type StoredBudget = Omit<Budget, 'canEdit'>;
  let budgets: StoredBudget[] = [
    { id: FIXTURE_BUDGET_ID, name: 'Household', weekCountWeekday: 'friday', createdAt: daysFromNow(-400) },
    { id: FIXTURE_SECOND_BUDGET_ID, name: 'Trying things out', weekCountWeekday: 'thursday', createdAt: daysFromNow(-30) },
  ];
  const SEEDS: Record<string, () => BudgetSeed> = { [FIXTURE_BUDGET_ID]: householdSeed, [FIXTURE_SECOND_BUDGET_ID]: trialSeed };
  const byName = (list: StoredBudget[]) => [...list].sort((a, b) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base' }) || a.id.localeCompare(b.id));
  /** As BudgetVisibility: the signed-in person's access to a budget, read on every request; every budget may be edited by an administrator. */
  const accessTo = (budgetId: string): BudgetAccess | null => {
    const u = me();
    if (!budgets.some((b) => b.id === budgetId)) return null;
    return u.isAdmin ? 'edit' : u.budgets.find((g) => g.budgetId === budgetId)?.access ?? null;
  };
  const budgetFor = (b: StoredBudget): Budget => ({ ...b, canEdit: accessTo(b.id) === 'edit' });
  const visibleBudgets = (): Budget[] => byName(budgets.filter((b) => accessTo(b.id) !== null)).map(budgetFor);
  const byBudgetId = (list: BudgetGrant[]) => [...list].sort((a, b) => a.budgetId.localeCompare(b.budgetId));
  options.giveAccess?.((budgetId, access) => {
    const u = me();
    u.budgets = byBudgetId([...u.budgets.filter((g) => g.budgetId !== budgetId), ...(access ? [{ budgetId, access }] : [])]);
  });
  /** As BudgetGrants.JudgeAsync: the `budgets` of a request, in budget id order, or its refusal. */
  const judgeGrants = (body: { budgets?: BudgetGrant[] }, required: boolean): BudgetGrant[] => {
    if ('budgetIds' in body) throw new ApiError(400, GRANTS_OLD);
    if (!body.budgets) {
      if (required) throw new ApiError(400, GRANTS_MISSING);
      return [];
    }
    if (body.budgets.some((g) => !g.budgetId || (g.access !== 'view' && g.access !== 'edit'))) throw new ApiError(400, GRANT_INCOMPLETE);
    if (new Set(body.budgets.map((g) => g.budgetId)).size !== body.budgets.length) throw new ApiError(400, GRANT_TWICE);
    const unknown = body.budgets.find((g) => !budgets.some((b) => b.id === g.budgetId));
    if (unknown) throw new ApiError(400, `There is no budget with id ${unknown.budgetId}.`);
    return byBudgetId(body.budgets.map(({ budgetId, access }) => ({ budgetId, access })));
  };
  /** Like the server's access filter: one 404 for a budget that does not exist and one the caller may not see. */
  const requireBudget = (budgetId: string) => {
    if (accessTo(budgetId) !== null) return;
    options.onBudgetNotFound?.(budgetId);
    throw new ApiError(404, 'There is no such budget, or you do not have access to it.', null, BUDGET_NOT_FOUND);
  };
  const budgetNamed = (name: string | undefined): string => {
    const v = (name ?? '').trim();
    if (!v || v.length > 60) throw new ApiError(400, 'A budget name must be 1 to 60 characters.');
    return v;
  };
  const nameTaken = (name: string, except?: string) => budgets.some((b) => b.id !== except && b.name.toLowerCase() === name.toLowerCase());
  let budgetsMade = 0;
  /** Each budget's copy (SPEC 4.43, BudgetCopy): what a new budget would take from it with the two ticks. Set as the budget is made. */
  const copyOf = new Map<string, (categories: boolean, payees: boolean) => { seed: BudgetSeed; copied: CopiedCounts }>();
  const bound = new Map<string, BudgetApi>();
  const forBudget = (budgetId: string): BudgetApi => {
    let made = bound.get(budgetId);
    if (!made) { made = guarded(budgetId, makeBudget(budgetId, (SEEDS[budgetId] ?? emptySeed)())); bound.set(budgetId, made); }
    return made;
  };
  /**
   * As BudgetAccessFilter (SPEC 4.39): for someone who may only view the budget, anything not in `OPEN_TO_VIEWERS` is refused before it
   * runs, so a new write is refused without anyone remembering it. Signed out, or out of sight, the endpoint answers as it always did.
   */
  function guarded(budgetId: string, b: BudgetApi): BudgetApi {
    const refused = (): Promise<never> => {
      options.onBudgetViewOnly?.(budgetId, VIEW_ONLY_DETAIL);
      return fail(403, VIEW_ONLY_DETAIL, null, BUDGET_VIEW_ONLY);
    };
    return Object.fromEntries(Object.entries(b).map(([name, call]) => [name,
      typeof call !== 'function' || OPEN_TO_VIEWERS.has(name) ? call
        : (...args: unknown[]) => (signedIn && accessTo(budgetId) === 'view' ? refused() : (call as (...a: unknown[]) => unknown)(...args)),
    ])) as unknown as BudgetApi;
  }

  /** One budget's data and its endpoints. Every call checks first that the budget exists and the caller may see it. */
  function makeBudget(budgetId: string, seed: BudgetSeed): BudgetApi {
    const requireSignIn = <T>(fn: () => T | Promise<T>): Promise<T> => signedInOnly(() => { requireBudget(budgetId); return fn(); });
    const weekday = () => budgets.find((b) => b.id === budgetId)?.weekCountWeekday ?? seed.weekCountWeekday;
    const groups: SeedGroup[] = seed.groups;
    let scheduled: ScheduledItem[] = seed.scheduled.map((s) => ({ ...s, budgetId }));
    let txns: SeedTransaction[] = seed.txns;
    const accounts = seed.accounts;
    // The AI assistant's marks (SPEC 4.42, AssistantMark), one a row by its id: what the row had when the assistant left it.
    type StoredMark = { id: string; categoryId: string | null; isIncome: boolean; gaveCategory: boolean; approved: boolean; on: IsoDate };
    const marks = new Map<string, StoredMark>();
    for (const m of budgetId === FIXTURE_BUDGET_ID ? options.assistantMarks ?? [] : []) {
      const t = txns.find((x) => x.id === m.transactionId);
      if (!t) continue;
      // Only a bank row is ever marked: one marked not cleared waits again.
      t.bankImportId ??= `bank-feed:assistant-${t.id}`;
      marks.set(t.id, { id: newId('am'), categoryId: t.categoryId, isIncome: t.isIncome, gaveCategory: m.gaveCategory, approved: m.approved, on: m.on ?? '2026-12-09' });
    }
    /**
     * As AssistantMark.Shows: the row's mark while it still shows, or null. Neither a split nor a transfer, still the category
     * and income the assistant left, and waiting exactly when it did not approve it.
     */
    const markShown = (t: SeedTransaction): StoredMark | null => {
      const m = marks.get(t.id);
      return m && !t.splits.length && !t.transferAccountId && t.categoryId === m.categoryId && t.isIncome === m.isIncome && t.needsApproval === !m.approved ? m : null;
    };
    const markView = (t: SeedTransaction): AssistantMark | null => {
      const m = markShown(t);
      return m && { id: m.id, what: m.gaveCategory && m.approved ? 'both' : m.gaveCategory ? 'categorised' : 'approved', on: m.on };
    };
    /** POST /transactions/assistant-checked: removes the marks named, whatever they show; one gone is no error. */
    const assistantChecked = (body: AssistantCheckedRequest): AssistantChecked => {
      const ids = Array.isArray(body.markIds) ? body.markIds : [];
      if (ids.length < 1 || ids.length > 5000) throw new ApiError(400, MARK_IDS_RANGE);
      let checked = 0;
      for (const [txId, m] of [...marks]) if (ids.includes(m.id)) { marks.delete(txId); checked++; }
      return { checked };
    };
    const hidden = new Set<string>(seed.hiddenIds ?? []);
    /** Needs snoozed for a month (SPEC 4.47), as "month|category". */
    const snoozes = new Set<string>();
    options.hideHoldingMoney?.(budgetId, (categoryId) => { hidden.add(categoryId); });
    // Priority of each category; anything not listed is important (the default).
    const priorities = new Map<string, Priority>(seed.priorities);
    const priorityOf = (id: string): Priority => priorities.get(id) ?? 'important';
    const RANK: Record<Priority, number> = { critical: 0, criticalSavings: 1, important: 2, flexible: 3, savings: 4 };
    /** As BudgetSnapshot.IsGoal: flexible savings asks for nothing and falls due on nothing (SPEC 4.46), but for the monthly buffer in effect. */
    const isGoal = (id: string) => priorityOf(id) === 'savings' && bufferInEffect() !== id;
    // Valuations (SPEC 4.29), as ValuationService answers them.
    const valuations = fixtureValuations({
      today: FIXTURE_TODAY, newId, requireTracking: (id) => requireTracking(id),
      seed: accounts.filter((a) => a.group === 'tracking').flatMap((a) => (a.valuations ?? []).map(([date, amountCents]) => ({ accountId: a.id, date, amountCents }))),
    });
    let unallocated = seed.unallocated;
    // Payees (SPEC 4.12): each answers to every name in `names`, its own included; a name means one payee in a budget.
    // `provisional` (SPEC 4.12, "Provisional payees"): made by a bank feed row, left out of both lists and Delete unused until
    // a row naming it is approved or a person or ingest names it (`confirmPayee`), once and for good.
    // `categoryChoice` (SPEC 4.12, "The payee's category"): how its category is read from its history; no category is stored.
    type FixturePayee = { id: string; name: string; categoryChoice: CategoryChoice; names: PayeeOtherName[]; provisional?: boolean;
      /** The card or loan it is set to pay (SPEC 4.24). */
      paymentAccountId?: string | null };
    let payees: FixturePayee[] = [];
    const normName = (s: string) => s.split(' ').filter(Boolean).join(' ').toUpperCase();
    const payeeFor = (name: string) => payees.find((p) => p.names.some((n) => normName(n.name) === normName(name)));
    const rememberPayee = (name: string) => {
      let p = payeeFor(name);
      if (!p) {
        const shown = name.split(' ').filter(Boolean).join(' ');
        p = { id: newId('p'), name: shown, categoryChoice: 'mostUsed', names: [{ id: newId('pn'), name: shown }] };
        payees.push(p);
      }
      return p;
    };
    /** As ProvisionalPayees.Confirm: a provisional payee stops being one; nothing else about it changes. */
    const confirmPayee = (id: string | null | undefined) => {
      const p = id ? payees.find((x) => x.id === id) : undefined;
      if (p?.provisional) p.provisional = false;
    };
    /** A payee a person or ingest names (TransactionWriter, IngestService): found or made, and confirmed. */
    const namePayee = (name: string) => {
      const p = rememberPayee(name);
      confirmPayee(p.id);
      return p;
    };
    /** The payees Budget settings and the Payee box offer: never a provisional one (PayeeService.AllAsync, PayeeDirectory.SearchAsync). */
    const listedPayees = () => payees.filter((p) => !p.provisional);
    // Payee rules (SPEC 4.12, "Payee rules"): a bank feed row whose name a rule matches takes the rule's payee.
    type FixtureRule = { id: string; kind: PayeeRuleKind; text: string; payeeId: string };
    /** The server's words (PayeeService.RuleExistsDetail and RequestLog.UnreadableDetail), pinned by payeeRules.test.ts. */
    const PAYEE_RULE_EXISTS = 'Another rule already uses this text.';
    const UNREADABLE_BODY = 'The request could not be read: something is missing, has the wrong type, or is not one of the choices its field takes.';
    /** PayeeService.CategoryChoiceEmpty, pinned by payeeCategory.test.ts. */
    const CATEGORY_CHOICE_EMPTY = 'categoryChoice cannot be empty: mostUsed or lastUsed.';
    /** PayeeService.PaymentAccountRefusal, pinned by payeePayments.test.ts. */
    const PAYMENT_ACCOUNT_REFUSAL = 'Choose an open card or loan.';
    const isPayable = (a: SeedAccount | undefined) => a?.group === 'credit' || a?.group === 'loan';
    let payeeRules: FixtureRule[] = [];
    /** As PayeeRules.Match: an equals rule naming the whole name, else the longest contains text in it, ties by text then id. */
    const matchRule = (name: string): FixtureRule | undefined => {
      const key = normName(name);
      if (!key) return undefined;
      let best: { rule: FixtureRule; text: string } | undefined;
      for (const rule of payeeRules) {
        const text = normName(rule.text);
        if (!text || !(rule.kind === 'equals' ? text === key : key.includes(text))) continue;
        const beats = !best ? true
          : rule.kind !== best.rule.kind ? rule.kind === 'equals'
          : text.length !== best.text.length ? text.length > best.text.length
          : text !== best.text ? text < best.text
          : rule.id < best.rule.id;
        if (beats) best = { rule, text };
      }
      return best?.rule;
    };
    /** A row the bank feed brought in (its import id is the feed's). */
    const isFedRow = (id: string) => [...imported].some(([k, v]) => v === id && k.startsWith('bank-feed:'));
    /**
     * As TransactionWriter.SetState: clearing a row approves it; a person marking a bank feed row not cleared puts it back to
     * waiting for approval (SPEC 4.20). A row already uncleared keeps its approval.
     */
    const setState = (t: SeedTransaction, state: TransactionState) => {
      if (state !== 'uncleared') t.needsApproval = false;
      else if (t.state !== 'uncleared' && isFedRow(t.id)) t.needsApproval = true;
      t.state = state;
    };
    /**
     * As PayeeService.ApplyRulesToWaitingAsync: every row still waiting for approval whose payee is provisional moves to the payee
     * the rules give its payee's name, taking its category if it has no budget effect of its own; answers how many moved.
     */
    const applyRulesToWaiting = () => {
      let applied = 0;
      for (const t of txns) {
        // A row on a closed account is left where it is, as on the server.
        const p = t.needsApproval && t.payeeId && !accounts.find((a) => a.id === t.accountId)?.isClosed ? payees.find((x) => x.id === t.payeeId) : undefined;
        if (!p?.provisional) continue;
        const rule = matchRule(p.name);
        if (!rule || rule.payeeId === t.payeeId) continue;
        t.payeeId = rule.payeeId;
        t.payeeName = payees.find((x) => x.id === rule.payeeId)?.name ?? null;
        giveMovedPayeeCategory(t);
        applied++;
      }
      return applied;
    };
    /** A rule's text as the server cleans it (PayeeDirectory.Clean, field `text`). */
    const ruleText = (text: string | undefined) => {
      if (!text || !text.trim()) throw new ApiError(400, 'text cannot be empty.');
      if (text.trim().length > 200) throw new ApiError(400, 'text is too long: it can be at most 200 characters.');
      return text.split(' ').filter(Boolean).join(' ');
    };
    /** As PayeeService.RequireRuleFreeAsync: one rule per kind and text in a budget. */
    const requireRuleFree = (kind: PayeeRuleKind, text: string, self?: string) => {
      if (payeeRules.some((r) => r.id !== self && r.kind === kind && normName(r.text) === normName(text))) {
        throw new ApiError(409, PAYEE_RULE_EXISTS, null, 'payee_rule_exists');
      }
    };
    /** A kind as the body binds it: missing is the endpoint's words; a word that is not a kind is the bind refusal (a PATCH names the field). */
    const requireRuleKind = (kind: unknown, missing: string, patchField = false): PayeeRuleKind => {
      if (kind === undefined || kind === null) throw new ApiError(400, missing);
      if (kind !== 'equals' && kind !== 'contains') throw new ApiError(400, patchField ? `${UNREADABLE_BODY} Field: $.kind.` : UNREADABLE_BODY);
      return kind;
    };
    const imported = new Map<string, string>();
    const tombstones = new Set<string>();
    // Seed rows that hold a bank feed import id (a proposed match, a bank row on its own): the note becomes the import id.
    for (const t of txns) if (t.bankImportId) { imported.set(t.bankImportId, t.id); delete t.bankImportId; }
    /** The import id a row holds, if any. */
    const importIdOf = (id: string) => [...imported].find(([, v]) => v === id)?.[0];
    /**
     * As the server's register rows (SPEC 4.19): `bank` for a bank feed row still waiting that is not a match; `typed` for a row typed
     * by hand (no import id, not waiting, not reconciled, not a starting balance or balancing row); otherwise null.
     */
    const matchRoleOf = (t: SeedTransaction): 'bank' | 'typed' | null => {
      const key = importIdOf(t.id);
      if (key) return key.startsWith('bank-feed:') && t.needsApproval && !t.match ? 'bank' : null;
      return !t.needsApproval && !t.isStartingBalance && !t.isBalancing && t.state !== 'reconciled' ? 'typed' : null;
    };
    // ---------- bank feed connections and links (docs/SPEC.md 4.18) ----------
    const atDay = (offset: number, h: number, m: number): Date => { const d = addDays(parseIso(FIXTURE_TODAY), offset); d.setHours(h, m); return d; };
    const feeds = fixtureBankFeedLinks({
      budgetId, seeded: budgetId === FIXTURE_BUDGET_ID, seed: options.bankFeedLinks ?? {}, isAdmin: () => me().isAdmin, connectReady,
      today: FIXTURE_TODAY, now: fixtureNow, at: atDay, newId,
      account: (id) => accounts.find((a) => a.id === id), hasTransactions: (id) => txns.some((t) => t.accountId === id),
      addStartingBalance: (accountId, date, cents) => {
        txns.push({ ...blankTx(accountId, date, cents), payeeName: 'Starting balance', state: 'cleared', isStartingBalance: true });
      },
      rowsToJudge: (accountId, date) => txns.filter((t) => t.accountId === accountId && (t.date < date || t.isStartingBalance)),
    });
    const assistant = fixtureAssistant({
      seed: budgetId === FIXTURE_BUDGET_ID ? options.assistant ?? {} : {}, isAdmin: () => me().isAdmin, maker: () => me().displayName,
      today: FIXTURE_TODAY, newId, requireFresh,
    });
    const ynab = fixtureYnabImport(() => me().isAdmin, {
      get: () => budgets.find((x) => x.id === budgetId)?.importSourceId ?? null,
      set: (planId) => { const b = budgets.find((x) => x.id === budgetId); if (b) b.importSourceId = planId; },
    });
    // Stored sort orders, as the server keeps SortOrder (CategoryService): a number on every group, category and line item,
    // set by a PATCH, last + 1 on a create or a move to a new place without one, and every list drawn sorted by (sortOrder,
    // name with case ignored as the server's OrdinalIgnoreCase does, id).
    const orders = new Map<string, number>();
    groups.forEach((g, gi) => {
      orders.set(g.id, gi);
      g.categories.forEach((c, ci) => { orders.set(c.id, ci); (c.items ?? []).forEach((i, ii) => orders.set(i.id, ii)); });
    });
    const orderOf = (id: string) => orders.get(id) ?? Number.MAX_SAFE_INTEGER;
    const ordinal = (a: string, b: string) => (a < b ? -1 : a > b ? 1 : 0);
    const byOrder = (a: { id: string; name: string }, b: { id: string; name: string }) =>
      orderOf(a.id) - orderOf(b.id) || ordinal(a.name.toUpperCase(), b.name.toUpperCase()) || ordinal(a.id, b.id);
    /** Sorts every list as the server orders it. Called after every write that can change a name, a number or a place. */
    const resort = () => {
      groups.sort(byOrder);
      for (const g of groups) { g.categories.sort(byOrder); for (const c of g.categories) c.items?.sort(byOrder); }
    };
    /** One more than the highest number beside `self` in a list (CategoryService.LastOrderAsync), 0 in an empty one. */
    const nextOrder = (list: readonly { id: string }[], self?: string) => Math.max(-1, ...list.filter((x) => x.id !== self).map((x) => orderOf(x.id))) + 1;
    /** As PaymentCategories.CreateForAsync: the payment group of a kind, found by its system kind, made when there is none. */
    const paymentGroup = (kind: 'cardPayments' | 'loanPayments'): SeedGroup => {
      const found = groups.find((g) => g.systemKind === kind);
      if (found) return found;
      const g: SeedGroup = { id: newId('g'), name: kind === 'cardPayments' ? 'Credit card payments' : 'Loan repayments', categories: [], systemKind: kind };
      orders.set(g.id, nextOrder(groups));
      groups.push(g);
      return g;
    };

    for (const tx of txns) {
      if (tx.payeeName && !tx.isStartingBalance && !tx.transferAccountId && !tx.isIncome) {
        tx.payeeId = rememberPayee(tx.payeeName).id;
      }
    }
    for (const [payeeName, otherName] of seed.otherPayeeNames ?? []) rememberPayee(payeeName).names.push({ id: newId('pn'), name: otherName });
    for (const payeeName of seed.unusedPayees ?? []) rememberPayee(payeeName);
    for (const p of seed.payees ?? []) {
      const made = rememberPayee(p.name);
      made.categoryChoice = p.categoryChoice;
      for (const other of p.otherNames) made.names.push({ id: newId('pn'), name: other });
    }
    for (const r of seed.payeeRules ?? []) {
      const p = payeeFor(r.payee);
      if (p) payeeRules.push({ id: newId('pr'), kind: r.kind, text: r.text, payeeId: p.id });
    }

    // ---------- helpers ----------
    const allLeaves = (): SeedLeaf[] => groups.flatMap((g) => g.categories.flatMap((c) => c.items ?? (c.leaf ? [c.leaf] : [])));
    const leafById = (id: string) => allLeaves().find((l) => l.id === id);
    const findCat = (id: string): { g: SeedGroup; c: SeedCategory; parent?: SeedCategory } | undefined => {
      for (const g of groups) for (const c of g.categories) {
        if (c.id === id) return { g, c };
        const item = c.items?.find((i) => i.id === id);
        if (item) return { g, c: { id: item.id, name: item.name, leaf: item }, parent: c };
      }
      return undefined;
    };
    const categoryName = (id: string | null | undefined): string | null => (id ? findCat(id)?.c.name ?? null : null);
    /** As the server: a payment category is hidden only while its account is closed and it holds nothing this month. */
    const refusePaymentHide = (name: string, leaf: SeedLeaf) => {
      const account = accounts.find((a) => a.paymentCategoryId === leaf.id);
      if (!account) return;
      if (!account.isClosed) throw new ApiError(409, `${name} is the payment category of ${account.name}. Close the account to hide it.`);
      if (leaf.available > 0) throw new ApiError(409, `${name} has ${formatMoney(leaf.available)} available this month. Move it to another category before hiding it.`);
      if (leaf.available < 0) throw new ApiError(409, `${name} is overspent by ${formatMoney(-leaf.available)} this month. Cover it before hiding it.`);
    };
    const topLevel = (accountId: string) => txns.filter((t) => t.accountId === accountId);
    const latestValuation = (accountId: string) => valuations.valueOf(accountId);
    // A loan's rates over time (SPEC 4.25), as the server's LoanRate rows, oldest first.
    const loanRates = new Map<string, LoanRate[]>();
    const ratesOf = (a: SeedAccount): LoanRate[] => {
      let list = loanRates.get(a.id);
      if (!list) {
        const rate = a.loan?.rateBasisPoints ?? null;
        list = (a.pastRates ?? (rate === null ? [] : [{ fromDate: '2026-11-01', rateBasisPoints: rate }])).map((r) => ({ id: newId('rate'), ...r }));
        loanRates.set(a.id, list);
      }
      return list;
    };
    /** As AccountService.CurrentRate: the latest started by then, or the first when none has. */
    const rateOn = (a: SeedAccount, on: string) => {
      const list = ratesOf(a);
      return ([...list].reverse().find((r) => r.fromDate <= on) ?? list[0])?.rateBasisPoints ?? null;
    };
    const setRate = (a: SeedAccount, fromDate: string, rateBasisPoints: number) => {
      const list = ratesOf(a);
      const sameDay = list.find((r) => r.fromDate === fromDate);
      if (sameDay) sameDay.rateBasisPoints = rateBasisPoints;
      else list.push({ id: newId('rate'), fromDate, rateBasisPoints });
      list.sort((x, y) => x.fromDate.localeCompare(y.fromDate));
    };
    /** As LoanRate.Check. */
    const refuseRate = (rate: number | undefined) => {
      if (rate !== undefined && (rate < 0 || rate > 10000)) throw new ApiError(400, 'A loan rate must be between 0% and 100%.');
    };
    const loanWithRates = (id: string) => {
      const a = accounts.find((x) => x.id === id);
      if (!a) throw new ApiError(404, `There is no account with id ${id}.`);
      if (a.group !== 'loan') throw new ApiError(400, 'Only a loan account has rates.');
      return a;
    };
    const accountView = (id: string): Account => {
      const a = accounts.find((x) => x.id === id);
      if (!a) throw new ApiError(404, 'There is no such account.');
      const rows = topLevel(id);
      const balance = a.group === 'tracking' ? latestValuation(id) : rows.reduce((s, t) => s + t.amountCents, 0);
      const cleared = a.group === 'tracking' ? balance : rows.filter((t) => t.state !== 'uncleared').reduce((s, t) => s + t.amountCents, 0);
      const toApprove = a.group === 'tracking' ? 0 : rows.filter((t) => t.needsApproval).reduce((s, t) => s + t.amountCents, 0);
      return {
        id: a.id, budgetId, name: a.name, group: a.group, trackingKind: a.trackingKind, balanceCents: balance, clearedBalanceCents: cleared,
        toApproveCents: toApprove, notClearedCents: balance - cleared - toApprove,
        isClosed: a.isClosed, hasTransactions: rows.length > 0,
        // Like the server: rows waiting for approval or a category, none on a tracking account.
        attentionCount: rows.filter(countsForAttention).length,
        paymentCategoryId: a.paymentCategoryId, lastReconciledAt: a.lastReconciledAt,
        // Like AccountService: one holder at a time, the shown need by a date (its own next date, on or off), else the terms.
        loan: a.loan && { rateBasisPoints: rateOn(a, FIXTURE_TODAY) ?? a.loan.rateBasisPoints, repaymentCents: a.loan.repaymentCents, frequency: a.loan.frequency,
          offsetAccountId: a.loan.offsetAccountId, nextDue: loanNextDue(a.paymentCategoryId, a.loan) },
        // As AccountService: the feed view for an admin, and whether it is stopped for everyone.
        bankFeed: me().isAdmin ? feeds.viewFor(id) : null, bankFeedStopped: feeds.viewFor(id)?.stopped ?? false,
        // As AccountBalances.OwingTodayAsync, the loan simulator's start balance; null on any other kind.
        owingTodayCents: a.group === 'loan' ? owingToday(rows, FIXTURE_TODAY) : null,
      };
    };
    const txView = (stored: SeedTransaction): Omit<Transaction, 'runningBalanceCents'> => {
      // isBalancing and lone are the fixture's own notes; the server never sends them.
      const t = { ...stored };
      delete t.isBalancing;
      delete t.lone;
      delete t.match;
      return {
        ...t, budgetId, categoryName: categoryName(t.categoryId), needsAttention: needsAttention(stored), needsCategory: needsCategory(stored),
        countsToCategorise: countsToCategorise(stored), countsForAttention: countsForAttention(stored), undoStepId: null,
        transferCategory: transferCategory(stored),
        // As the server's TickGivesCategory (review A2): waits for a category that a tick gives it.
        tickGivesCategory: needsCategory(stored) && !!transferCategory(stored)?.onWriteCategoryId,
        loneLeg: isLone(stored),
        // As the server: a match still waiting for approval (SPEC 4.19); approving it accepts the match.
        proposedMatch: !!stored.match && stored.needsApproval,
        matchRole: matchRoleOf(stored),
        assistantMark: markView(stored),
        splits: t.splits.map((s) => ({ ...s, categoryName: categoryName(s.categoryId) ?? s.categoryName })),
      };
    };
    const withRunning = (t: SeedTransaction): Transaction =>
      orderRegister(topLevel(t.accountId).map(txView)).find((x) => x.id === t.id) ?? { ...txView(t), runningBalanceCents: 0 };
    /**
     * Whether a PATCH to a reconciled row changes only what ReconciledLock leaves open: its category or income, and its
     * existing split lines' categories (same lines, amounts and notes, in order). A locked field sent with the value it
     * already has is no change.
     */
    /**
     * As ReconciledLock.ChangedFields: the locked fields an edit changes, in words, in the order the question names them; none when
     * it changes only the budget effect (its category, income or its lines' categories). Another name of the same payee is no change.
     */
    const lockedFieldsChanged = (t: SeedTransaction, body: UpdateTransactionRequest): string[] => {
      const b = body as Record<string, unknown>;
      const differs = (k: string, now: unknown) => k in b && (b[k] ?? null) !== (now ?? null);
      const fields: string[] = [];
      if (differs('amountCents', t.amountCents)) fields.push('amount');
      if (differs('date', t.date)) fields.push('date');
      if (differs('accountId', t.accountId)) fields.push('account');
      if (('state' in b && b.state !== t.state) || ('cleared' in b && (b.cleared ? 'cleared' : 'uncleared') !== t.state)) fields.push('cleared state');
      if ('payeeName' in b) {
        const name = typeof b.payeeName === 'string' && b.payeeName.trim() ? b.payeeName : null;
        if ((name ? payeeFor(name)?.id ?? `new:${name}` : null) !== (t.payeeId ?? null)) fields.push('payee');
      }
      if (differs('memo', t.memo)) fields.push('memo');
      if (differs('transferAccountId', t.transferAccountId)) fields.push('transfer');
      const lines = (body as { splits?: { amountCents: number; memo?: string }[] | null }).splits;
      if ('splits' in b && !(lines ? lines.length === t.splits.length && lines.every((l, i) => l.amountCents === t.splits[i]?.amountCents && (l.memo ?? '') === t.splits[i]?.memo)
        : t.splits.length === 0)) fields.push('split lines');
      return fields;
    };
    /** As ReconciledLock.SaveWords, pinned by reconciledSave.test.ts. */
    const reconciledSaveWords = (payeeName: string | null | undefined, fields: string[]) =>
      `${payeeName ? payeeName : 'This transaction'} is reconciled. This changes its ${fields.length <= 1 ? fields.join('') : `${fields.slice(0, -1).join(', ')} and ${fields[fields.length - 1]}`}, so it goes back to cleared and the account will need reconciling again.`;
    /** A date in a list query, as the server's ParseDate reads it: yyyy-MM-dd within DateBounds, otherwise 400 bad_query. */
    const queryDate = (v: string | undefined, name: string): string | null => {
      if (!v) return null;
      const bad = (detail: string) => new ApiError(400, detail, null, 'bad_query');
      const d = /^\d{4}-\d{2}-\d{2}$/.test(v) ? parseIso(v) : null;
      if (!d || toIso(d) !== v) throw bad(`${name} must be a date written yyyy-MM-dd.`);
      if (v < '1900-01-01' || v > '2999-12-31') throw bad(`${name} must be between 1900-01-01 and 2999-12-31.`);
      return v;
    };
    /** The All accounts read (SPEC 4.4), as the server's TransactionQueries.AllAccountsAsync: its filters, refusals, order and totals. */
    const allAccountsRead = (q: AllAccountsQuery) => {
      const bad = (detail: string) => new ApiError(400, detail, null, 'bad_query');
      const missing = (what: string, id: string) => new ApiError(404, `There is no ${what} with id ${id}.`, null, 'filter_not_found');
      const idShape = /^[A-Za-z0-9-]+$/;
      const idOf = (v: string | undefined, name: string) => { if (!v) return null; if (!idShape.test(v)) throw bad(`${name} must be an id.`); return v; };
      const whole = (v: number | undefined, name: string, fallback: number, min: number, max: number) => {
        if (v === undefined) return fallback;
        if (!Number.isInteger(v) || v < min || v > max) throw bad(`${name} must be a whole number from ${min} to ${max}.`);
        return v;
      };
      const cat = q.category ?? '';
      const noCategory = cat === 'none', income = cat === 'income', byAssistant = cat === 'assistant';
      const categoryId = !cat || noCategory || income || byAssistant ? null : idShape.test(cat) ? cat : null;
      if (cat && !noCategory && !income && !byAssistant && !categoryId) throw bad('category must be a category id, none, income or assistant.');
      if (q.transfers !== undefined && q.transfers !== 'hide' && q.transfers !== 'show') throw bad('transfers must be show or hide.');
      const from = queryDate(q.from, 'from'), to = queryDate(q.to, 'to');
      if (from && to && from > to) throw bad('from must be on or before to.');
      const search = q.search?.trim() ? q.search.trim() : null;
      if (search && search.length > 200) throw bad('search must be at most 200 characters.');
      const payeeId = idOf(q.payeeId, 'payeeId'), accountId = idOf(q.accountId, 'accountId');
      const offset = whole(q.offset, 'offset', 0, 0, 2147483647 - 5000), limit = whole(q.limit, 'limit', 100, 1, 5000);
      if (categoryId && !findCat(categoryId)) throw missing('category', categoryId);
      if (payeeId && !payees.some((p) => p.id === payeeId)) throw missing('payee', payeeId);
      if (accountId && !accounts.some((a) => a.id === accountId)) throw missing('account', accountId);

      const fullName = (id: string | null | undefined): string | null => {
        const f = id ? findCat(id) : undefined;
        if (!f || !id) return null;
        return leafById(id)?.kind !== 'normal' ? f.c.name : [f.g.name, f.parent?.name, f.c.name].filter(Boolean).join(': ');
      };
      const nameOfAccount = (id: string | null) => accounts.find((a) => a.id === id)?.name ?? '';
      const onCash = (t: SeedTransaction) => groupOf(t.accountId) === 'cash';
      // As RegisterRows.ShowsTransferEffect: the cash leg stands for a transfer's budget effect, or the open other leg when
      // the cash account is closed.
      const standsForEffect = (t: SeedTransaction) => onCash(t)
        || (!!t.transferAccountId && groupOf(t.transferAccountId) === 'cash' && !!accounts.find((a) => a.id === t.transferAccountId)?.isClosed);
      const inCategory = (t: SeedTransaction, id: string) =>
        t.categoryId === id || t.splits.some((l) => l.categoryId === id) || (standsForEffect(t) && transferCategory(t)?.categoryId === id);
      const isIncomeRow = (t: SeedTransaction) => (t.transferAccountId && !isLone(t) ? standsForEffect(t) && !!transferCategory(t)?.isIncome : t.isIncome);
      const searchText = (t: SeedTransaction) => [t.payeeName, t.transferAccountId ? nameOfAccount(t.transferAccountId) : null, nameOfAccount(t.accountId), t.memo,
        fullName(t.categoryId), fullName(transferCategory(t)?.categoryId), ...t.splits.map((l) => fullName(l.categoryId))].filter((x): x is string => !!x);
      const order = new Map(txns.map((t, i) => [t, i]));
      const open = txns.filter((t) => accounts.some((a) => a.id === t.accountId && !a.isClosed))
        .sort((a, b) => b.date.localeCompare(a.date) || (order.get(b) ?? 0) - (order.get(a) ?? 0) || b.id.localeCompare(a.id));
      const matched = open.filter((t) => (!accountId || t.accountId === accountId) && (!payeeId || t.payeeId === payeeId)
        && (!from || t.date >= from) && (!to || t.date <= to) && (!noCategory || countsToCategorise(t)) && (!income || isIncomeRow(t))
        && (!categoryId || inCategory(t, categoryId)) && (!byAssistant || !!markShown(t)) && (!q.attention || countsForAttention(t)) && (q.transfers !== 'hide' || !t.transferAccountId || isLone(t))
        && (!search || searchText(t).some((x) => x.toLowerCase().includes(search.toLowerCase()))));
      let outCents = 0, inCents = 0;
      for (const t of matched) {
        // As RegisterRows.TransferEffectCents: with a category or income filter a transfer adds the cash leg's amount, whichever leg stands for it.
        // A lone leg adds its own amount, as an ordinary row does.
        const amounts = t.transferAccountId && !isLone(t) && (categoryId || income) ? [onCash(t) ? t.amountCents : -t.amountCents]
          : categoryId && t.splits.length ? t.splits.filter((l) => l.categoryId === categoryId).map((l) => l.amountCents) : [t.amountCents];
        for (const a of amounts) { if (a < 0) outCents -= a; else inCents += a; }
      }
      const list: AllAccountsList = {
        transactions: matched.slice(offset, offset + limit).map((t) => ({ ...txView(t), accountName: nameOfAccount(t.accountId) })),
        totalCount: matched.length,
        fingerprint: fingerprintOf(matched),
        outCents, inCents,
        toApproveCount: open.filter((t) => t.needsApproval && needsAttention(t)).length,
        toCategoriseCount: open.filter(countsToCategorise).length,
        assistantCount: open.filter((t) => !!markShown(t)).length,
        nextOffset: offset + limit < matched.length ? offset + limit : null,
      };
      return { list, matched };
    };
    /**
     * As the server's TransactionQueries.Fingerprint (SPEC 4.4): one value for the set of rows matched and the state each is
     * in, sorted by id, whatever the page or order. The fixtures keep no revision, so a row's state is its stored content: any
     * write that changes a row changes it (the server's revision also rises on a write that puts the same content back).
     */
    const fingerprintOf = (rows: SeedTransaction[]): string => {
      const text = [...rows].sort((a, b) => a.id.localeCompare(b.id)).map((t) => `${t.id}:${JSON.stringify(t)}`).join(';');
      let hash = 0x811c9dc5;
      for (let i = 0; i < text.length; i++) hash = Math.imul(hash ^ text.charCodeAt(i), 0x01000193) >>> 0;
      return `${rows.length}-${hash.toString(16).padStart(8, '0')}`;
    };
    /**
     * The rows a bulk filter names (SPEC 4.4), as the server's TransactionWriter.MatchingNowAsync: the filter read as the
     * list reads it (its words as text, as in a query), refused above 5,000 rows, when the count shown has changed, or when the
     * rows' fingerprint is not the one the read on screen gave.
     */
    const matchingNow = (f: BulkFilter, expectedCount: number, fingerprint: string): string[] => {
      if (f.attention !== undefined && f.attention !== 'true' && f.attention !== 'false') throw new ApiError(400, 'attention must be true or false.', null, 'bad_query');
      const { matched } = allAccountsRead({ ...f, attention: f.attention === 'true' ? true : undefined } as AllAccountsQuery);
      const n = (x: number) => x.toLocaleString('en-AU');
      if (matched.length > 5000) {
        throw new ApiError(400, `${n(matched.length)} transactions match, more than the 5,000 that can be changed at once. Narrow the filters first.`, null, 'bulk_too_many');
      }
      if (matched.length !== expectedCount) {
        throw new ApiError(409, `The list has changed since it was shown: ${n(matched.length)} transactions match now, not ${n(expectedCount)}. Check it again before changing them.`, null, 'bulk_count_changed');
      }
      if (fingerprintOf(matched) !== fingerprint) {
        throw new ApiError(409, 'The list has changed since it was shown. Check it again before changing them.', null, 'bulk_count_changed');
      }
      return matched.map((t) => t.id);
    };
    const findTx = (id: string) => {
      const t = txns.find((x) => x.id === id);
      if (!t) throw new ApiError(404, 'There is no such transaction.');
      return t;
    };
    const seedAccount = (id: string) => {
      const a = accounts.find((x) => x.id === id);
      if (!a) throw new ApiError(404, 'There is no such account.');
      return a;
    };
    // Like the server's TransactionRules (SPEC 3): a transfer needs a category only between cash and a loan or tracking
    // account, and then either leg's category or income will do. Nothing on a tracking account needs one, and nor does
    // a plain row the server's PlainRowTakesNoCategory exempts (a plain row on a loan: it has no budget effect).
    const groupOf = (id: string) => accounts.find((a) => a.id === id)?.group;
    const carriesEffect = (leg: string | undefined, other: string | undefined) => leg === 'cash' && (other === 'loan' || other === 'tracking');
    const otherLeg = (t: SeedTransaction) => (t.lone ? undefined : txns.find((o) => o !== t && !o.lone && o.accountId === t.transferAccountId && o.transferAccountId === t.accountId
      && o.date === t.date && o.amountCents === -t.amountCents));
    /**
     * As TransferLegs.IsLone (owner, 5 December 2026): a transfer leg whose other side is missing, judged by every rule here as the
     * ordinary row it is in the budget. The fixtures hold no pair ids, so it is a row stored as lone (SeedTransaction).
     */
    const isLone = (t: SeedTransaction) => !!t.transferAccountId && !!t.lone;
    /** TransactionRules.PlainRowTakesNoCategory through the client's one copy of it, for a plain row only. */
    const plainRowTakesNone = (accountId: string, transferAccountId: string | null | undefined) => !transferAccountId && plainRowTakesNoCategory(groupOf(accountId));
    const needsCategory = (t: SeedTransaction): boolean => {
      const group = groupOf(t.accountId);
      if (group === 'tracking' || plainRowTakesNone(t.accountId, isLone(t) ? null : t.transferAccountId) || t.isStartingBalance || t.isBalancing) return false;
      if (t.transferAccountId && !isLone(t)) {
        const other = groupOf(t.transferAccountId);
        if (!carriesEffect(group, other) && !carriesEffect(other, group)) return false;
        const o = otherLeg(t);
        return !(t.categoryId || o?.categoryId || t.isIncome || o?.isIncome);
      }
      return !t.categoryId && !t.splits.length && !t.isIncome;
    };
    const withoutEffect = (a: string | undefined, b: string | undefined) => !carriesEffect(a, b) && !carriesEffect(b, a);
    /**
     * The other account of a transfer, as TransactionShape.Check judges it, in its order and words: a different
     * account, one that exists, open (unless the row already transfers to it), and allowed with this one (a card
     * never transfers with a loan or tracking account). Null when the row is not a transfer.
     */
    const transferTarget = (fromId: string, toId: string | null | undefined, existingTransferId: string | null) => {
      if (!toId) return null;
      if (toId === fromId) throw new ApiError(400, 'A transfer needs two different accounts.');
      const to = accounts.find((a) => a.id === toId);
      if (!to) throw new ApiError(400, `There is no account with id ${toId}.`);
      if (to.isClosed && existingTransferId !== to.id) throw new ApiError(409, `${to.name} is closed. Reopen it to transfer to it.`);
      const a = groupOf(fromId), b = to.group;
      if ((a === 'credit' && (b === 'loan' || b === 'tracking')) || (b === 'credit' && (a === 'loan' || a === 'tracking'))) {
        throw new ApiError(400, 'A card can only transfer to or from a cash account or another card, not a loan or tracking account.');
      }
      return to;
    };
    /** TransactionShape's refusal of a category or income on a transfer where neither side carries the budget effect. */
    const refuseCategoryWithoutEffect = (fromId: string, to: { group: string } | null, categoryId: string | null | undefined, isIncome: boolean | undefined) => {
      if (to && (categoryId || isIncome) && withoutEffect(groupOf(fromId), to.group)) {
        throw new ApiError(400, 'This transfer takes no category or income. Only the cash side of a transfer with a loan or tracking account does.');
      }
    };
    const needsAttention = (t: SeedTransaction): boolean => groupOf(t.accountId) !== 'tracking' && (t.needsApproval || needsCategory(t));
    /**
     * As TransactionRules.CountsToCategorise and CountsForAttention (owner, 3 December 2026): the one counting rule. A row
     * that needs a category, except the loan leg of a transfer with an open cash account, counted on its cash leg. The
     * rows' own flags stay as needsCategory and needsAttention say.
     */
    const countedOnItsCashLeg = (t: SeedTransaction) => groupOf(t.accountId) === 'loan' && !!t.transferAccountId && !isLone(t)
      && groupOf(t.transferAccountId) === 'cash' && accounts.some((a) => a.id === t.transferAccountId && !a.isClosed);
    const countsToCategorise = (t: SeedTransaction): boolean => needsCategory(t) && !countedOnItsCashLeg(t);
    const countsForAttention = (t: SeedTransaction): boolean => groupOf(t.accountId) !== 'tracking' && (t.needsApproval || countsToCategorise(t));
    /**
     * TransactionShape's "has a category" for a hand edit, for both the field edit and { state }: a category, income, a
     * split, a transfer with no budget effect, or a plain row PlainRowTakesNoCategory exempts. A plain tracking row still needs one.
     */
    const shapeHasCategory = (accountId: string, to: { id: string; group: string } | null, categoryId: string | null, isIncome: boolean, lines: number) =>
      !!categoryId || isIncome || lines > 0 || (!!to && withoutEffect(groupOf(accountId), to.group)) || plainRowTakesNone(accountId, to?.id);
    /** The same for a stored row: a transfer leg counts the category or income its other leg carries. */
    const storedShapeHasCategory = (t: SeedTransaction) => {
      const pair = t.transferAccountId ? otherLeg(t) : undefined;
      // A lone leg is judged as the ordinary row it is.
      const to = t.transferAccountId && !isLone(t) ? accounts.find((a) => a.id === t.transferAccountId) ?? null : null;
      return shapeHasCategory(t.accountId, to, t.categoryId ?? pair?.categoryId ?? null, t.isIncome || !!pair?.isIncome, t.splits.length);
    };
    const STATE_RANK = { uncleared: 0, cleared: 1, reconciled: 2 } as const;
    /**
     * TransactionShape's category rule for a hand edit: a row with no category is refused when the state the edit asks
     * for, or a kept other leg's if more settled (a transfer is as settled as its more settled leg), is not uncleared,
     * unless it is a starting balance or a balancing row. The words come from the stored state, as the server's do.
     */
    const refuseUncategorised = (t: SeedTransaction, state: TransactionState, keptLeg: SeedTransaction | undefined, hasCategory: boolean) => {
      if (hasCategory || t.isStartingBalance || t.isBalancing) return;
      const settled = keptLeg && STATE_RANK[keptLeg.state] > STATE_RANK[state] ? keptLeg.state : state;
      if (settled === 'uncleared') return;
      throw new ApiError(409, t.state === 'cleared' ? 'This transaction is cleared, so it needs a category. Un-clear it before removing its category.'
        : t.state === 'reconciled' ? 'This transaction is reconciled, so it needs a category.'
        : keptLeg && keptLeg.state !== 'uncleared' ? `The other side of this transfer is ${keptLeg.state}, so it needs a category.`
        : 'Choose a category before clearing this transaction.');
    };
    /**
     * As TransactionShape.LoanPaymentCategory: a transfer between cash and a loan, either way, is a loan payment, which by
     * hand always takes the loan's payment category (owner, 4 December 2026). Null for any other pair.
     */
    const loanPaymentCategory = (aId: string, bId: string | null | undefined): string | null => {
      const a = accounts.find((x) => x.id === aId), b = accounts.find((x) => x.id === bId);
      const loan = a?.group === 'cash' && b?.group === 'loan' ? b : a?.group === 'loan' && b?.group === 'cash' ? a : undefined;
      return loan?.paymentCategoryId ?? null;
    };
    /**
     * As TransactionShape.LoanPaymentOnWrite, the one rule (owner, 4 December 2026; review B1 and A1): null when the pair is not
     * a loan payment. A hand write gives the loan's payment category only while the loan is open and the stored transfer's cash
     * leg is not reconciled (a new or moved transfer has none stored); otherwise it keeps the stored effect. `stored` is the
     * row the write replaces, if any; its transfer counts only while it joins the same two accounts.
     */
    const loanPaymentOnWrite = (accountId: string, transferAccountId: string | null | undefined, stored?: SeedTransaction) => {
      const payment = loanPaymentCategory(accountId, transferAccountId);
      if (!payment) return null;
      const loan = accounts.find((a) => a.id === (groupOf(accountId) === 'loan' ? accountId : transferAccountId));
      const same = stored && stored.accountId === accountId && stored.transferAccountId === transferAccountId ? stored : undefined;
      const pair = same ? otherLeg(same) : undefined;
      const kept = same ? { categoryId: same.categoryId ?? pair?.categoryId ?? null, isIncome: same.isIncome || !!pair?.isIncome } : null;
      const cashLegState = !same ? null : groupOf(accountId) === 'cash' ? same.state : pair?.state ?? null;
      const gives = !loan?.isClosed && cashLegState !== 'reconciled';
      const accepts = (categoryId: string | null | undefined, isIncome: boolean | undefined) =>
        ((categoryId ?? null) === payment && !isIncome) || (!gives && !!kept && kept.categoryId === (categoryId ?? null) && kept.isIncome === !!isIncome);
      return { payment, gives, accepts };
    };
    /** TransactionShape's refusal of a loan payment's effect that a hand write may not store, in its words and code. */
    const refuseOtherLoanPaymentCategory = (fromId: string, toId: string | undefined, categoryId: string | null | undefined, isIncome: boolean | undefined, stored?: SeedTransaction) => {
      if (loanPaymentOnWrite(fromId, toId, stored)?.accepts(categoryId, isIncome) === false) {
        throw new ApiError(400, "A payment to or from a loan always uses the loan's payment category, so it takes no other category or income.", null, 'loan_payment_category');
      }
    };
    /** As TransactionWriter.GiveLoanPaymentCategory: a hand write to a stored loan payment gives its cash leg the payment category, where the rule says so. */
    const giveLoanPaymentCategory = (t: SeedTransaction) => {
      if (isLone(t)) return;
      const rule = loanPaymentOnWrite(t.accountId, t.transferAccountId, t);
      const cashLeg = !rule?.gives ? undefined : groupOf(t.accountId) === 'cash' ? t : otherLeg(t);
      if (rule && cashLeg) { cashLeg.categoryId = rule.payment; cashLeg.isIncome = false; }
    };
    /**
     * Like the server's TransactionQueries (SPEC 4.4): a transfer's budget effect on both legs. A card payment shows the
     * card's payment category, fixed; a transfer between cash and a loan or tracking account the category or income on
     * whichever leg holds it, fixed for a loan payment (owner, 4 December 2026); any other transfer, and a plain row, none.
     */
    const transferCategory = (t: SeedTransaction): Transaction['transferCategory'] => {
      const here = accounts.find((a) => a.id === t.accountId), there = accounts.find((a) => a.id === t.transferAccountId);
      // None for a lone leg: its own category or income is its effect, as an ordinary row's is.
      if (!here || !there || isLone(t)) return null;
      const card = here.group === 'cash' && there.group === 'credit' ? there : here.group === 'credit' && there.group === 'cash' ? here : undefined;
      if (card) return { categoryId: card.paymentCategoryId, categoryName: categoryName(card.paymentCategoryId), isIncome: false, fixed: true, onWriteCategoryId: null, onWriteCategoryName: null, paymentCategoryId: null, paymentCategoryName: null, paymentCategoryHidden: false };
      if (withoutEffect(here.group, there.group)) return null;
      const o = otherLeg(t);
      const categoryId = t.categoryId ?? o?.categoryId ?? null;
      // The category a hand write would store (review B2): from the one rule, so the client works nothing out.
      const rule = loanPaymentOnWrite(t.accountId, there.id, t);
      const onWriteCategoryId = rule?.gives ? rule.payment : null;
      return {
        categoryId, categoryName: categoryName(categoryId), isIncome: t.isIncome || !!o?.isIncome, fixed: !!loanPaymentCategory(t.accountId, there.id),
        onWriteCategoryId, onWriteCategoryName: categoryName(onWriteCategoryId),
        paymentCategoryId: rule?.payment ?? null, paymentCategoryName: categoryName(rule?.payment ?? null),
        paymentCategoryHidden: !!rule && hidden.has(rule.payment),
      };
    };
    /** Cents as the server's refusals write them (CentsText): "-$1,234.50". */
    const centsText = (c: number) => {
      const abs = Math.abs(c);
      return `${c < 0 ? '-' : ''}$${String(Math.floor(abs / 100)).replace(/\B(?=(\d{3})+(?!\d))/g, ',')}.${String(abs % 100).padStart(2, '0')}`;
    };
    /** Like the server's TransactionShape.CheckCategory: a category must exist, be a leaf, and never be a payment category on card spending. */
    const checkCategory = (categoryId: string, accountId: string) => {
      const found = findCat(categoryId);
      if (!found) throw new ApiError(400, `There is no category with id ${categoryId}.`);
      if (found.c.items?.length) throw new ApiError(400, `${found.c.name} holds line items. Choose one of its line items instead.`);
      if (groupOf(accountId) === 'credit' && found.c.leaf && found.c.leaf.kind !== 'normal') {
        throw new ApiError(400, `${found.c.name} is a payment category. Spending on a card must use a normal category.`);
      }
    };
    /**
     * Like the server's TransactionShape.Check after the splits, in its order and words: income takes no category, the
     * category itself (checkCategory), then, after the transfer rule (refuseCategoryWithoutEffect), only a cash account
     * receives income. A loan payment takes only the loan's payment category (refuseOtherLoanPaymentCategory), after the
     * transfer rule as on the server. `to` is the transfer's other account, or null.
     */
    const checkCategoryAndIncome = (accountId: string, to: { id: string; group: string } | null, categoryId: string | null | undefined, isIncome: boolean | undefined, stored?: SeedTransaction) => {
      if (categoryId) {
        if (isIncome) throw new ApiError(400, 'Income goes to Unallocated, so it takes no category.');
        checkCategory(categoryId, accountId);
      }
      refuseCategoryWithoutEffect(accountId, to, categoryId, isIncome);
      refuseOtherLoanPaymentCategory(accountId, to?.id, categoryId, isIncome, stored);
      if (!to && isIncome && groupOf(accountId) !== 'cash') throw new ApiError(400, 'Only a cash account receives income.');
    };
    /** Like the server's TransactionShape.CheckSplits: the same checks in the same order, with its status and words. */
    const checkSplits = (d: {
      accountId: string; transferAccountId: string | null; amountCents: number; categoryId: string | null; isIncome: boolean;
      splits: { categoryId: string | null; amountCents: number | null; memo?: string | null }[];
    }) => {
      if (!d.splits.length) return;
      if (d.transferAccountId) throw new ApiError(400, 'A transfer cannot be split.');
      if (d.categoryId) throw new ApiError(400, 'A split takes its categories from its lines, so leave categoryId empty.');
      if (d.isIncome) throw new ApiError(400, 'Income cannot be split.');
      let total = 0;
      for (const line of d.splits) {
        if (!line.categoryId) throw new ApiError(400, 'Every split line needs a categoryId.');
        checkCategory(line.categoryId, d.accountId);
        if ((line.memo?.trim().length ?? 0) > 1000) throw new ApiError(400, 'A split line\'s memo is too long: it can be at most 1000 characters.');
        if (line.amountCents === null || line.amountCents === undefined) throw new ApiError(400, 'Every split line needs an amountCents.');
        total += line.amountCents;
      }
      if (total !== d.amountCents) throw new ApiError(400, `The split lines add up to ${centsText(total)} but the transaction is ${centsText(d.amountCents)}.`);
    };
    // As the server counts them (SPEC 4.12): a payee's rows and split lines by category, income as null, hidden categories
    // and starting balances left out; most used first, then the most recently used, then by id.
    // In the order of the payee's choice (PayeeDirectory.UsedCategoriesAsync): most used, by count, then latest date, then id;
    // last used, by its latest row (its date, then the row made last, which is later in `txns`), then id. `latest`: a row a write
    // is giving the payee (the edit that made a rule), counted as its most recent use (PayeeCategory.WithPending).
    const usedCategories = (p: FixturePayee, latest?: SeedTransaction): UsedCategory[] => {
      const seen = new Map<string | null, { count: number; last: string; made: number }>();
      for (const [i, t] of txns.entries()) {
        if (t.payeeId !== p.id || t.isStartingBalance) continue;
        // A category the AI assistant gave teaches nothing until a person has checked it (SPEC 4.42, "Learning").
        if (markShown(t)?.gaveCategory) continue;
        const uses = t.splits.length ? t.splits.map((s) => s.categoryId) : t.categoryId ? [t.categoryId] : t.isIncome ? [null] : [];
        const made = t === latest ? Number.MAX_SAFE_INTEGER : i;
        for (const c of uses) {
          if (c !== null && hidden.has(c)) continue;
          const u = seen.get(c) ?? { count: 0, last: '', made: -1 };
          const date = t === latest ? '\uffff' : t.date;
          const later = date > u.last || (date === u.last && made > u.made);
          seen.set(c, { count: u.count + 1, last: later ? date : u.last, made: later ? made : u.made });
        }
      }
      const byId = (a: string | null, b: string | null) => (a ?? '').localeCompare(b ?? '');
      return [...seen].sort(([a, x], [b, y]) => (p.categoryChoice === 'lastUsed'
        ? y.last.localeCompare(x.last) || y.made - x.made || byId(a, b)
        : y.count - x.count || y.last.localeCompare(x.last) || byId(a, b)))
        .map(([categoryId, u]) => ({ categoryId, count: u.count }));
    };
    const payeeView = (p: FixturePayee): Payee => ({ id: p.id, name: p.name, categoryChoice: p.categoryChoice, usedCategories: usedCategories(p) });
    /**
     * As PayeeCategory.For (SPEC 4.12, "The payee's category"): the first of the payee's Suggested answers (its used categories,
     * in the order of its choice) that the account takes: a shown leaf usable there (a card takes a normal one
     * only), or income on a cash account; a plain row on a loan takes neither. Null for nothing.
     */
    const payeeCategoryOf = (p: FixturePayee | undefined, accountId: string, latest?: SeedTransaction): { categoryId: string | null; isIncome: boolean } | null => {
      const group = accounts.find((a) => a.id === accountId)?.group;
      if (!p || plainRowTakesNoCategory(group)) return null;
      const answers: (string | null)[] = usedCategories(p, latest).map((u) => u.categoryId);
      for (const id of answers) {
        if (id === null) { if (group === 'cash') return { categoryId: null, isIncome: true }; continue; }
        const leaf = leafById(id);
        if (leaf && !hidden.has(id) && (group !== 'credit' || leaf.kind === 'normal')) return { categoryId: id, isIncome: false };
      }
      return null;
    };
    /**
     * As PayeeCategory.GiveToMovedAsync: a row a payee rule just moved that has no budget effect of its own (no category, not
     * income, no split lines, not a transfer or starting balance) takes its new payee's category; one that has one keeps it.
     */
    const giveMovedPayeeCategory = (t: SeedTransaction, edited?: SeedTransaction) => {
      if (t.categoryId || t.isIncome || t.splits.length || t.transferAccountId || t.isStartingBalance) return;
      const pick = payeeCategoryOf(payees.find((x) => x.id === t.payeeId), t.accountId, edited);
      if (pick) { t.categoryId = pick.categoryId; t.isIncome = pick.isIncome; }
    };
    /** As the server's one rule for delete: no row names the payee (the fixtures keep a split's payee on its parent), no rule points to it, and it is no payment. */
    const payeeUnused = (p: FixturePayee) => !p.paymentAccountId && !txns.some((t) => t.payeeId === p.id) && !payeeRules.some((r) => r.payeeId === p.id);
    const payeeDetail = (p: FixturePayee): PayeeDetail => ({
      id: p.id, name: p.name, categoryChoice: p.categoryChoice,
      transactionCount: txns.filter((t) => t.payeeId === p.id).length,
      unused: payeeUnused(p),
      paymentAccountId: p.paymentAccountId ?? null,
      otherNames: p.names.filter((n) => normName(n.name) !== normName(p.name)).sort((a, b) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base' })).map((n) => ({ ...n })),
      // By kind (equals first), then text with case ignored, as PayeeService.Detail orders them.
      rules: payeeRules.filter((r) => r.payeeId === p.id)
        .sort((a, b) => (a.kind === b.kind ? 0 : a.kind === 'equals' ? -1 : 1) || a.text.toUpperCase().localeCompare(b.text.toUpperCase()) || a.id.localeCompare(b.id))
        .map((r) => ({ id: r.id, kind: r.kind, text: r.text })),
    });
    const findPayee = (id: string) => {
      const p = payees.find((x) => x.id === id);
      if (!p) throw new ApiError(404, `There is no payee with id ${id}.`);
      return p;
    };
    /** Rows point at a payee by id; the fixtures also keep its name on each row, so they are kept in step here. */
    const showPayeeOnRows = (p: FixturePayee) => { for (const t of txns) if (t.payeeId === p.id) t.payeeName = p.name; };
    /** The merge's work (PayeeService.MergeIntoAsync): every row and name of `first` moves to `into`, and `first` goes. */
    const mergeInto = (first: FixturePayee, into: FixturePayee) => {
      for (const t of txns) if (t.payeeId === first.id) t.payeeId = into.id;
      into.names.push(...first.names);
      // Its rules point to the payee merged into (SPEC 4.12, "Payee rules").
      for (const r of payeeRules) if (r.payeeId === first.id) r.payeeId = into.id;
      // The payee merged into is named by a person (SPEC 4.12).
      into.provisional = false;
      into.paymentAccountId ??= first.paymentAccountId;
      payees = payees.filter((x) => x !== first);
    };
    const renamePayee = (p: FixturePayee, name: string | undefined) => {
      if (!name || !name.trim()) throw new ApiError(400, 'name cannot be empty.');
      if (name.trim().length > 200) throw new ApiError(400, 'name is too long: it can be at most 200 characters.');
      const shown = name.split(' ').filter(Boolean).join(' ');
      if (shown === p.name) return;
      // As PayeeService.RenameAsync: a provisional payee holding the name is merged into this one first (SPEC 4.12).
      const holder = payeeFor(shown);
      if (holder && holder !== p) {
        if (!holder.provisional) throw new ApiError(409, `Another payee already answers to ${shown}. Merge this payee into it instead.`);
        mergeInto(holder, p);
      }
      const row = p.names.find((n) => normName(n.name) === normName(shown));
      if (row) row.name = shown;
      else p.names.push({ id: newId('pn'), name: shown });
      p.name = shown;
      showPayeeOnRows(p);
    };

    // ---------- budget figures (canned, scaled the way the mock-up scales them) ----------
    const billOf = (l: SeedLeaf) => scheduled.find((s) => s.kind === 'bill' && s.categoryId === l.id);
    const needOf = (l: SeedLeaf): Need => {
      const bill = billOf(l);
      if (bill) return { kind: 'bill', amountCents: bill.amountCents, mode: bill.mode ?? 'topUp', scheduledItemId: bill.id };
      if (!l.need || l.need.kind === 'bill') return null;
      const amountCents = l.need.kind === 'weekly' ? l.need.perWeek : l.need.kind === 'fortnightly' ? l.need.perFortnight : l.need.perMonth;
      return { kind: l.need.kind, amountCents, mode: l.need.mode ?? 'topUp', scheduledItemId: null };
    };
    /** A one-off's months from its save-from month (or its date's, if earlier) to its date's month, or null for any other need. */
    const oneOffCycle = (bill: ScheduledItem): { from: string; to: string; months: number } | null => {
      if (bill.schedule.pattern !== 'once' || !bill.schedule.anchor) return null;
      const to = bill.schedule.anchor.slice(0, 7), saved = (bill as FixtureBill).saveFrom ?? to, from = saved < to ? saved : to;
      const index = (m: string) => Number(m.slice(0, 4)) * 12 + Number(m.slice(5, 7));
      return { from, to, months: index(to) - index(from) + 1 };
    };
    /**
     * The yearly figure the Plan divides. A one-off has a Plan by month (as BillNeed.PlanFigure(scale, month)): inside its cycle
     * ceiling(amount / months) a month, so twelve of those a year; outside it, or with no month, nothing.
     */
    const annual = (l: SeedLeaf, month?: string): number => {
      const bill = billOf(l);
      const cycle = bill ? oneOffCycle(bill) : null;
      if (bill && cycle) return month && month >= cycle.from && month <= cycle.to ? Math.ceil(bill.amountCents / cycle.months) * 12 : 0;
      if (bill) { const [n, d] = occurrencesPerYear(bill); return roundDiv(bill.amountCents * n, d); }
      if (!l.need) return 0;
      if (l.need.kind === 'weekly') return l.need.perWeek * 52;
      if (l.need.kind === 'fortnightly') return l.need.perFortnight * 26;
      if (l.need.kind === 'monthly') return l.need.perMonth * 12;
      return 0;
    };
    // ---------- the monthly buffer (SPEC 2.2, 4.9) ----------
    // Simplified: every other category's need, spending and December figures are canned, and the invented server keeps
    // allocations for December only, except the flagged buffer's, which it keeps for December and every later month so a
    // long month can be released. A later month's allocated and Available are its own: what is allocated in it (the
    // buffer's kept allocations, or any other leaf's `laterAllocations`) and the carry into it plus that, since nothing is
    // spent after December. The carry is the month before's Available, floored at zero for an ordinary category (cash
    // overspending never carries, as on the server). A top up weekly, fortnightly or monthly need reads that carry in a
    // later month: its target is the month figure less the carry, and Needed that floored at zero; set aside needs and needs
    // by a date keep December's canned Needed in later months (the fixtures model no later cycles). The buffer's figures
    // are worked from real weekday counts, as the server's are.
    const buffers = new Set<string>(seed.bufferIds ?? []);
    /**
     * As BudgetCopy (SPEC 4.43): this budget as a new one would start from it. Categories bring the weekday, every group holding an
     * ordinary category (a payment group's system kind left behind) and every ordinary category with its need, hidden state,
     * priority and buffer flag, but no money; a need by a date whose category stays behind, the buffer's own, or a one-off whose
     * date has passed is left out and counted; a one-off saves from today's month at the earliest. Pays come too. Payees bring
     * every payee that is not provisional with its other names and choice, and the rules naming them.
     */
    copyOf.set(budgetId, (keepCategories, keepPayees) => {
      const fresh = emptySeed();
      let leftOut = 0;
      const ids = new Map<string, string>();
      const idFor = (old: string) => { const known = ids.get(old); if (known) return known; const made = newId('c'); ids.set(old, made); return made; };
      const isOrdinary = (l: SeedLeaf) => l.kind === 'normal';
      const zeroed = (l: SeedLeaf): SeedLeaf => ({ ...structuredClone(l), id: idFor(l.id), allocated: 0, spent: 0, available: 0, cover: 0 });
      const groupsOut: SeedGroup[] = [];
      const scheduledOut: SeedScheduledItem[] = [];
      if (keepCategories) {
        for (const g of groups) {
          const categories: SeedCategory[] = g.categories.flatMap((c): SeedCategory[] => {
            if (c.leaf) return isOrdinary(c.leaf) ? [{ id: idFor(c.id), name: c.name, leaf: zeroed(c.leaf) }] : [];
            return [{ id: idFor(c.id), name: c.name, items: (c.items ?? []).filter(isOrdinary).map(zeroed) }];
          });
          if (g.systemKind && categories.length === 0) continue;
          groupsOut.push({ id: newId('g'), name: g.name, categories });
        }
        const copiedLeaves = new Map(groupsOut.flatMap((g) => g.categories.flatMap((c) => c.items ?? (c.leaf ? [c.leaf] : []))).map((l) => [l.id, l]));
        for (const id of buffers) {
          const to = ids.get(id);
          const l = to ? copiedLeaves.get(to) : undefined;
          if (l?.need) { l.need = null; leftOut++; }
        }
        const thisMonth = FIXTURE_TODAY.slice(0, 7);
        for (const s of scheduled) {
          // The budget id goes with the old budget: makeBudget stamps the new one's on every item.
          const item: Omit<FixtureBill, 'budgetId'> = { ...structuredClone(s) as FixtureBill };
          if (item.kind === 'pay') { scheduledOut.push({ ...item, id: newId('si') }); continue; }
          const to = item.categoryId ? ids.get(item.categoryId) : undefined;
          const leaf = to ? copiedLeaves.get(to) : undefined;
          const passed = item.schedule.pattern === 'once' && (item.schedule.anchor ?? '') < FIXTURE_TODAY;
          // A loan's repayment comes with the loan when it is added: left behind, not counted.
          if (!leaf && item.categoryId && leafById(item.categoryId)?.kind === 'loanPayment') continue;
          if (!leaf || !leaf.need || buffers.has(item.categoryId ?? '') || passed) {
            if (leaf) leaf.need = null;
            leftOut++;
            continue;
          }
          if (item.schedule.pattern === 'once' && (item.saveFrom ?? '') < thisMonth) item.saveFrom = thisMonth;
          scheduledOut.push({ ...item, id: newId('si'), categoryId: to ?? null });
        }
        fresh.weekCountWeekday = weekday();
        fresh.groups = groupsOut;
        fresh.scheduled = scheduledOut;
        fresh.hiddenIds = [...hidden].filter((id) => ids.has(id)).map(idFor);
        fresh.bufferIds = [...buffers].filter((id) => ids.has(id)).map(idFor);
        fresh.priorities = [...priorities].filter(([id]) => ids.has(id)).map(([id, p]) => [idFor(id), p]);
      }
      const payeesOut = keepPayees ? listedPayees() : [];
      if (keepPayees) {
        fresh.payees = payeesOut.map((p) => ({
          name: p.name, categoryChoice: p.categoryChoice, otherNames: p.names.filter((n) => normName(n.name) !== normName(p.name)).map((n) => n.name),
        }));
        const nameOf = new Map(payeesOut.map((p) => [p.id, p.name]));
        fresh.payeeRules = payeeRules.flatMap((r) => {
          const payee = nameOf.get(r.payeeId);
          return payee ? [{ kind: r.kind, text: r.text, payee }] : [];
        });
      }
      const categoryCount = groupsOut.reduce((n, g) => n + g.categories.reduce((m, c) => m + 1 + (c.items?.length ?? 0), 0), 0);
      const needs = [...groupsOut.flatMap((g) => g.categories.flatMap((c) => c.items ?? (c.leaf ? [c.leaf] : [])))].filter((l) => l.need).length;
      return {
        seed: fresh,
        copied: {
          groups: groupsOut.length, categories: categoryCount, needs, pays: scheduledOut.filter((s) => s.kind === 'pay').length,
          payees: fresh.payees?.length ?? 0, rules: fresh.payeeRules?.length ?? 0, leftOut,
        },
      };
    });
    const laterBufferAlloc = new Map<string, Map<string, number>>();
    /** FixtureOptions.laterAllocations: a leaf's allocations in later months, by month (never the buffer's, kept above). */
    const laterAlloc = new Map<string, Map<string, number>>();
    for (const a of options.laterAllocations ?? []) {
      if (a.budgetId !== budgetId) continue;
      const byMonth = laterAlloc.get(a.categoryId) ?? new Map<string, number>();
      byMonth.set(a.month, a.cents);
      laterAlloc.set(a.categoryId, byMonth);
    }
    const weeksIn = (month: string) => {
      const first = parseIso(month + '-01');
      return countWeekday(first, new Date(first.getFullYear(), first.getMonth() + 1, 1), weekday());
    };
    const parentOf = (id: string) => groups.flatMap((g) => g.categories).find((c) => c.items?.some((i) => i.id === id));
    const shown = (id: string) => !hidden.has(id) && !hidden.has(parentOf(id)?.id ?? '');
    /** As MonthlyBufferRule.Why: why a category cannot be the buffer, or null. */
    const whyNotBuffer = (id: string): BufferNotInEffect | null => {
      const f = findCat(id);
      if (!f) return null;
      if (!shown(id)) return 'hidden';
      if (!f.c.leaf) return 'hasItems';
      if (f.c.leaf.kind !== 'normal') return 'notNormal';
      return needOf(f.c.leaf) ? 'hasNeed' : null;
    };
    /** As MonthlyBufferRule.Judge: the flagged category (the first in budget order when several are) and why not in effect. */
    const bufferState = (): { id: string; notInEffect: BufferNotInEffect | null } | null => {
      const flagged = groups.flatMap((g) => g.categories.flatMap((c) => [c.id, ...(c.items ?? []).map((i) => i.id)])).filter((id) => buffers.has(id));
      const first = flagged[0];
      if (first === undefined) return null;
      return { id: first, notInEffect: flagged.length > 1 ? 'several' : whyNotBuffer(first) };
    };
    const bufferInEffect = () => { const s = bufferState(); return s && !s.notInEffect ? s.id : null; };
    /** Each weekly and fortnightly need of a shown leaf other than the buffer: its Plan, its month figure and the difference. */
    const bufferParts = (month: string, bufferId: string) => {
      const w = weeksIn(month);
      return allLeaves().filter((l) => l.id !== bufferId && !isGoal(l.id) && shown(l.id) && !billOf(l) && (l.need?.kind === 'weekly' || l.need?.kind === 'fortnightly'))
        .map((l) => {
          const planCents = roundDiv(annual(l), 12);
          const baseCents = l.need?.kind === 'weekly' ? l.need.perWeek * w : l.need?.kind === 'fortnightly' ? fortnightMonthFigure(l.need.perFortnight, w) : 0;
          return { categoryId: l.id, planCents, baseCents, differenceCents: planCents - baseCents };
        });
    };
    const bufferFor = (month: string, bufferId: string) => bufferParts(month, bufferId).reduce((t, p) => t + p.differenceCents, 0);
    /** Whether the invented server keeps this leaf's allocation in this month. */
    const keeps = (l: SeedLeaf, month: string) => month === FIXTURE_MONTH || (buffers.has(l.id) && month > FIXTURE_MONTH);
    /** A leaf's allocations after December, by month: the buffer's kept ones, or any other leaf's `laterAllocations`. */
    const laterOfLeaf = (l: SeedLeaf): [string, number][] => (buffers.has(l.id)
      ? [...laterBufferAlloc].map(([m, byId]): [string, number] => [m, byId.get(l.id) ?? 0])
      : [...(laterAlloc.get(l.id) ?? [])]);
    const allocIn = (l: SeedLeaf, month: string) =>
      month > FIXTURE_MONTH ? laterOfLeaf(l).find(([m]) => m === month)?.[1] ?? 0 : l.allocated;
    const nextMonthOf = (m: string) => { const d = parseIso(m + '-01'); return toIso(new Date(d.getFullYear(), d.getMonth() + 1, 1)).slice(0, 7); };
    const previousMonthOf = (m: string) => { const d = parseIso(m + '-01'); return toIso(new Date(d.getFullYear(), d.getMonth() - 1, 1)).slice(0, 7); };
    /** What an Available carries into the next month: cash overspending on an ordinary category never carries (SPEC 2.1). */
    const carried = (l: SeedLeaf, available: number) => (l.kind === 'normal' ? Math.max(0, available) : available);
    /**
     * A month's own Available: December's, then for each later month the carry into it plus what is allocated in it (nothing
     * is spent after December). Between two allocations only the floor applies, and it applies once.
     */
    const availableIn = (l: SeedLeaf, month: string) => {
      if (!(month > FIXTURE_MONTH)) return l.available;
      const later = laterOfLeaf(l).filter(([m]) => m <= month).sort(([x], [y]) => x.localeCompare(y));
      let a = l.available;
      for (const [, cents] of later) a = carried(l, a) + cents;
      return later.some(([m]) => m === month) ? a : carried(l, a);
    };
    /** The carry into a later month: the month before's Available, carried. */
    const carryInto = (l: SeedLeaf, month: string) => carried(l, availableIn(l, previousMonthOf(month)));
    /** Sets an allocation the invented server keeps; Unallocated moves the other way, as for any allocation. */
    const writeAlloc = (l: SeedLeaf, month: string, to: number) => {
      if (!keeps(l, month)) return;
      const delta = to - allocIn(l, month);
      if (month === FIXTURE_MONTH) { l.allocated = to; l.available += delta; }
      else {
        const byId = laterBufferAlloc.get(month) ?? new Map<string, number>();
        byId.set(l.id, to);
        laterBufferAlloc.set(month, byId);
      }
      unallocated -= delta;
    };
    /** The buffer's Needed: max(0, BufferFor), never reduced by money carried in. */
    const bufferNeeded = (l: SeedLeaf, month: string) => Math.max(0, bufferFor(month, l.id));
    /**
     * As the server's spare money (SPEC 2.2, "Spare"): only a shown leaf of the ordinary kind is a source. The lowest
     * Available from the month through the last later month the invented server keeps, never below zero; with a need (the
     * buffer's included, whose target is BufferFor), no more than the allocation is above the need's allocation target.
     * The server also caps it so no later month with data becomes more underfunded (owner, 3 December 2026): here only a top
     * up weekly, fortnightly or monthly need reads a later month's carry (`laterCapOf`); the buffer's BufferFor, set aside
     * needs and needs by a date keep figures that read no carry, so the cap never binds them.
     */
    /**
     * Spare's start: the lowest Available from the month through the last later month with data, each month's own
     * (`availableIn`), never below zero. Between two months with data nothing changes Available, so those months are enough.
     */
    const forwardOf = (l: SeedLeaf, month: string): number => {
      const later = laterOfLeaf(l).map(([m]) => m).filter((m) => m > month);
      return Math.max(0, Math.min(availableIn(l, month), ...later.map((m) => availableIn(l, m))));
    };
    /** As the server's `laterAllocatedCents` (`BudgetComputation.LaterAllocated`): every allocation after the month, added up. */
    const laterOf = (l: SeedLeaf, month: string): number => {
      let t = 0;
      for (const [m, cents] of laterAlloc.get(l.id) ?? []) if (m > month) t += cents;
      if (buffers.has(l.id)) for (const [m, byId] of laterBufferAlloc) if (m > month) t += byId.get(l.id) ?? 0;
      return t;
    };
    /** As the server's `hasLaterAllocations`: any allocation after the month, judged per row (a sum of zero still counts). */
    const hasLaterOf = (l: SeedLeaf, month: string): boolean =>
      [...(laterAlloc.get(l.id) ?? [])].some(([m, cents]) => m > month && cents !== 0)
      || (buffers.has(l.id) && [...laterBufferAlloc].some(([m, byId]) => m > month && (byId.get(l.id) ?? 0) !== 0));
    /** The last month with data in the invented server: December, or the latest month any leaf has a later allocation in. */
    const lastDataMonth = () => [...[...laterAlloc.values()].flatMap((b) => [...b.keys()]), ...laterBufferAlloc.keys()]
      .reduce((last, m) => (m > last ? m : last), FIXTURE_MONTH);
    /**
     * As the server's `Spare.LargestTakeLeavingLaterMonths`: the largest take that raises no later month's Underfunded, through
     * the last month with data. Only a top up weekly, fortnightly or monthly need reads the carry in a later month here. A
     * take t lowers the carry into a later month j by min(t, P), P the lowest Available (floored) from the viewed month to the
     * month before j, which raises j's target by as much; j's Underfunded rises once that is more than j's slack (allocated
     * less target), so j allows its slack when P is above it, and any take otherwise.
     */
    const laterCapOf = (l: SeedLeaf, month: string): number => {
      if (!laterTopUp(l)) return Infinity;
      let limit = Infinity, lowest = Math.max(0, availableIn(l, month));
      const end = lastDataMonth();
      for (let j = nextMonthOf(month < FIXTURE_MONTH ? FIXTURE_MONTH : month); j <= end; j = nextMonthOf(j)) {
        const slack = allocIn(l, j) - targetOf(l, j);
        if (lowest > Math.max(0, slack)) limit = Math.min(limit, Math.max(0, slack));
        lowest = Math.min(lowest, Math.max(0, availableIn(l, j)));
      }
      return limit;
    };
    const spareOf = (l: SeedLeaf, month: string): number => {
      if (!shown(l.id) || l.kind !== 'normal') return 0;
      const forward = forwardOf(l, month);
      const isBuffer = bufferInEffect() === l.id;
      if (!isBuffer && !needOf(l)) return forward;
      const target = isBuffer ? bufferFor(month, l.id) : targetOf(l, month);
      return Math.min(forward, Math.max(0, allocIn(l, month) - target), laterCapOf(l, month));
    };

    // ---------- funding a period (SPEC 2.3), the simple way ----------
    // Simplified: only the viewed month is funded. The fixtures' today (Thursday 10 December) never reaches a second month.
    const periodThrough = (month: string, scale: Scale): Date => {
      const first = parseIso(month + '-01'), last = new Date(first.getFullYear(), first.getMonth() + 1, 0);
      if (scale === 'month' || scale === 'year') return last;
      const end = addDays(startOfWeek(month === FIXTURE_MONTH ? parseIso(FIXTURE_TODAY) : first), scale === 'week' ? 6 : 13);
      return end < last ? end : last;
    };
    /** A month figure split into one share per nominated weekday (odd cents to the earliest), summed through a date. */
    const sharesThrough = (total: number, month: string, through: Date): number => {
      const first = parseIso(month + '-01'), after = new Date(first.getFullYear(), first.getMonth() + 1, 1);
      const days: Date[] = [];
      for (let d = first; d < after; d = addDays(d, 1)) if (countWeekday(d, addDays(d, 1), weekday()) === 1) days.push(d);
      if (!days.length || total <= 0) return 0;
      const each = Math.floor(total / days.length), extra = total % days.length;
      return days.reduce((t, d, k) => (d <= through ? t + each + (k < extra ? 1 : 0) : t), 0);
    };
    /** A top up weekly, fortnightly or monthly need of an ordinary leaf: the needs that read a later month's own carry. */
    const laterTopUp = (l: SeedLeaf): boolean => {
      const need = needOf(l);
      return l.kind === 'normal' && !!need && need.mode === 'topUp' && (need.kind === 'weekly' || need.kind === 'fortnightly' || need.kind === 'monthly');
    };
    /** Such a need's month figure in a later month, from that month's weekday count. */
    const laterFigureOf = (l: SeedLeaf, month: string): number => {
      const need = l.need;
      if (need?.kind === 'weekly') return need.perWeek * weeksIn(month);
      if (need?.kind === 'fortnightly') return fortnightMonthFigure(need.perFortnight, weeksIn(month));
      return need?.kind === 'monthly' ? need.perMonth : 0;
    };
    /** A month's Needed: in a later month a top up need's figure less the carry, floored; otherwise the canned one. */
    const monthNeedOf = (l: SeedLeaf, month: string): number =>
      (month > FIXTURE_MONTH && laterTopUp(l) ? Math.max(0, targetOf(l, month)) : l.monthNeed);
    /**
     * As the server's allocation target (SPEC 2.2, "Underfunded"): Needed less the surplus, the money carried in beyond what
     * a top up need asks, so below zero when more was carried in than the month needs. Simplified: the carry is what the
     * canned figures imply (Available + spent - allocated), the canned month Needed stands for a weekly, fortnightly or
     * monthly need's month figure, and a need by a date's cycle is its month alone (one date, Counted = the carry). In a later
     * month a top up weekly, fortnightly or monthly need's target is its own month figure less its own carry.
     */
    const targetOf = (l: SeedLeaf, month: string = FIXTURE_MONTH): number => {
      if (month > FIXTURE_MONTH && laterTopUp(l)) return laterFigureOf(l, month) - carryInto(l, month);
      const need = needOf(l);
      if (!need || need.mode !== 'topUp') return l.monthNeed;
      const carry = Math.max(0, l.available + l.spent - l.allocated);
      const figure = need.kind === 'bill' ? need.amountCents : l.monthNeed;
      return carry > figure ? figure - carry : l.monthNeed;
    };
    /**
     * As the server's PeriodFunding.PlanMonthForFunding (the read's `planFundCents`): the Plan month figure for funding, what
     * Fund to Plan funds to for a weekly, fortnightly or monthly need (a need by a date's Fund to Plan is its Fund to Needed,
     * so for it this is only its Plan). A weekly or fortnightly need's annual amount / 12 rounded up to the cent (owner,
     * 3 December 2026), any other need's Plan as shown, the buffer's 0 and 0 with no need.
     */
    const planFundOf = (l: SeedLeaf, month: string): number => {
      if (bufferInEffect() === l.id || !needOf(l)) return 0;
      const weekPaced = !billOf(l) && (l.need?.kind === 'weekly' || l.need?.kind === 'fortnightly');
      return weekPaced ? Math.ceil(annual(l, month) / 12) : roundDiv(annual(l, month), 12);
    };
    /** What funding the period would add to the viewed month, to Needed or to Plan. */
    const periodAdd = (l: SeedLeaf, month: string, scale: Scale, to: 'needed' | 'plan'): number => periodAddThrough(l, month, periodThrough(month, scale), to);
    /** What funding the viewed month through a date adds, to Needed or to Plan (the rule of SPEC 2.3, the viewed month only). */
    const periodAddThrough = (l: SeedLeaf, month: string, through: Date, to: 'needed' | 'plan'): number => {
      const first = parseIso(month + '-01');
      const bill = billOf(l);
      let target: number;
      if (bufferInEffect() === l.id) target = to === 'plan' ? 0 : sharesThrough(bufferNeeded(l, month), month, through);
      // A surplus carried in: funded to the target as a whole, so it adds only what was taken out beyond the surplus. A
      // need by a date's Plan is its Needed; any other Plan has its own rule below.
      else if ((to === 'needed' || bill) && needOf(l) && targetOf(l, month) < 0) target = targetOf(l, month);
      else if (bill) {
        // A need by a date: its even share, or every date in the period in full, never more than Needed. To Plan is to Needed.
        const due = bill.amountCents * occurrences(bill).filter((d) => d >= first && d <= through).length;
        target = Math.min(l.monthNeed, Math.max(sharesThrough(l.monthNeed, month, through), due));
      } else if (!needOf(l)) target = 0;
      else if (to === 'plan') {
        // Like the server's PlanThrough (SPEC 2.3): Plan less the money held beyond the whole month's Need (the surplus, the
        // carry above the month figure, so never below zero); with no surplus, the Plan's shares as before; below zero, the
        // aim as a whole; otherwise the shares, never above the aim. The Plan it funds is planFundOf's.
        const plan = planFundOf(l, month), surplus = Math.max(0, -targetOf(l, month)), shares = sharesThrough(plan, month, through);
        const aim = plan - surplus;
        target = surplus === 0 ? shares : aim < 0 ? aim : Math.min(shares, aim);
      } else target = sharesThrough(monthNeedOf(l, month), month, through);
      return Math.max(0, target - allocIn(l, month));
    };
    const partsOf = (month: string, add: number) => (add > 0 ? [{ month, addCents: add }] : []);

    // The budget table is the month only (owner, 3 December 2026): every Now figure the read gives is the month's, whatever
    // scale is asked for. Plan figures follow the scale (planDivisor), for the Runway's week columns in Plan. Only
    // fund-period still takes another scale for what it adds, as the server does.
    /** As the server's BudgetSnapshot.IsSnoozed: never the buffer in effect. */
    const isSnoozed = (l: SeedLeaf, month: string) => snoozes.has(`${month}|${l.id}`) && bufferInEffect() !== l.id;
    const leafFigures = (l: SeedLeaf, month = FIXTURE_MONTH, planDivisor = 12): Figures => {
      const isBuffer = bufferInEffect() === l.id;
      const allocated = allocIn(l, month), available = availableIn(l, month);
      const monthNeed = isBuffer ? bufferNeeded(l, month) : monthNeedOf(l, month);
      // The buffer's allocation target is BufferFor, signed: below zero in a long month, which is never underfunded. Any
      // other need is judged on what it holds for the month, so its target is Needed less the surplus carried in.
      // A leaf with no need is never underfunded, whatever is allocated (the server reads it only from a need's target).
      const short = isBuffer ? (bufferFor(month, l.id) <= 0 ? 0 : Math.max(0, monthNeed - allocated))
        : needOf(l) && !isGoal(l.id) ? Math.max(0, targetOf(l, month) - allocated) : 0;
      const [underfunded, snoozedCents] = isSnoozed(l, month) ? [0, short] : [short, 0];
      return {
        neededCents: monthNeed,
        monthNeededCents: monthNeed,
        planCents: isBuffer ? 0 : roundDiv(annual(l, month), planDivisor),
        allocatedCents: allocated,
        activityCents: -l.spent,
        availableCents: available,
        underfundedCents: underfunded,
        snoozedCents,
        cashOverspentCents: Math.max(0, -available),
        creditOverspentCents: 0,
        fundedWeeks: needOf(l) && !isGoal(l.id) ? l.cover : null,
        status: available < 0 ? 'overspent' : underfunded > 0 ? 'short' : 'covered',
      };
    };
    /** The read's `buffer` (SPEC 4.9): every figure the screen shows, worked out here as the server does. */
    const bufferView = (month: string): BudgetBuffer | null => {
      const state = bufferState();
      if (!state) return null;
      const l = leafById(state.id);
      if (state.notInEffect || !l) {
        return { categoryId: state.id, inEffect: false, notInEffect: state.notInEffect, monthCents: null, parts: [], releaseCents: null, releaseSetToCents: null, holdsCents: null, outlook: [], lowestCents: null, lowestMonth: null };
      }
      const monthCents = bufferFor(month, l.id), allocated = allocIn(l, month), holds = availableIn(l, month);
      // Capped at the lowest Available from this month through the last later month the invented server keeps (SPEC 2.2).
      const kept = [...laterBufferAlloc.keys()].filter((m) => m > month);
      const lowestAhead = Math.min(holds, ...kept.map((m) => availableIn(l, m)));
      const releaseCents = monthCents < 0 ? Math.min(Math.max(0, allocated - monthCents), Math.max(0, lowestAhead)) : 0;
      const outlook: BudgetBuffer['outlook'] = [];
      let after = holds;
      const first = parseIso(month + '-01');
      for (let i = 0; i < 12; i++) {
        const m = toIso(new Date(first.getFullYear(), first.getMonth() + i, 1)).slice(0, 7);
        const figure = bufferFor(m, l.id);
        // This month: what is still to happen in it; later months in full.
        const change = i > 0 ? figure : figure < 0 ? -releaseCents : Math.max(0, bufferNeeded(l, m) - allocated);
        after += change;
        outlook.push({ month: m, changeCents: change, holdsAfterCents: after, isLong: figure < 0 });
      }
      const lowest = outlook.reduce((low, o) => (o.holdsAfterCents < low.holdsAfterCents ? o : low));
      return {
        categoryId: l.id, inEffect: true, notInEffect: null, monthCents, parts: bufferParts(month, l.id),
        releaseCents, releaseSetToCents: allocated - releaseCents, holdsCents: holds, outlook, lowestCents: lowest.holdsAfterCents, lowestMonth: lowest.month,
      };
    };
    type SumKey = 'neededCents' | 'monthNeededCents' | 'planCents' | 'allocatedCents' | 'activityCents' | 'availableCents' | 'underfundedCents' | 'snoozedCents' | 'cashOverspentCents' | 'creditOverspentCents';
    const sumFigures = (list: Figures[]): Figures => {
      const sum = (k: SumKey) => list.reduce((t, f) => t + f[k], 0);
      const weeks = list.map((f) => f.fundedWeeks).filter((w): w is number => w !== null);
      return {
        neededCents: sum('neededCents'), monthNeededCents: sum('monthNeededCents'), planCents: sum('planCents'), allocatedCents: sum('allocatedCents'),
        activityCents: sum('activityCents'), availableCents: sum('availableCents'), underfundedCents: sum('underfundedCents'), snoozedCents: sum('snoozedCents'),
        cashOverspentCents: sum('cashOverspentCents'), creditOverspentCents: sum('creditOverspentCents'),
        fundedWeeks: weeks.length ? Math.min(...weeks) : null,
        status: list.some((x) => x.status === 'overspent') ? 'overspent' : list.some((x) => x.status === 'short') ? 'short' : 'covered',
      };
    };
    // Invented history: last month a little under this month's need, averages either side of it.
    const fundingOf = (m: Figures, l: SeedLeaf, month: string): Funding => {
      const periodAddCents = periodAdd(l, month, 'month', 'needed'), planAddCents = periodAdd(l, month, 'month', 'plan');
      // As the server: a category has a need when it has a stored one or is the buffer in effect.
      const hasNeed = bufferInEffect() === l.id || needOf(l) !== null;
      // As the server: Put what's left here, all the default purse holds, on flexible savings alone (SPEC 4.46).
      const restCents = l.kind === 'normal' && isGoal(l.id) ? fundPurse(month) : null;
      return { ...monthFunding(m, hasNeed, l.kind !== 'normal'), restCents, restToCents: restCents === null ? null : m.allocatedCents + restCents, periodAddCents, periodParts: partsOf(month, periodAddCents), planAddCents, planParts: partsOf(month, planAddCents), spareCents: spareOf(l, month), planFundCents: planFundOf(l, month), laterAllocatedCents: laterOf(l, month), hasLaterAllocations: hasLaterOf(l, month) };
    };
    const monthFunding = (m: Figures, hasNeed: boolean, payment = false): Omit<Funding, 'periodAddCents' | 'periodParts' | 'planAddCents' | 'planParts' | 'spareCents' | 'planFundCents' | 'laterAllocatedCents' | 'hasLaterAllocations' | 'restCents' | 'restToCents'> => {
      // As BudgetMonthShaper.Funding: the take-back targets come with the read, so the client works nothing out.
      const overfundedCents = hasNeed ? Math.max(0, m.allocatedCents - m.monthNeededCents) : 0;
      const takeBackCents = Math.min(Math.max(0, m.availableCents), Math.max(0, m.allocatedCents));
      return {
      toNeededCents: m.allocatedCents + m.underfundedCents,
      overfundedCents,
      trimToCents: hasNeed ? m.allocatedCents - overfundedCents : null,
      takeBackCents,
      takeBackToCents: m.allocatedCents - takeBackCents,
      // A payment category's money leaves it by paying the card or loan, which is not spending: no Spent, nor its average.
      lastMonthAllocatedCents: m.monthNeededCents, lastMonthSpentCents: payment ? null : Math.max(0, -m.activityCents),
      averageAllocatedCents: roundDiv(m.monthNeededCents * 97, 100), averageSpentCents: payment ? null : roundDiv(Math.max(0, -m.activityCents) * 104, 100),
      averageMonths: 3,
      // Like the server: the larger of the underfunded figure and the overspend.
      toCoverShortfallCents: m.allocatedCents + Math.max(m.underfundedCents, Math.max(0, -m.availableCents)),
      };
    };
    /** What the invented server says counts towards a need by a date this cycle (SPEC 2.2): roughly the money on its line. */
    const assignedOf = (l: SeedLeaf): number => Math.max(0, l.available + l.spent);
    /**
     * A need by a date's fields for the viewed month (SPEC 4.9), invented the simple way from the seed's next due date:
     * the cycle is the `everyN` months up to it. Months outside that cycle have no cycle fields.
     */
    const billView = (l: SeedLeaf, bill: ScheduledItem, month: string): BudgetBill => {
      const none = { dueDate: null, dueCount: null, targetCents: null, assignedCents: null, monthsLeft: null };
      const base = { scheduledItemId: bill.id, amountCents: bill.amountCents, nextDue: bill.nextDue };
      if (!bill.nextDue) return { ...base, ...none };
      const index = (m: string) => Number(m.slice(0, 4)) * 12 + Number(m.slice(5, 7));
      // A one-off's cycle runs from its save-from month (or its date's month, if earlier) to its date's month.
      const saveFrom = oneOffCycle(bill);
      const every = saveFrom ? saveFrom.months : bill.schedule.pattern === 'monthlyOnDay' ? bill.schedule.everyN ?? 1 : 1;
      let due = bill.nextDue;
      // A monthly need due later in the year: the viewed month's own date.
      if (every === 1 && !saveFrom && due.slice(0, 7) !== month) due = `${month}-${due.slice(8, 10)}`;
      const left = index(due.slice(0, 7)) - index(month) + 1;
      if (left < 1 || left > every) return { ...base, ...none };
      return { ...base, dueDate: due, dueCount: 1, targetCents: bill.amountCents, assignedCents: assignedOf(l), monthsLeft: left };
    };
    const budgetLeaf = (l: SeedLeaf, month: string, planDivisor: number): BudgetCategory => {
      // As BudgetSnapshot.BillByCategory: a need by a date switched off is no need on the budget read.
      const held = billOf(l);
      const bill = held?.isActive ? held : undefined;
      const figures = leafFigures(l, month, planDivisor);
      // A buffer in effect has the read's own need word, never stored (SPEC 4.9).
      const stored = held && !bill ? null : needOf(l);
      // As BudgetMonthShaper.NeedDetails: a weekly, fortnightly or monthly need says its month figure before money left over.
      const weeks = weeksIn(month);
      const withFigure: Need = stored && (stored.kind === 'weekly' || stored.kind === 'fortnightly' || stored.kind === 'monthly')
        ? { ...stored, monthFigureCents: stored.kind === 'weekly' ? stored.amountCents * weeks : stored.kind === 'fortnightly' ? fortnightMonthFigure(stored.amountCents, weeks) : stored.amountCents }
        : stored;
      const need: Need = bufferInEffect() === l.id ? { kind: 'buffer', amountCents: figures.monthNeededCents, mode: null, scheduledItemId: null } : withFigure;
      return {
        id: l.id, name: l.name, kind: l.kind, isHidden: hidden.has(l.id), priority: priorityOf(l.id), need,
        bill: bill ? billView(l, bill, month) : null,
        figures, funding: fundingOf(leafFigures(l, month), l, month), items: [],
      };
    };
    const budgetCategory = (c: SeedCategory, month: string, planDivisor: number): BudgetCategory => {
      if (c.leaf) return budgetLeaf(c.leaf, month, planDivisor);
      const items = (c.items ?? []).map((l) => budgetLeaf(l, month, planDivisor));
      // As the server: a category's row adds up only its shown line items, a hidden one all of them (hidden with it).
      const counted = hidden.has(c.id) ? items : items.filter((i) => !i.isHidden);
      return { id: c.id, name: c.name, kind: 'normal', isHidden: hidden.has(c.id), priority: priorityOf(c.id), need: null, bill: null, figures: sumFigures(counted.map((i) => i.figures)), funding: null, items };
    };
    const planPay = (planDivisor: number) => scheduled.filter((s) => s.kind === 'pay' && s.isActive)
      .reduce((t, s) => { const [n, d] = occurrencesPerYear(s); return t + roundDiv(s.amountCents * n, d * planDivisor); }, 0);
    const PLAN_DIVISOR: Record<Scale, number> = { week: 52, fortnight: 26, month: 12, year: 1 };
    // Like the server's UnderfundedFunding (SPEC 4.6): the read's fund figures and the write share one plan. The purse is
    // the lowest Unallocated of every month from the viewed month to today's (owner, 3 December 2026), never below zero,
    // unlimited (null) for belowZero, or a category's spare money, the category then never a target.
    const monthUnallocated = (month: string) => (month >= FIXTURE_MONTH ? unallocated : 0);
    const fundPurse = (month: string) => {
      const [from, to] = month <= FIXTURE_MONTH ? [month, FIXTURE_MONTH] : [FIXTURE_MONTH, month];
      let lowest = monthUnallocated(month);
      for (let d = parseIso(from + '-01'); toIso(d).slice(0, 7) <= to; d = new Date(d.getFullYear(), d.getMonth() + 1, 1)) {
        lowest = Math.min(lowest, monthUnallocated(toIso(d).slice(0, 7)));
      }
      return Math.max(0, lowest);
    };
    /**
     * Like the server's ScheduledRules.NextPayAfter and BudgetComputation.UntilPay (SPEC 2.3): only in today's month, the
     * soonest pay strictly after today among active pays (on or after each one's start date), ties by name (case ignored),
     * then id; the period ends the day before it, and a period ending more than UNTIL_PAY_MAX_MONTHS after today's month is
     * no next pay.
     */
    const untilPayPeriod = (month: string) => {
      if (month !== FIXTURE_MONTH) return null;
      const next = scheduled.filter((s) => s.kind === 'pay' && s.isActive)
        .map((s) => ({ s, date: occurrences(s).map(toIso).find((d) => d > FIXTURE_TODAY && d >= s.startDate) }))
        .filter((x): x is { s: ScheduledItem; date: string } => !!x.date)
        .sort((a, b) => a.date.localeCompare(b.date) || a.s.name.localeCompare(b.s.name, 'en', { sensitivity: 'base' }) || a.s.id.localeCompare(b.s.id))[0];
      if (!next) return null;
      const throughDate = toIso(addDays(parseIso(next.date), -1));
      const ahead = (Number(throughDate.slice(0, 4)) - Number(month.slice(0, 4))) * 12 + Number(throughDate.slice(5, 7)) - Number(month.slice(5, 7));
      return ahead > UNTIL_PAY_MAX_MONTHS ? null : { payName: next.s.name, payDate: next.date, throughDate };
    };
    /**
     * Each leaf's parts through the period's last day, to Needed, as Fund this week adds them, one per month reached (as the
     * server's PeriodFunding.Through): each later month reads the leaf as it stands after the earlier months' adds, which
     * are written for the reading and put back before it returns.
     */
    const untilPayParts = (l: SeedLeaf, month: string, throughDate: string): { month: string; addCents: number }[] => {
      if (isGoal(l.id)) return [];
      const end = parseIso(throughDate), parts: { month: string; addCents: number }[] = [];
      const undo: (() => void)[] = [];
      try {
        for (let m = month; m <= throughDate.slice(0, 7); m = nextMonthOf(m)) {
          if (isSnoozed(l, m)) continue;
          const last = new Date(parseIso(m + '-01').getFullYear(), parseIso(m + '-01').getMonth() + 1, 0);
          const add = periodAddThrough(l, m, end < last ? end : last, 'needed');
          if (add <= 0) continue;
          parts.push({ month: m, addCents: add });
          const before = allocIn(l, m), keptUnallocated = unallocated;
          stepWrite(l, month, m, before + add);
          undo.push(() => { stepWrite(l, month, m, before); unallocated = keptUnallocated; });
        }
      } finally {
        for (const put of undo.reverse()) put();
      }
      return parts;
    };
    const untilPayAdd = (l: SeedLeaf, month: string, throughDate: string) =>
      untilPayParts(l, month, throughDate).reduce((t, p) => t + p.addCents, 0);
    /** Its default purse: the lowest Unallocated from the viewed month through the last day's month (here, the same). */
    const untilPayPurse = (month: string, throughDate: string) => {
      // A later month's Unallocated is December's less what is allocated in the months after December up to it (the buffer's
      // kept allocations already came off `unallocated` when written).
      let lowest = monthUnallocated(month);
      for (let m = month; m <= throughDate.slice(0, 7); m = nextMonthOf(m)) {
        let later = 0;
        for (const [id, byMonth] of laterAlloc) {
          if (buffers.has(id)) continue;
          for (const [own, cents] of byMonth) if (own > FIXTURE_MONTH && own <= m) later += cents;
        }
        lowest = Math.min(lowest, monthUnallocated(m) - later);
      }
      return Math.max(0, lowest);
    };
    const fundPlan = (month: string, purse: number | null, categoryIds?: string[], source?: string,
      amountOf: (l: SeedLeaf) => number = (l) => leafFigures(l, month).underfundedCents) => {
      let left = purse;
      const funded: { categoryId: string; amountCents: number }[] = [];
      const leftShort: { categoryId: string; amountCents: number }[] = [];
      // Most critical first, then display order within a priority.
      const order = allLeaves().map((l, i) => ({ l, i })).sort((a, b) => RANK[priorityOf(a.l.id)] - RANK[priorityOf(b.l.id)] || a.i - b.i).map((x) => x.l);
      for (const l of order) {
        // As the server: a hidden leaf, or a line item of a hidden category, is skipped; categoryIds may name a parent.
        const parent = groups.flatMap((g) => g.categories).find((c) => c.items?.some((i) => i.id === l.id))?.id;
        if (categoryIds && !categoryIds.includes(l.id) && !(parent && categoryIds.includes(parent))) continue;
        if (hidden.has(l.id) || (parent && hidden.has(parent)) || l.id === source) continue;
        // The month's underfunded figure, the buffer's included (its allocation target, SPEC 2.2), or what the period adds.
        const short = amountOf(l);
        if (short <= 0) continue;
        const give = left === null ? short : Math.min(short, left);
        if (left !== null) left -= give;
        if (give) funded.push({ categoryId: l.id, amountCents: give });
        if (give < short) leftShort.push({ categoryId: l.id, amountCents: short - give });
      }
      return { funded, leftShort, totalCents: funded.reduce((t, f) => t + f.amountCents, 0) };
    };
    /**
     * As the server's BudgetQuery.ReadScale: the budget read, and the month the allocation writes answer with, is at the
     * month only (owner, 3 December 2026; the week went with the Runway's Plan read, 21 December 2026).
     */
    const readScale = (scale: Scale): Scale => {
      if (scale !== 'month') throw new ApiError(400, 'scale must be month.');
      return scale;
    };
    /** As the server's GroupHide.Cleared: the shown leaves of a group that are not payment categories, in display order. */
    const groupCleared = (g: SeedGroup): SeedLeaf[] => g.categories.filter((c) => !hidden.has(c.id))
      .flatMap((c) => (c.leaf ? [c.leaf] : (c.items ?? []).filter((i) => !hidden.has(i.id))))
      .filter((l) => l.kind === 'normal');
    /** As BudgetService.ItemsHoldMoney's words for a hidden line item still holding money (shared by both hides). */
    const hiddenItemRefusal = (hid: SeedLeaf, parentName: string, month: string) => {
      const cents = leafFigures(hid, month).availableCents;
      return new ApiError(409, cents > 0 ? `${hid.name}, a hidden line item of ${parentName}, still holds ${formatMoney(cents)}. Show it and return its money first.`
        : cents < 0 ? `${hid.name}, a hidden line item of ${parentName}, is overspent by ${formatMoney(-cents)}. Show it and cover it first.`
        : `${hid.name}, a hidden line item of ${parentName}, has allocations in later months. Show it and hide it again to clear them.`, null, 'line_items_hold_money');
    };
    /** The read's `fund.untilPay` (SPEC 4.9): the period, and the plan's totals with no purse and with the default one. */
    const untilPayView = (month: string) => {
      const period = untilPayPeriod(month);
      if (!period) return null;
      const amountOf = (l: SeedLeaf) => untilPayAdd(l, month, period.throughDate);
      return {
        ...period,
        totalCents: fundPlan(month, null, undefined, undefined, amountOf).totalCents,
        fromUnallocatedCents: fundPlan(month, untilPayPurse(month, period.throughDate), undefined, undefined, amountOf).totalCents,
      };
    };
    const budget = (month: string, scale: Scale, mode: Mode): BudgetMonth => {
      const bgroups: BudgetGroup[] = groups.map((g) => {
        const categories = g.categories.map((c) => budgetCategory(c, month, PLAN_DIVISOR[scale]));
        // As the server's GroupHide.Figures: what hiding the whole group would return and clear, over the leaves it clears.
        const cleared = groupCleared(g);
        // As the server: a group's heading adds up only what is shown in it (owner, 4 December 2026).
        return {
          id: g.id, name: g.name, totals: sumFigures(categories.filter((c) => !c.isHidden).map((c) => c.figures)), categories,
          systemKind: g.systemKind ?? null,
          returnOnHideCents: cleared.reduce((t, l) => t + Math.max(0, leafFigures(l, month).availableCents), 0),
          laterAllocatedCents: cleared.reduce((t, l) => t + laterOf(l, month), 0),
          hasLaterAllocations: cleared.some((l) => hasLaterOf(l, month)),
        };
      });
      const pays = scheduled.filter((s) => s.kind === 'pay' && s.isActive && s.nextDue)
        .map((s) => ({ scheduledItemId: s.id, name: s.name, amountCents: s.amountCents, nextDate: s.nextDue }));
      const main = [...pays].sort((a, b) => b.amountCents - a.amountCents)[0];
      // Like the server: the Uncategorised bucket's balance, negative when money was spent with no category.
      const uncategorised = txns.filter((t) => needsCategory(t) && t.date.startsWith(month) && accounts.find((a) => a.id === t.accountId)?.group === 'cash')
        .reduce((s, t) => s + t.amountCents, 0);
      return {
        daysOfCash: daysOfCash(),
        gettingStarted: gettingStarted(),
        wholeBudget: wholeBudgetView({
          groups: bgroups, month, currentMonth: FIXTURE_MONTH, incomeCents: txns.filter((t) => t.isIncome && t.date.startsWith(month)).reduce((s, t) => s + t.amountCents, 0),
          planPayCents: planPay(PLAN_DIVISOR.month), hasPay: scheduled.some((s) => s.kind === 'pay' && s.isActive), uncategorisedCents: uncategorised, averages: seed.averages,
        }),
        // Simplified: a later month shows today's Unallocated (allocating there comes off it, SPEC 4.6); an earlier one none.
        budgetId, month, scale, mode, unallocatedCents: monthUnallocated(month),
        incomeCents: txns.filter((t) => t.isIncome && t.date.startsWith(month)).reduce((s, t) => s + t.amountCents, 0),
        futureDrawCents: 0, cashOverspentCents: bgroups.reduce((t, g) => t + g.totals.cashOverspentCents, 0), uncategorisedCents: uncategorised,
        planPayCents: planPay(PLAN_DIVISOR[scale]), planCostsCents: bgroups.reduce((t, g) => t + g.totals.planCents, 0),
        // Like the server: no figure at all when no category has a need.
        fundedAhead: allLeaves().some((l) => needOf(l) && !isGoal(l.id)) ? { weeks: FIXTURE_FUNDED_WEEKS, until: toIso(addDays(parseIso(FIXTURE_TODAY), FIXTURE_FUNDED_WEEKS * 7)) } : null,
        weeksInMonth: weeksIn(month), weekCountWeekday: weekday(),
        weeksToPay: main?.nextDate ? { name: main.name, date: main.nextDate, weeks: countWeekday(parseIso(FIXTURE_TODAY), parseIso(main.nextDate), weekday()) } : null,
        pays,
        comingUp: comingUp(),
        groups: bgroups,
        undoStepId: null,
        buffer: bufferView(month),
        fund: { underfundedCents: fundPlan(month, null).totalCents, fromUnallocatedCents: fundPlan(month, fundPurse(month)).totalCents, untilPay: untilPayView(month) },
      };
    };

    /**
     * Days of cash (SPEC 4.30), as the server's rule, simplified: cash held is the balance of the open Cash and Credit
     * accounts (a future-dated row counts here); spending is money out of an open Cash or Credit account with a category,
     * or split, from the later of today less 89 days and the first transaction, to today, refunds taken off. The shape and
     * the nulls are the server's.
     */
    /** Getting started (SPEC 4.38), as the server's `GettingStarted.For`, as at the fixtures' today whatever month is viewed. */
    const gettingStarted = (): GettingStarted => {
      const own = groups.flatMap((g) => g.categories.flatMap((c) => (c.items ? c.items.map((l) => ({ l, parent: c.id as string | null })) : c.leaf ? [{ l: c.leaf, parent: null }] : [])));
      const envelopes = own.filter(({ l, parent }) => l.kind === 'normal' && !hidden.has(l.id) && (parent === null || !hidden.has(parent)));
      return {
        accounts: accounts.some((a) => !a.isClosed),
        pay: scheduled.some((x) => x.kind === 'pay' && x.isActive),
        envelopes: envelopes.length > 0,
        needs: envelopes.some(({ l }) => billOf(l)?.isActive ?? needOf(l) !== null),
        allocated: allLeaves().some((l) => l.allocated !== 0 || laterOfLeaf(l).some(([, c]) => c !== 0)),
        spending: txns.some((t) => !t.isStartingBalance && !t.isBalancing),
        stillNeedsAJobCents: Math.max(0, monthUnallocated(FIXTURE_MONTH)),
        offersSuggestedList: starterOffered(),
      };
    };

    const daysOfCash = (): DaysOfCash | null => {
      const held = accounts.filter((a) => !a.isClosed && (a.group === 'cash' || a.group === 'credit'));
      const cashHeld = held.reduce((t, a) => t + accountView(a.id).balanceCents, 0);
      const earliest = txns.reduce<string | null>((m, t) => (m === null || t.date < m ? t.date : m), null);
      if (!earliest) return null;
      const windowStart = toIso(addDays(parseIso(FIXTURE_TODAY), -89));
      const fromDate = earliest > windowStart ? earliest : windowStart;
      const n = Math.round((parseIso(FIXTURE_TODAY).getTime() - parseIso(fromDate).getTime()) / 86_400_000) + 1;
      const spent = -txns.filter((t) => held.some((a) => a.id === t.accountId) && t.date >= fromDate && t.date <= FIXTURE_TODAY
        && !t.isIncome && !t.isStartingBalance && !t.transferAccountId && (t.categoryId || t.splits.length))
        .reduce((s, t) => s + t.amountCents, 0);
      if (n < 14 || spent <= 0) return null;
      const daily = Math.round(spent / n);
      if (daily === 0) return null;
      return { days: cashHeld > 0 ? Math.floor(cashHeld / daily) : 0, dailySpendCents: daily, fromDate, toDate: FIXTURE_TODAY };
    };

    // ---------- runway (invented the simple way: the server's engine works these out properly) ----------
    /** The next two years of a scheduled item's dates from its next due date. Handles the patterns the seed uses. */
    /**
     * Like the server's `nextDue` for a new item: the first date of its schedule on or after the later of today and its
     * start date. Worked out for the patterns the fixtures use (every n weeks, monthly on a day); any other pattern
     * falls back to that later date, since the fixtures have no recurrence engine.
     */
    const firstDue = (startDate: string, schedule: Schedule): string => {
      const from = startDate > FIXTURE_TODAY ? startDate : FIXTURE_TODAY;
      const f = parseIso(from), every = schedule.everyN ?? 1;
      if (schedule.pattern === 'everyNWeeks' && schedule.anchor) {
        const anchor = parseIso(schedule.anchor), step = 7 * every;
        const days = Math.round((f.getTime() - anchor.getTime()) / 86400000);
        return toIso(addDays(anchor, Math.ceil(days / step) * step));
      }
      if (schedule.pattern === 'monthlyOnDay' && schedule.dayOfMonth) {
        const anchor = schedule.anchor ? parseIso(schedule.anchor) : f;
        for (let i = 0; i <= 12 * every; i++) {
          const m = new Date(f.getFullYear(), f.getMonth() + i, 1);
          const apart = (m.getFullYear() - anchor.getFullYear()) * 12 + m.getMonth() - anchor.getMonth();
          if (((apart % every) + every) % every !== 0) continue;
          const day = toIso(new Date(m.getFullYear(), m.getMonth(), Math.min(schedule.dayOfMonth, new Date(m.getFullYear(), m.getMonth() + 1, 0).getDate())));
          if (day >= from) return day;
        }
      }
      return from;
    };
    const occurrences = (s: ScheduledItem): Date[] => {
      if (!s.nextDue) return [];
      const first = parseIso(s.nextDue), every = s.schedule.everyN ?? 1, out: Date[] = [];
      // A one-off falls once, on its date.
      if (s.schedule.pattern === 'once') return [first];
      for (let i = 0; i < 26; i++) {
        if (s.schedule.pattern === 'everyNWeeks') out.push(addDays(first, i * 7 * every));
        else if (s.schedule.pattern === 'monthlyNthWeekday') {
          // The last Friday of each month, moved on by the offset (Alex's pay).
          const last = new Date(first.getFullYear(), first.getMonth() + i + 1, 0);
          const friday = addDays(last, -((last.getDay() + 2) % 7));
          const d = addDays(friday, s.schedule.offsetDays ?? 0);
          if (d >= first) out.push(d);
        } else out.push(new Date(first.getFullYear(), first.getMonth() + i * every, first.getDate()));
      }
      return out;
    };
    /**
     * Like the server (SPEC 4.9): every date from today of an active pay, and of an active need by a date in a visible
     * category, up to 21 days ahead, by date, then name, then a pay first. Nothing is overdue. A need is named after its
     * category and is covered while what was assigned towards it reaches each of its dates in turn; a pay's is null.
     */
    const comingUp = (): ComingUpEntry[] => {
      const today = FIXTURE_TODAY, until = toIso(addDays(parseIso(FIXTURE_TODAY), 21));
      const categoryName = (id: string | null) => groups.flatMap((g) => g.categories.flatMap((c) => [c, ...(c.items ?? [])])).find((c) => c.id === id)?.name;
      return scheduled.filter((s) => s.isActive && !(s.kind === 'bill' && s.categoryId && hidden.has(s.categoryId)))
        .flatMap((s) => {
          const bill = s.kind === 'bill';
          const leaf = bill && s.categoryId ? leafById(s.categoryId) : undefined;
          const money = leaf ? assignedOf(leaf) : 0;
          return occurrences(s).map(toIso).filter((d) => d >= today && d <= until && d >= s.startDate).map((date, i): ComingUpEntry => ({
            kind: s.kind, scheduledItemId: s.id, categoryId: bill ? s.categoryId : null, name: (bill && categoryName(s.categoryId)) || s.name, date,
            amountCents: bill ? -s.amountCents : s.amountCents, covered: bill ? s.amountCents * (i + 1) <= money : null,
          }));
        })
        .sort((a, b) => a.date.localeCompare(b.date) || a.name.localeCompare(b.name, undefined, { sensitivity: 'accent' }) || (a.kind === 'pay' ? -1 : b.kind === 'pay' ? 1 : 0)
          || a.scheduledItemId.localeCompare(b.scheduledItemId));
    };
    const runway = (month: string, scale: Scale): Runway => {
      const reference = month === FIXTURE_MONTH ? parseIso(FIXTURE_TODAY) : parseIso(month + '-01');
      const spans: { start: Date; end: Date }[] = [];
      if (scale === 'month' || scale === 'year') {
        for (let k = 0; k < (scale === 'month' ? 6 : 12); k++) {
          spans.push({ start: new Date(reference.getFullYear(), reference.getMonth() + k, 1), end: new Date(reference.getFullYear(), reference.getMonth() + k + 1, 0) });
        }
      } else {
        const days = scale === 'week' ? 7 : 14, monday = startOfWeek(reference);
        for (let k = 0; k < (scale === 'week' ? 8 : 6); k++) spans.push({ start: addDays(monday, k * days), end: addDays(monday, k * days + days - 1) });
      }
      const count = (dates: Date[], p: { start: Date; end: Date }) => dates.filter((d) => d >= p.start && d <= p.end).length;
      const payDates = scheduled.filter((s) => s.kind === 'pay' && s.isActive).map((s) => ({ s, dates: occurrences(s) }));
      const periods = spans.map((p) => {
        // Like the server: each pay landing in the period, by its first date there, then name; payCents is their total.
        const pays = payDates.flatMap(({ s, dates }) => {
          const here = dates.filter((d) => d >= p.start && d <= p.end);
          return here[0] ? [{ first: toIso(here[0]), pay: { scheduledItemId: s.id, name: s.name, amountCents: s.amountCents * here.length } }] : [];
        }).sort((a, b) => a.first.localeCompare(b.first) || a.pay.name.localeCompare(b.pay.name)).map((x) => x.pay);
        return {
          start: toIso(p.start), end: toIso(p.end),
          label: scale === 'month' || scale === 'year' ? `${shortDate(p.start).split(' ')[1] ?? ''} ${p.start.getFullYear()}` : shortDate(p.start),
          payCents: pays.reduce((t, x) => t + x.amountCents, 0),
          pays,
        };
      });
      const rows: Runway['rows'] = [];
      for (const g of groups) for (const c of g.categories) {
        if (hidden.has(c.id)) continue;
        const first = rows.length;
        for (const l of c.items ?? (c.leaf ? [c.leaf] : [])) {
          if (hidden.has(l.id) || !needOf(l) || isGoal(l.id)) continue;
          const bill = billOf(l);
          const dues = bill ? occurrences(bill) : [];
          let cumulative = 0;
          const cells = spans.map((p, i) => {
            let needed = 0;
            if (bill) needed = bill.amountCents * count(dues, p);
            else if (l.need?.kind === 'weekly') needed = l.need.perWeek * countWeekday(p.start, addDays(p.end, 1), weekday());
            else if (l.need?.kind === 'fortnightly') needed = fortnightDueIn(l.need.perFortnight, p.start, p.end, weekday());
            else if (l.need?.kind === 'monthly') {
              // A month's amount falls in the period holding the 1st, and this month's is still owed in the first period.
              const holdsFirst = (scale === 'month' || scale === 'year' || p.start.getDate() === 1 || p.end.getMonth() !== p.start.getMonth());
              needed = holdsFirst || i === 0 ? l.need.perMonth : 0;
            }
            cumulative += needed;
            return { neededCents: needed, funded: cumulative <= Math.max(0, l.available), hasBill: dues.some((d) => d >= p.start && d <= p.end) };
          });
          rows.push({ categoryId: l.id, name: l.name, availableCents: l.available, isParent: false, cells });
        }
        // Like the server: a category with line items that have rows gets a row of their sums, just before them.
        const items = rows.slice(first);
        if (c.items && items.length) {
          rows.splice(first, 0, {
            categoryId: c.id, name: c.name, isParent: true,
            availableCents: c.items.reduce((t, l) => t + l.available, 0),
            cells: spans.map((_, i) => {
              const these = items.map((r) => r.cells[i] ?? { neededCents: 0, funded: true, hasBill: false });
              return {
                neededCents: these.reduce((t, x) => t + x.neededCents, 0),
                // Covered through the end of the period, as for a leaf: every line item must be.
                funded: these.every((x) => x.funded),
                hasBill: these.some((x) => x.hasBill),
              };
            }),
          });
        }
      }
      return { periods, rows, fundedUntil: toIso(addDays(parseIso(FIXTURE_TODAY), FIXTURE_FUNDED_WEEKS * 7)) };
    };

    const item = (l: SeedLeaf): CategoryItem => ({ id: l.id, budgetId, name: l.name, kind: l.kind, sortOrder: orderOf(l.id), isHidden: hidden.has(l.id), priority: priorityOf(l.id), need: needOf(l), isMonthlyBuffer: buffers.has(l.id) });
    const categoriesView = (): CategoryGroup[] => groups.map((g) => ({
      id: g.id, name: g.name, sortOrder: orderOf(g.id), systemKind: g.systemKind ?? null,
      categories: g.categories.map((c) => c.leaf ? { ...item(c.leaf), items: [] }
        : { id: c.id, budgetId, name: c.name, kind: 'normal' as const, sortOrder: orderOf(c.id), isHidden: hidden.has(c.id), priority: priorityOf(c.id), need: null, isMonthlyBuffer: buffers.has(c.id), items: (c.items ?? []).map(item) }),
    }));
    const summary = (id: string): CategorySummary => {
      const f = findCat(id);
      if (!f) throw new ApiError(404, 'There is no such category.');
      const sortOrder = orderOf(id);
      const leaf = f.c.leaf;
      return {
        id, budgetId, groupId: f.g.id, parentId: f.parent?.id ?? null, name: f.c.name, kind: leaf?.kind ?? 'normal', sortOrder,
        isHidden: hidden.has(id), priority: priorityOf(id), need: leaf ? needOf(leaf) : null, isMonthlyBuffer: buffers.has(id),
      };
    };
    const blankLeaf = (id: string, name: string): SeedLeaf => ({ id, name, kind: 'normal', need: null, monthNeed: 0, allocated: 0, spent: 0, available: 0, cover: 0 });
    /** As the server's `StarterCategories.Offered`: no category but card and loan payment categories (a hidden one counts). */
    const starterOffered = () => !groups.some((g) => g.categories.some((c) => c.items || (c.leaf?.kind ?? 'normal') === 'normal'));
    /** The server's one rule for names (owner, 2 December 2026): one category or line item per name, case ignored; groups not counted. */
    const refuseUsedName = (name: string, selfId?: string) => {
      const want = name.trim().toLowerCase();
      for (const g of groups) for (const c of g.categories) {
        for (const k of [{ id: c.id, name: c.name }, ...(c.items ?? [])]) {
          if (k.id === selfId || k.name.toLowerCase() !== want) continue;
          const where = k.id === c.id ? g.name : `${g.name}: ${c.name}`;
          throw new ApiError(409, `There is already a category called ${k.name} (in ${where}). Names are used once.${hidden.has(k.id) ? ' It is hidden.' : ''}`);
        }
      }
    };
    /**
     * As CategoryRules.RequireCanHoldItemsAsync: a normal, top-level category with no money and no need of its own. With
     * `hold` (a name for what is there was sent, SPEC 4.9 "Name what is there") the history is what makes it possible.
     */
    const requireCanHoldItems = (p: { g: SeedGroup; c: SeedCategory; parent?: SeedCategory }, hold = false) => {
      const name = p.c.name, leaf = p.c.leaf;
      if (p.parent) throw new ApiError(400, `${name} is already a line item. Categories nest one level only.`);
      if (leaf && leaf.kind !== 'normal') throw new ApiError(409, `${name} is a payment category, so it cannot hold line items.`);
      let history: string | null = null;
      if (leaf) {
        const used = txns.some((t) => t.categoryId === leaf.id || t.splits.some((x) => x.categoryId === leaf.id));
        if (used || leaf.allocated || leaf.spent || leaf.available) history = `${name} already has transactions or allocations, so it cannot hold line items.`;
        else if (leaf.need && leaf.need.kind !== 'bill') history = `${name} has a Needed amount. Remove it before adding line items.`;
        else if (leaf.need || scheduled.some((x) => x.kind === 'bill' && x.categoryId === leaf.id)) {
          history = `${name} has a need by a date. Move it to another category before adding line items.`;
        }
      }
      if (!hold) {
        if (history) throw new ApiError(409, history, null, HAS_HISTORY);
        return;
      }
      if (!history) throw new ApiError(400, `${name} has no transactions, allocations or need to hold. Send it without holdExistingAs.`, null, NO_HISTORY);
      if (hidden.has(p.c.id)) throw new ApiError(409, `${name} is hidden. Show it before naming a line item to hold what is there.`);
    };
    /** As CategoryService.HoldExistingAsync's checks: the name for what is there, judged after every other rule. */
    const refuseHoldName = (hold: string, arriving: string) => {
      const name = hold.trim();
      if (!name) throw new ApiError(400, 'A name is required.');
      refuseUsedName(name);
      if (name.toLowerCase() === arriving.trim().toLowerCase()) throw new ApiError(409, `${arriving.trim()} is the new line item's name too. Names are used once.`);
      return name;
    };
    /**
     * As CategoryService.HoldExistingAsync: the category with the history becomes the first line item, renamed, under a new
     * category that takes its name, its place and its priority. Its id, and so everything keyed by it, stays. Returns the
     * new category.
     */
    const holdExisting = (p: { g: SeedGroup; c: SeedCategory }, name: string): SeedCategory => {
      const leaf = p.c.leaf as SeedLeaf;
      const parent: SeedCategory = { id: newId('cat'), name: p.c.name, items: [leaf] };
      if (priorities.has(p.c.id)) priorities.set(parent.id, isSavings(priorityOf(p.c.id)) ? 'savings' : priorityOf(p.c.id));
      // The new category takes the place and number; the category with the history is its first line item (0).
      orders.set(parent.id, orderOf(p.c.id));
      orders.set(leaf.id, 0);
      leaf.name = name;
      p.g.categories.splice(p.g.categories.indexOf(p.c), 1, parent);
      return parent;
    };
    /** As CategoryService.SetMonthlyBufferAsync: a nomination the rule refuses, in the server's words. */
    const refuseBuffer = (id: string) => {
      const f = findCat(id);
      if (!f) return;
      const why = whyNotBuffer(id);
      if (!why) return;
      const name = f.c.name, parent = f.parent;
      const words = why === 'hidden'
        ? (parent && hidden.has(parent.id) && !hidden.has(id) ? `${name} is under ${parent.name}, which is hidden. Show it before making it the monthly buffer.` : `${name} is hidden. Show it before making it the monthly buffer.`)
        : why === 'hasItems' ? `${name} holds line items, so it cannot be the monthly buffer.`
        : why === 'notNormal' ? `${name} is a payment category, so it cannot be the monthly buffer.`
        : f.c.leaf?.need && f.c.leaf.need.kind !== 'bill' && !billOf(f.c.leaf) ? `${name} has a Needed amount. Remove it before making it the monthly buffer: the buffer works out its own.`
        : `${name} has a need by a date. Move it to another category before making it the monthly buffer.`;
      throw new ApiError(409, words, null, BUFFER_NOT_ALLOWED);
    };
    const refuseBillOnBuffer = (categoryId: string) => {
      if (buffers.has(categoryId)) throw new ApiError(409, `${findCat(categoryId)?.c.name ?? 'It'} is the monthly buffer, so it takes no need by a date.`, null, BUFFER_TAKES_NO_NEED);
    };
    const refuseBillOnSavings = (categoryId: string) => {
      const why = savingsRefusal(priorityOf(categoryId), findCat(categoryId)?.c.leaf?.kind ?? 'normal', true, null, 0);
      if (why) throw new ApiError(409, why, null, SAVINGS_NEED);
    };
    const refuseItemsUnderBuffer = (parent: SeedCategory) => {
      if (buffers.has(parent.id)) throw new ApiError(409, `${parent.name} is the monthly buffer, so it cannot hold line items.`, null, BUFFER_TAKES_NO_ITEMS);
    };
    /** Puts a line item under a top-level category, which stops being a leaf if it was one. */
    const takeItem = (parent: SeedCategory, item: SeedLeaf) => {
      if (parent.leaf) { delete parent.leaf; parent.items = []; }
      parent.items = [...(parent.items ?? []), item];
    };
    /**
     * As CategoryService.MoveAsync: checks a move of `f` to the group and parent in `body`, in the server's order and
     * words, and returns the change to make. A category left with no line items is a category that takes money again.
     */
    /**
     * As CategoryService.RequirePaymentGroupRuleAsync (owner, 21 December 2026): a category of `kind` arriving in group `g`
     * from another group. An ordinary one never enters a payment group; a payment category goes only to its own kind's.
     */
    const refusePaymentGroup = (kind: CategoryKind, g: SeedGroup) => {
      const own = kind === 'cardPayment' ? 'cardPayments' : kind === 'loanPayment' ? 'loanPayments' : null;
      if (own === null && g.systemKind) throw new ApiError(409, 'Only card and loan payments go in that group.', null, 'payment_group_payments_only');
      if (own !== null && g.systemKind !== own) throw new ApiError(409, 'Card and loan payments stay in their own group.', null, 'payment_category_stays');
    };
    const planMove = (f: { g: SeedGroup; c: SeedCategory; parent?: SeedCategory }, body: { groupId?: string; parentId?: string | null; holdExistingAs?: string }) => {
      const id = f.c.id;
      const parentId = 'parentId' in body ? body.parentId ?? null : f.parent?.id ?? null;
      let held: { p: { g: SeedGroup; c: SeedCategory }; name: string } | null = null;
      if ('groupId' in body && !body.groupId) throw new ApiError(400, 'groupId cannot be empty.');
      let groupId = body.groupId ?? f.g.id;
      let target: SeedCategory | null = null;
      if (parentId) {
        if (parentId === id) throw new ApiError(400, 'A category cannot hold itself.');
        if (f.c.leaf && f.c.leaf.kind !== 'normal') throw new ApiError(409, `${f.c.name} is a payment category, so it cannot be a line item.`);
        if (f.c.items?.length) throw new ApiError(409, `${f.c.name} holds line items of its own, so it cannot become a line item.`);
        const p = findCat(parentId);
        if (!p) throw new ApiError(400, `There is no category with id ${parentId}.`);
        const hold = body.holdExistingAs;
        if (parentId !== f.parent?.id || hold != null) { refuseItemsUnderBuffer(p.c); requireCanHoldItems(p, hold != null); }
        if ('groupId' in body && groupId !== p.g.id) throw new ApiError(400, 'A line item must be in the same group as the category that holds it.');
        groupId = p.g.id;
        target = p.c;
        if (hold != null) held = { p, name: refuseHoldName(hold, f.c.name) };
      }
      const g = groups.find((x) => x.id === groupId);
      if (!g) throw new ApiError(400, `There is no category group with id ${groupId}.`);
      if (g !== f.g) refusePaymentGroup(f.c.leaf?.kind ?? 'normal', g);
      // As the server: a move that names the place it already has keeps its place and its number (a sortOrder sent sets it);
      // a move to a new place takes one more than the highest number there, unless the PATCH sends its own.
      const samePlace = !held && groupId === f.g.id && (parentId ?? null) === (f.parent?.id ?? null);
      return (sortOrder?: number) => {
        if (samePlace) {
          if (sortOrder !== undefined) orders.set(id, sortOrder);
          return;
        }
        if (held) target = holdExisting(held.p, held.name);
        // Out of where it is now.
        if (f.parent) {
          f.parent.items = (f.parent.items ?? []).filter((x) => x.id !== id);
          if (!f.parent.items.length) { delete f.parent.items; f.parent.leaf = blankLeaf(f.parent.id, f.parent.name); }
        } else f.g.categories = f.g.categories.filter((x) => x.id !== id);
        // Into its new place.
        const leaf = f.c.leaf;
        if (target && leaf) takeItem(target, leaf);
        else if (f.parent && leaf) g.categories.push({ id, name: f.c.name, leaf });
        else g.categories.push(f.c);
        orders.set(id, sortOrder ?? nextOrder(target?.items ?? g.categories, id));
      };
    };
    /**
     * As CategoryMerge.PlanAsync (SPEC 4.9, "Merging a category"): every rule in the server's order and words, what would move,
     * and the change to make. Simplified as the invented server's allocations are: December and the later months it keeps.
     */
    const planMerge = (id: string, body: { intoId?: string | null }) => {
      const intoId = body.intoId;
      if (!intoId) throw new ApiError(400, 'intoId is required: the category to merge this one into.');
      if (intoId === id) throw new ApiError(400, 'A category cannot be merged into itself. Choose another category.');
      const s = findCat(id);
      if (!s) throw new ApiError(404, `There is no category with id ${id}.`);
      const t = findCat(intoId);
      if (!t) throw new ApiError(404, `There is no category with id ${intoId}.`);
      if (!s.c.leaf) throw new ApiError(409, `${s.c.name} holds line items. Merge each of its line items on its own.`);
      if (!t.c.leaf) throw new ApiError(409, `${t.c.name} holds line items. Choose one of its line items instead.`);
      const source = s.c.leaf, target = t.c.leaf;
      const owner = source.kind !== 'normal' ? accounts.find((a) => a.paymentCategoryId === source.id) : undefined;
      if (owner) throw new ApiError(409, `${source.name} is the payment category of ${owner.name}, so it cannot be merged away while the account exists.`);
      if (hidden.has(target.id) || (t.parent && hidden.has(t.parent.id))) throw new ApiError(409, `${target.name} is hidden. Show it before merging into it.`);
      const tops = txns.filter((x) => x.categoryId === source.id || x.splits.some((l) => l.categoryId === source.id));
      // The shape rules a hand edit of the category would meet: card spending on a payment category, and a loan payment
      // only in its loan's own payment category.
      const groupOfAccount = (accountId: string | null) => accounts.find((a) => a.id === accountId);
      const refusals = tops.map((x) => {
        const account = groupOfAccount(x.accountId), other = groupOfAccount(x.transferAccountId);
        if (account?.group === 'credit' && target.kind !== 'normal') return `${target.name} is a payment category. Spending on a card must use a normal category.`;
        const loan = account?.group === 'loan' ? account : other?.group === 'loan' ? other : undefined;
        if (loan && x.transferAccountId && target.id !== loan.paymentCategoryId) return "A payment to or from a loan always uses the loan's payment category, so it takes no other category or income.";
        return null;
      }).filter((r): r is string => r !== null);
      if (refusals.length) throw new ApiError(409, `${refusals.length === 1 ? '1 transaction' : `${refusals.length} transactions`} in ${source.name} cannot move to ${target.name}: ${refusals[0]}`);
      const later = [...(laterAlloc.get(source.id) ?? [])].filter(([, cents]) => cents !== 0);
      const sourceNeed = !!(needOf(source) || billOf(source)), targetNeed = !!(needOf(target) || billOf(target));
      const need: MergeView['need'] = !sourceNeed ? 'none' : targetNeed ? 'targetKeepsOwn'
        : buffers.has(target.id) || target.kind === 'cardPayment' ? 'targetTakesNone'
        // A one-off never moves onto a loan's payment category (CategoryMerge.OneOffIntoLoanAsync).
        : target.kind === 'loanPayment' && billOf(source)?.schedule.pattern === 'once' ? 'targetTakesNoOneOff'
        : savingsRefusal(priorityOf(target.id), target.kind, !!billOf(source), billOf(source) ? null : needOf(source)?.mode ?? null, needOf(source)?.amountCents ?? 0) ? 'targetIsSavings' : 'moves';
      const view: MergeView = {
        sourceId: source.id, intoId: target.id, transactionCount: tops.length, reconciledCount: tops.filter((x) => x.state === 'reconciled').length,
        allocationMonths: (source.allocated !== 0 ? 1 : 0) + later.length, need,
      };
      const apply = () => {
        for (const x of tops) {
          if (x.categoryId === source.id) { x.categoryId = target.id; x.categoryName = target.name; }
          for (const l of x.splits) if (l.categoryId === source.id) l.categoryId = target.id;
        }
        // Allocations of one month add together; Unallocated does not move.
        target.allocated += source.allocated; target.available += source.available; target.spent += source.spent;
        const into = laterAlloc.get(target.id) ?? new Map<string, number>();
        for (const [m, cents] of later) into.set(m, (into.get(m) ?? 0) + cents);
        if (into.size) laterAlloc.set(target.id, into);
        laterAlloc.delete(source.id);
        const bill = billOf(source);
        if (need === 'moves') { if (bill) bill.categoryId = target.id; else target.need = source.need; }
        else if (bill) scheduled.splice(scheduled.indexOf(bill), 1);
        for (const g of groups) g.categories = g.categories.filter((c) => c.id !== source.id).map((c) => (c.items ? { ...c, items: c.items.filter((i) => i.id !== source.id) } : c));
        // A category left with no line items takes money again, as a move away leaves it.
        if (s.parent) { const p = findCat(s.parent.id); if (p && p.c.items && !p.c.items.length) { delete p.c.items; p.c.leaf = blankLeaf(p.c.id, p.c.name); } }
        buffers.delete(source.id);
        hidden.delete(source.id);
      };
      return { source, target, view, apply };
    };

    /**
     * A scheduled item's amount, bounded as ScheduledItemService.CheckAsync bounds it (the largest amount the app holds,
     * `ImportPlanner.MaxCents`), with its words.
     */
    const refuseScheduledAmount = (amountCents: number | undefined) => {
      if (amountCents === undefined) return;
      if (amountCents < 0) throw new ApiError(400, 'amountCents cannot be negative. A need by a date is money out and a pay money in by its kind.');
      if (amountCents > MAX_CENTS) throw new ApiError(400, 'The amount is larger than the app can hold.');
    };
    /** As ScheduledItemService.RefuseOneOff: this door makes no one-off and turns nothing into one. */
    const refuseOneOffAtDoor = (schedule: Schedule | undefined) => {
      if (schedule?.pattern === 'once') throw new ApiError(400, "A need by a date that does not repeat is set up in its category's need window.");
    };
    const reconcileNow = (accountId: string) => {
      let locked = 0;
      for (const t of topLevel(accountId)) if (t.state === 'cleared') { t.state = 'reconciled'; locked++; }
      const a = accounts.find((x) => x.id === accountId);
      if (a) a.lastReconciledAt = `${FIXTURE_TODAY}T12:00:00+11:00`;
      return locked;
    };
    const requireTracking = (accountId: string) => {
      const a = seedAccount(accountId);
      if (a.group !== 'tracking') throw new ApiError(409, `${a.name} is not a tracking account. Only tracking accounts hold valuations.`);
    };
    const blankTx = (accountId: string, date: string, amountCents: number): SeedTransaction => ({
      id: newId('t'), accountId, date, amountCents, payeeId: null, payeeName: null, categoryId: null, categoryName: null, memo: '', state: 'uncleared',
      needsApproval: false, isIncome: false, isStartingBalance: false, transferAccountId: null, splits: [],
    });
    // Ordinary categories in a payment group from before the rule (FixtureOptions.oldCategoriesInPaymentGroups).
    for (const c of options.oldCategoriesInPaymentGroups ?? []) {
      const g = c.budgetId === budgetId ? groups.find((x) => x.id === c.groupId) : undefined;
      if (!g) continue;
      orders.set(c.id, nextOrder(g.categories));
      g.categories.push({ id: c.id, name: c.name, leaf: blankLeaf(c.id, c.name) });
    }
    resort();
    // Transfer legs whose other side is missing (FixtureOptions.loneLegs): one row each.
    for (const t of options.loneLegs ?? []) {
      if (t.budgetId !== budgetId) continue;
      txns.push({ ...blankTx(t.accountId, t.date, t.amountCents), transferAccountId: t.transferAccountId, state: t.state ?? 'uncleared', lone: true });
    }
    // Rows the bank feed brought in (FixtureOptions.fedRows), as IngestService.AddFedAsync stores them: uncleared, waiting for
    // approval, the payee's category (payeeCategoryOf); a payee the row makes is provisional, one it finds is left as it is.
    for (const [i, r] of (options.fedRows ?? []).entries()) {
      if (r.budgetId !== budgetId) continue;
      const found = payeeFor(r.payeeName);
      const p = found ?? rememberPayee(r.payeeName);
      if (r.paymentAccountId) p.paymentAccountId = r.paymentAccountId;
      else if (!found) p.provisional = true;
      // A payment from the bank (SPEC 4.24; IngestService.AddPaymentAsync): both legs, with no payee.
      const paid = accounts.find((a) => a.id === p.paymentAccountId);
      if (paid && isPayable(paid) && !paid.isClosed && r.amountCents < 0 && accounts.find((a) => a.id === r.accountId)?.group === 'cash') {
        const cash: SeedTransaction = { ...blankTx(r.accountId, r.date, r.amountCents), transferAccountId: paid.id, memo: r.memo ?? '', needsApproval: true,
          categoryId: loanPaymentCategory(r.accountId, paid.id) ?? null };
        txns.push(cash, { ...blankTx(paid.id, r.date, -r.amountCents), transferAccountId: r.accountId });
        imported.set(`bank-feed:${budgetId}:${i}`, cash.id);
        continue;
      }
      const pick = found ? payeeCategoryOf(p, r.accountId) : null;
      const t: SeedTransaction = { ...blankTx(r.accountId, r.date, r.amountCents), payeeId: p.id, payeeName: p.name, categoryId: pick?.categoryId ?? null,
        isIncome: pick?.isIncome ?? false, memo: r.memo ?? '', needsApproval: true };
      txns.push(t);
      imported.set(`bank-feed:${budgetId}:${i}`, t.id);
    }
    options.peekLoanDates?.(budgetId, (accountId) => accounts.find((a) => a.id === accountId)?.loan?.ownNextDue);
    const simSeed = options.loanScenarios?.find((x) => x.budgetId === budgetId);
    const sim = fixtureLoanSimulator({
      today: FIXTURE_TODAY, now: () => fixtureNow().toISOString(), newId, accounts, rows: topLevel, ratesOf,
      nextDue: (a) => loanNextDue(a.paymentCategoryId, a.loan),
      ...(simSeed?.busyOnce ? { busyOnce: true } : {}),
      scenarios: simSeed?.scenarios ?? (budgetId === FIXTURE_BUDGET_ID ? undefined : []),
    });
    // Bank file import (SPEC 4.31): a new row enters as a bank feed row does (AddFedAsync), without matching or payments here.
    const files = fixtureFileImport({
      account: (id) => accounts.find((a) => a.id === id),
      newestPosted: (id) => feeds.newestPostedOf(id),
      linked: (id) => feeds.isLinked(id),
      stored: (accountId, importId) => { const id = imported.get(importId); return !!id && txns.some((t) => t.id === id && t.accountId === accountId); },
      tombstoned: (accountId, importId) => tombstones.has(`${accountId}|${importId}`),
      add: (accountId, importId, row, restoring) => {
        const found = row.payeeText ? payeeFor(row.payeeText) : undefined;
        const p = row.payeeText ? found ?? rememberPayee(row.payeeText) : null;
        if (p && !found) p.provisional = true;
        const pick = p && found ? payeeCategoryOf(p, accountId) : null;
        const t: SeedTransaction = { ...blankTx(accountId, row.date, row.amountCents), payeeId: p?.id ?? null, payeeName: p?.name ?? null,
          categoryId: pick?.categoryId ?? null, isIncome: pick?.isIncome ?? false, memo: row.memo, needsApproval: true };
        txns.push(t);
        imported.set(importId, t.id);
        if (restoring) tombstones.delete(`${accountId}|${importId}`);
      },
    }, budgetId === FIXTURE_BUDGET_ID ? options.fileImport : undefined);
    // The reports (SPEC 4.28): the server's recorded answers; the accounts in the side panel's order judge an accounts filter.
    const reports = fixtureReports(() => [...(['cash', 'credit', 'loan', 'tracking'] as const).flatMap((g) => accounts.filter((x) => !x.isClosed && x.group === g)),
      ...accounts.filter((x) => x.isClosed)].map((x) => x.id));
    // Transfers an import brought across with no category (FixtureOptions.importedTransfers): both legs, as one pair.
    for (const t of options.importedTransfers ?? []) {
      if (t.budgetId !== budgetId) continue;
      txns.push({ ...blankTx(t.accountId, t.date, t.amountCents), transferAccountId: t.transferAccountId, state: t.state ?? 'uncleared',
        categoryId: t.categoryId ?? null, isIncome: t.isIncome ?? false },
        { ...blankTx(t.transferAccountId, t.date, -t.amountCents), transferAccountId: t.accountId, needsApproval: t.otherNeedsApproval ?? false });
    }

    // ---------- 4.14 undo journal ----------
    // A snapshot per step: every row the write changed, before and after, so undo and redo really work in fixtures mode.
    // Staleness is judged on content, as on the server. Payees a write created are not put back, as on the server.
    type Image = SeedTransaction | null;
    type RegisterStep = {
      kind: 'register'; isUndone: boolean; before: Map<string, Image>; after: Map<string, Image>;
      rec: { accountId: string; before: string | null; after: string | null }[];
      /** The past months' allocations the write moved with a category change (SPEC 4.4), undone and redone with its rows. */
      allocations: PastChange[];
      tombstones: { added: string[]; removed: string[] }; imported: { added: [string, string][]; removed: [string, string][] };
      /** The payee rules the write made or changed automatically (SPEC 4.12), by id, before and after (null where none). */
      rules: { id: string; before: FixtureRule | null; after: FixtureRule | null }[];
      /** The payment the write taught a payee (SPEC 4.24), before and after. */
      payments: { id: string; before: string | null; after: string | null }[];
    };
    /** A change names its own `month` only when it is not the step's (a hide's later months, kept in `laterAlloc`). */
    type AllocationStep = { kind: 'allocation'; isUndone: boolean; month: string; changes: { id: string; before: number; after: number; month?: string }[] };
    /** An allocation as an undo step reads and writes it: a hide's later month from `laterAlloc`, any other as kept. */
    const stepAllocIn = (leaf: SeedLeaf, month: string, own?: string) => (own && own !== month ? allocIn(leaf, own) : allocIn(leaf, month));
    const stepWrite = (leaf: SeedLeaf, month: string, own: string | undefined, to: number) => {
      if (!own || own === month) { writeAlloc(leaf, month, to); return; }
      // A later month's allocation is the leaf's own (the buffer's kept ones, or laterAlloc); December's Unallocated does not move.
      if (buffers.has(leaf.id)) {
        const byId = laterBufferAlloc.get(own) ?? new Map<string, number>();
        byId.set(leaf.id, to);
        laterBufferAlloc.set(own, byId);
        return;
      }
      const byMonth = laterAlloc.get(leaf.id) ?? new Map<string, number>();
      if (to === 0) byMonth.delete(own); else byMonth.set(own, to);
      laterAlloc.set(leaf.id, byMonth);
    };
    const steps = new Map<string, RegisterStep | AllocationStep>();
    const same = (a: unknown, b: unknown) => JSON.stringify(a) === JSON.stringify(b);
    /** Runs a register write and records what it changed as one step; a write that changed nothing records none. */
    const recordRegister = <T,>(work: () => T): { result: T; undoStepId: string | null } => {
      const before = new Map<string, Image>(txns.map((t) => [t.id, clone(t)]));
      const recBefore = new Map(accounts.map((a) => [a.id, a.lastReconciledAt]));
      const tombBefore = new Set(tombstones), impBefore = new Map(imported);
      const rulesBefore = new Map(payeeRules.map((r) => [r.id, { ...r }]));
      const paymentsBefore = new Map(payees.map((p) => [p.id, p.paymentAccountId ?? null]));
      stepAllocations = [];
      const result = work();
      const allocations = stepAllocations;
      stepAllocations = [];
      const after = new Map<string, Image>(txns.map((t) => [t.id, clone(t)]));
      const step: RegisterStep = {
        kind: 'register', isUndone: false, before: new Map(), after: new Map(), allocations,
        rec: accounts.filter((a) => recBefore.get(a.id) !== a.lastReconciledAt).map((a) => ({ accountId: a.id, before: recBefore.get(a.id) ?? null, after: a.lastReconciledAt })),
        tombstones: { added: [...tombstones].filter((x) => !tombBefore.has(x)), removed: [...tombBefore].filter((x) => !tombstones.has(x)) },
        imported: { added: [...imported].filter(([k, v]) => impBefore.get(k) !== v), removed: [...impBefore].filter(([k, v]) => imported.get(k) !== v) },
        rules: [...new Set([...rulesBefore.keys(), ...payeeRules.map((r) => r.id)])]
          .map((ruleId) => ({ id: ruleId, before: rulesBefore.get(ruleId) ?? null, after: (() => { const r = payeeRules.find((x) => x.id === ruleId); return r ? { ...r } : null; })() }))
          .filter((r) => !same(r.before, r.after)),
        payments: payees.map((p) => ({ id: p.id, before: paymentsBefore.get(p.id) ?? null, after: p.paymentAccountId ?? null })).filter((p) => p.before !== p.after),
      };
      for (const id of new Set([...before.keys(), ...after.keys()])) {
        const b = before.get(id) ?? null, a = after.get(id) ?? null;
        if (!same(b, a)) { step.before.set(id, b); step.after.set(id, a); }
      }
      if (!step.before.size && !step.rec.length) return { result, undoStepId: null };
      const undoStepId = newId('undo');
      steps.set(undoStepId, step);
      return { result, undoStepId };
    };
    // ---------- past months' allocations follow a category change (owner, 5 December 2026; SPEC 4.4) ----------
    /**
     * Past months' allocations as moved with a category change, by leaf and month. The invented server shows no month before
     * December, so only undo and the moves list read them.
     */
    type PastChange = { id: string; month: string; before: number; after: number };
    const pastAlloc = new Map<string, Map<string, number>>();
    const pastAllocIn = (id: string, month: string) => pastAlloc.get(id)?.get(month) ?? 0;
    const writePastAlloc = (id: string, month: string, to: number) => {
      const byMonth = pastAlloc.get(id) ?? new Map<string, number>();
      if (to === 0) byMonth.delete(month); else byMonth.set(month, to);
      pastAlloc.set(id, byMonth);
    };
    /** What withMoves moved in the write recordRegister is running, for its step. */
    let stepAllocations: PastChange[] = [];
    type Plan = { moves: { id: string; month: string; change: number }[]; leftOut: string[] };
    /**
     * A row's money in a month before December, as the engine's effect table has it (CategoryChangeMoves.Plan): per account (and
     * transfer account), per category, '#income', '#uncat' (cash spending with none), '#pay' (a card leg of a transfer), and '#card'
     * when card spending lands on a category. Null for a row not in a past month.
     */
    type Effects = { month: string; accounts: Map<string, number>; byKey: Map<string, number>; card: Set<string> };
    const pastEffects = (t: SeedTransaction): Effects | null => {
      if (t.date.slice(0, 7) >= FIXTURE_MONTH) return null;
      const group = groupOf(t.accountId);
      const transfer = !!t.transferAccountId && !isLone(t);
      const accounts = new Map([[`${t.accountId}|${transfer ? t.transferAccountId : ''}`, t.amountCents]]);
      const byKey = new Map<string, number>(), card = new Set<string>();
      const add = (key: string, cents: number) => byKey.set(key, (byKey.get(key) ?? 0) + cents);
      if (t.isStartingBalance) return { month: t.date.slice(0, 7), accounts, byKey, card };
      if (transfer && group === 'credit') add('#pay', t.amountCents);
      const carries = transfer ? carriesEffect(group, t.transferAccountId ? groupOf(t.transferAccountId) : undefined) : group === 'cash' || group === 'credit';
      if (carries) {
        const pieces = t.splits.length ? t.splits.map((x) => [x.categoryId, false, x.amountCents] as const) : [[t.categoryId, t.isIncome, t.amountCents] as const];
        for (const [categoryId, income, cents] of pieces) {
          if (categoryId) { add(categoryId, cents); if (group === 'credit') card.add(categoryId); }
          else if (income) add('#income', cents);
          else if (group !== 'credit') add('#uncat', cents);
        }
      }
      return { month: t.date.slice(0, 7), accounts, byKey, card };
    };
    /** The whole transactions among images: a row with its other leg, as the server joins them. */
    const wholeOf = (images: Map<string, Image>) => {
      const key = new Map<string, string>();
      for (const [id, t] of images) {
        if (!t) continue;
        const leg = t.transferAccountId && !isLone(t) ? [...images.values()].find((o) => o && o.id !== t.id && !o.lone && o.accountId === t.transferAccountId
          && o.transferAccountId === t.accountId && o.date === t.date && o.amountCents === -t.amountCents) : undefined;
        key.set(id, leg ? [id, leg.id].sort().join('+') : id);
      }
      return key;
    };
    /**
     * CategoryChangeMoves.Plan as the invented server can: per whole transaction and past month, the same row with only its
     * categories changed (the same amount on each account, the same total on categories and income, the same Uncategorised and
     * card payment effects) proposes, per category, an allocation equal to the spending moved. The server keeps a month only when
     * the calculation proves it changes no figure; the invented server has no past-month figures to prove anything with, so it
     * leaves out, every time, any past month where card spending moves onto or off a category: the one shape where the server's
     * proof can fail (card overspending), treated as failing so a test of left-out months does not depend on today's figures.
     */
    const pastPlanOf = (before: Map<string, Image>, after: Map<string, Image>): Plan => {
      const keyBefore = wholeOf(before), keyAfter = wholeOf(after);
      const groups = new Map<string, { b: SeedTransaction[]; a: SeedTransaction[] }>();
      for (const [id, t] of before) if (t) { const k = keyBefore.get(id) ?? id; const g = groups.get(k) ?? { b: [], a: [] }; g.b.push(t); groups.set(k, g); }
      for (const [id, t] of after) if (t) { const k = keyAfter.get(id) ?? id; const g = groups.get(k) ?? { b: [], a: [] }; g.a.push(t); groups.set(k, g); }
      const byMonth = (rows: SeedTransaction[]) => {
        const out = new Map<string, Effects>();
        for (const t of rows) {
          const e = pastEffects(t);
          if (!e) continue;
          const m = out.get(e.month) ?? { month: e.month, accounts: new Map(), byKey: new Map(), card: new Set() };
          for (const [k, c] of e.accounts) m.accounts.set(k, (m.accounts.get(k) ?? 0) + c);
          for (const [k, c] of e.byKey) m.byKey.set(k, (m.byKey.get(k) ?? 0) + c);
          for (const c of e.card) m.card.add(c);
          out.set(e.month, m);
        }
        return out;
      };
      const same = (x: Map<string, number>, y: Map<string, number>) => {
        const keys = new Set([...x.keys(), ...y.keys()]);
        return [...keys].every((k) => (x.get(k) ?? 0) === (y.get(k) ?? 0));
      };
      const categorised = (m: Map<string, number>) => [...m].filter(([k]) => !k.startsWith('#') || k === '#income').reduce((sum, [, c]) => sum + c, 0);
      const sums = new Map<string, { id: string; month: string; change: number }>();
      const cardMoved = new Set<string>();
      for (const g of groups.values()) {
        const bm = byMonth(g.b), am = byMonth(g.a);
        for (const month of new Set([...bm.keys(), ...am.keys()])) {
          const b = bm.get(month), a = am.get(month);
          if (!b || !a || !same(b.accounts, a.accounts) || (b.byKey.get('#uncat') ?? 0) !== (a.byKey.get('#uncat') ?? 0)
            || (b.byKey.get('#pay') ?? 0) !== (a.byKey.get('#pay') ?? 0) || categorised(b.byKey) !== categorised(a.byKey)) continue;
          for (const key of new Set([...b.byKey.keys(), ...a.byKey.keys()])) {
            if (key.startsWith('#')) continue;
            const change = (b.byKey.get(key) ?? 0) - (a.byKey.get(key) ?? 0);
            if (!change) continue;
            const at = `${month}|${key}`;
            sums.set(at, { id: key, month, change: (sums.get(at)?.change ?? 0) + change });
            if (b.card.has(key) || a.card.has(key)) cardMoved.add(at);
          }
        }
      }
      const proposed = [...sums.values()].filter((m) => m.change);
      const leftOut = [...new Set(proposed.filter((m) => cardMoved.has(`${m.month}|${m.id}`)).map((m) => m.month))].sort();
      return {
        moves: proposed.filter((m) => !leftOut.includes(m.month)).sort((x, y) => x.month.localeCompare(y.month) || x.id.localeCompare(y.id)),
        leftOut,
      };
    };
    /** The preview's answer (AllocationMovesView): per month, oldest first, taken before given, then by name; and the months left out. */
    const movesView = ({ moves, leftOut }: Plan): AllocationMoves => ({
      months: [...new Set(moves.map((m) => m.month))].map((month) => ({
        month,
        changes: moves.filter((m) => m.month === month).map((m) => ({ categoryId: m.id, name: leafById(m.id)?.name ?? '', changeCents: m.change }))
          .sort((x, y) => Number(x.changeCents > 0) - Number(y.changeCents > 0) || x.name.localeCompare(y.name, 'en', { sensitivity: 'base' })),
      })),
      // CategoryChangeAllocations.LeftOutWords.
      leftOut: leftOut.map((month) => ({ month, words: `${monthTitle(month)}'s allocations were left where they were: moving them would change other figures there, such as what a card payment holds.` })),
    });
    /**
     * With moveAllocations (SPEC 4.4): runs the write, then, for true, moves past months' allocations by what it changed, writes the
     * moves list and leaves them for recordRegister's one step; for true or false, answers what it applied (`allocationMoves`).
     * Without it, the write alone.
     */
    const withMoves = <T extends object,>(move: boolean | undefined, work: () => T): T => {
      if (move === undefined) return work();
      const before = new Map<string, Image>(txns.map((t) => [t.id, clone(t)]));
      const worked = work();
      const plan = pastPlanOf(before, new Map<string, Image>(txns.map((t) => [t.id, clone(t)])));
      // What this write applied, from its own plan (no months for No): the answer the client words its toast from.
      const result = { ...worked, allocationMoves: movesView(move ? plan : { moves: [], leftOut: plan.leftOut }) };
      if (!move) return result;
      const changes = plan.moves.map((m) => ({ id: m.id, month: m.month, before: pastAllocIn(m.id, m.month), after: pastAllocIn(m.id, m.month) + m.change }));
      for (const c of changes) writePastAlloc(c.id, c.month, c.after);
      // The moves list names the one category on the other side in that month, when there is exactly one (AllocationLog).
      const at = fixtureNow().toISOString();
      for (const c of changes) {
        const others = [...new Set(changes.filter((o) => o.month === c.month && o.id !== c.id && Math.sign(o.after - o.before) !== Math.sign(c.after - c.before)).map((o) => o.id))];
        moveLog.push({ id: newId('mv'), month: c.month, categoryId: c.id, at, kind: 'movedWithSpending', before: c.before, after: c.after, other: others.length === 1 ? others[0] ?? null : null });
      }
      stepAllocations = changes;
      return result;
    };
    /**
     * The previews (SPEC 4.4): the write's own work, then everything it changed put back (rows, payees, the step
     * it recorded, the moves list), answering what it would move, or the write's own refusal.
     */
    /**
     * A tick, or bulk clear or unclear, never moves allocations (SPEC 4.4; owner to confirm): when it changed a past row's category
     * in a way that would have moved any (a loan payment given its payment category), its answer says they stayed where they were.
     */
    const withStayed = <T extends object>(check: boolean, work: () => T): T => {
      if (!check) return work();
      const before = new Map<string, Image>(txns.map((t) => [t.id, clone(t)]));
      const result = work();
      const plan = pastPlanOf(before, new Map<string, Image>(txns.map((t) => [t.id, clone(t)])));
      return { ...result, allocationsStayed: plan.moves.length > 0 || plan.leftOut.length > 0 };
    };
    const previewMoves = (write: () => unknown): AllocationMoves => {
      const keptTxns = txns.map(clone), keptPayees = clone(payees), keptSteps = new Set(steps.keys()), keptLog = moveLog.length;
      const before = new Map<string, Image>(txns.map((t) => [t.id, clone(t)]));
      try {
        write();
        return movesView(pastPlanOf(before, new Map<string, Image>(txns.map((t) => [t.id, clone(t)]))));
      } finally {
        txns = keptTxns; payees = keptPayees; moveLog.length = keptLog;
        for (const id of [...steps.keys()]) if (!keptSteps.has(id)) steps.delete(id);
      }
    };
    /**
     * The moves list (SPEC 4.6, "Changes this month"), as the server keeps it: one row per allocation a write changed, in the
     * order written, newest last. Written by the four allocation writes and by undo and redo of an allocation step.
     */
    type MoveRow = { id: string; month: string; categoryId: string; at: string; kind: AllocationChangeKind; before: number; after: number; other: string | null };
    const moveLog: MoveRow[] = [];
    // Rows a test seeds (FixtureOptions.seededMoves), oldest first, as if set by hand.
    for (const m of options.seededMoves ?? []) {
      if (m.budgetId === budgetId) moveLog.push({ id: newId('mv'), month: m.month, categoryId: m.categoryId, at: fixtureNow().toISOString(), kind: 'set', before: m.before, after: m.after, other: null });
    }
    const logMoves = (month: string, changes: AllocationStep['changes'], describe: (c: AllocationStep['changes'][number]) => { kind: AllocationChangeKind; other: string | null }) => {
      const at = fixtureNow().toISOString();
      for (const c of changes.filter((x) => x.before !== x.after)) {
        const { kind, other } = describe(c);
        moveLog.push({ id: newId('mv'), month: c.month ?? month, categoryId: c.id, at, kind, before: c.before, after: c.after, other });
      }
    };
    const recordAllocation = (month: string, changes: AllocationStep['changes'],
      describe: (c: AllocationStep['changes'][number]) => { kind: AllocationChangeKind; other: string | null }): string | null => {
      const real = changes.filter((c) => c.before !== c.after);
      if (!real.length) return null;
      logMoves(month, real, describe);
      const undoStepId = newId('undo');
      steps.set(undoStepId, { kind: 'allocation', isUndone: false, month, changes: real });
      return undoStepId;
    };
    const stepView = (id: string, s: RegisterStep | AllocationStep): UndoResult => ({
      id, kind: s.kind, isUndone: s.isUndone,
      transactionIds: s.kind === 'register' ? [...(s.isUndone ? s.before : s.after)].filter(([, t]) => t).map(([txId]) => txId) : [],
      months: s.kind === 'allocation' ? [...new Set([s.month, ...s.changes.map((c) => c.month ?? s.month)])].sort() : [...new Set(s.allocations.map((c) => c.month))].sort(),
    });
    const UNDO_GONE = 'This can no longer be undone.';
    const doneWord = (d: 'undo' | 'redo') => (d === 'undo' ? 'undone' : 'redone');
    const undoGone = () => new ApiError(404, UNDO_GONE, null, 'undo_step_gone');
    const undoStale = (d: 'undo' | 'redo', detail?: string) =>
      new ApiError(409, detail ?? `This was changed afterwards, so it cannot be ${doneWord(d)}.`, null, 'undo_stale');
    const undoRefused = (d: 'undo' | 'redo', reason: string) => new ApiError(409, `This cannot be ${doneWord(d)}: ${reason}`, null, 'undo_refused');
    const GONE_REASON = 'something it used has since been deleted.';
    /** A refusal a test asked for, in the words the server gives it; 'no-answer' stands for a request that never came back. */
    const forcedUndo = (d: 'undo' | 'redo'): ApiError | TypeError | null => {
      const forced = options.undoAnswers?.shift();
      switch (forced) {
        case 'undo_step_gone': return undoGone();
        case 'undo_stale': return undoStale(d);
        case 'undo_refused': return undoRefused(d, GONE_REASON);
        case 'conflict': return new ApiError(409, 'This change clashed with another change saved at the same time. Nothing was saved; try again.');
        case 'no-answer': return new TypeError('Failed to fetch');
        default: return null;
      }
    };
    const applyStep = (id: string, d: 'undo' | 'redo'): UndoResult => {
      const s = steps.get(id);
      if (!s) throw undoGone();
      const toUndone = d === 'undo';
      if (s.isUndone === toUndone) return stepView(id, s);
      if (s.kind === 'allocation') {
        for (const c of s.changes) {
          const leaf = leafById(c.id);
          if (!leaf) throw undoRefused(d, GONE_REASON);
          if (stepAllocIn(leaf, s.month, c.month) !== (toUndone ? c.after : c.before)) throw undoStale(d);
        }
        for (const c of s.changes) {
          const leaf = leafById(c.id);
          if (leaf) stepWrite(leaf, s.month, c.month, toUndone ? c.before : c.after);
        }
        // The step's own entries, reversed for an undo; only when the step changes state, so a repeat adds none.
        logMoves(s.month, s.changes.map((c) => (toUndone ? { id: c.id, before: c.after, after: c.before, month: c.month } : c)),
          () => ({ kind: toUndone ? 'undone' : 'redone', other: null }));
      } else {
        const expected = toUndone ? s.after : s.before, target = toUndone ? s.before : s.after;
        for (const [txId, image] of expected) if (!same(txns.find((t) => t.id === txId) ?? null, image)) throw undoStale(d);
        for (const r of s.rec) {
          const a = seedAccount(r.accountId);
          if (a.lastReconciledAt !== (toUndone ? r.after : r.before)) throw undoStale(d, `${a.name} has been reconciled again since, so this cannot be ${doneWord(d)}.`);
        }
        for (const c of s.allocations) if (pastAllocIn(c.id, c.month) !== (toUndone ? c.after : c.before)) throw undoStale(d);
        // The rules as the step expects them; a rule put back must not clash with one given its kind and text since (UndoService).
        for (const r of s.rules) if (!same(payeeRules.find((x) => x.id === r.id) ?? null, toUndone ? r.after : r.before)) throw undoStale(d);
        for (const r of s.rules) {
          const target = toUndone ? r.before : r.after;
          if (!target) continue;
          if (!payees.some((p) => p.id === target.payeeId)) throw undoRefused(d, GONE_REASON);
          if (payeeRules.some((x) => !s.rules.some((y) => y.id === x.id) && x.kind === target.kind && normName(x.text) === normName(target.text))) throw undoStale(d);
        }
        for (const r of s.payments) {
          const p = payees.find((x) => x.id === r.id);
          if (!p) throw undoRefused(d, GONE_REASON);
          if ((p.paymentAccountId ?? null) !== (toUndone ? r.after : r.before)) throw undoStale(d);
        }
        for (const image of [...s.before.values(), ...s.after.values()]) {
          if (!image) continue;
          const a = accounts.find((x) => x.id === image.accountId);
          if (!a) throw undoRefused(d, GONE_REASON);
          if (a.isClosed) throw undoRefused(d, `${a.name} is closed. Reopen it first.`);
        }
        for (const [txId, image] of target) {
          const at = txns.findIndex((t) => t.id === txId);
          if (!image) txns = txns.filter((t) => t.id !== txId);
          else if (at >= 0) txns[at] = clone(image);
          else txns.push(clone(image));
        }
        for (const r of s.rec) seedAccount(r.accountId).lastReconciledAt = toUndone ? r.before : r.after;
        for (const r of s.rules) {
          const target = toUndone ? r.before : r.after;
          payeeRules = payeeRules.filter((x) => x.id !== r.id);
          if (target) payeeRules.push({ ...target });
        }
        for (const r of s.payments) { const p = payees.find((x) => x.id === r.id); if (p) p.paymentAccountId = toUndone ? r.before : r.after; }
        for (const c of s.allocations) writePastAlloc(c.id, c.month, toUndone ? c.before : c.after);
        logMoves('', s.allocations.map((c) => (toUndone ? { id: c.id, before: c.after, after: c.before, month: c.month } : { id: c.id, before: c.before, after: c.after, month: c.month })),
          () => ({ kind: toUndone ? 'undone' : 'redone', other: null }));
        const [addT, removeT] = toUndone ? [s.tombstones.removed, s.tombstones.added] : [s.tombstones.added, s.tombstones.removed];
        for (const x of removeT) tombstones.delete(x);
        for (const x of addT) tombstones.add(x);
        const [addI, removeI] = toUndone ? [s.imported.removed, s.imported.added] : [s.imported.added, s.imported.removed];
        for (const [k] of removeI) imported.delete(k);
        for (const [k, v] of addI) imported.set(k, v);
      }
      s.isUndone = toUndone;
      return stepView(id, s);
    };
    const undoEndpoint = (id: string, d: 'undo' | 'redo'): Promise<UndoResult> => {
      const forced = forcedUndo(d);
      if (forced instanceof TypeError) return new Promise((_, reject) => setTimeout(() => reject(forced), 60));
      return requireSignIn(() => {
        if (forced) throw forced;
        return applyStep(id, d);
      });
    };

    // ---------- a category's need (SPEC 4.9, "A category's need"): ./needs.ts ----------
    const needs = needEndpoints({
      budgetId, today: FIXTURE_TODAY, newId: () => newId('si'),
      category: (id) => { const f = findCat(id); return f && { name: f.c.name, kind: f.c.leaf?.kind ?? 'normal', hasItems: !!f.c.items?.length }; },
      isBuffer: (id) => buffers.has(id),
      priorityOf,
      setPriority: (id, p) => { priorities.set(id, p); },
      amountNeed: (id) => {
        const n = leafById(id)?.need;
        if (!n || n.kind === 'bill') return null;
        const amountCents = n.kind === 'weekly' ? n.perWeek : n.kind === 'fortnightly' ? n.perFortnight : n.perMonth;
        return { kind: n.kind, amountCents, mode: n.mode ?? 'topUp' };
      },
      setAmountNeed: (id, n) => {
        const leaf = leafById(id);
        if (!leaf) return;
        leaf.need = n === null ? null
          : n.kind === 'weekly' ? { kind: 'weekly', perWeek: n.amountCents, mode: n.mode }
          : n.kind === 'fortnightly' ? { kind: 'fortnightly', perFortnight: n.amountCents, mode: n.mode }
          : { kind: 'monthly', perMonth: n.amountCents, mode: n.mode };
        if (n !== null || leaf.need === null) {
          leaf.monthNeed = n === null ? leaf.monthNeed
            : n.kind === 'weekly' ? n.amountCents * FIXTURE_WEEKS_IN_MONTH
            : n.kind === 'fortnightly' ? fortnightMonthFigure(n.amountCents, FIXTURE_WEEKS_IN_MONTH)
            : n.amountCents;
        }
      },
      bill: (id) => scheduled.find((s) => s.kind === 'bill' && s.categoryId === id),
      setBill: (id, bill) => {
        scheduled = scheduled.filter((s) => !(s.kind === 'bill' && s.categoryId === id));
        if (bill) scheduled.push(bill);
        // A category with no need asks for nothing.
        const leaf = leafById(id);
        if (leaf && !bill && !leaf.need) leaf.monthNeed = 0;
      },
      loanOf: (id) => {
        const a = accounts.find((x) => x.paymentCategoryId === id && x.group === 'loan');
        return a?.loan ? { repaymentCents: a.loan.repaymentCents, frequency: a.loan.frequency } : null;
      },
    });

    // ---------- a loan's repayment need (LoanRepaymentBill) ----------
    const repaymentOf = (categoryId: string | null) =>
      categoryId ? scheduled.find((s) => s.kind === 'bill' && s.categoryId === categoryId) : undefined;
    /** The need by a date the category shows (a weekly, fortnightly or monthly need wins, as OneNeed.ShownByCategory). */
    const shownRepaymentOf = (categoryId: string | null) => {
      const leaf = categoryId ? leafById(categoryId) : undefined;
      return leaf?.need && leaf.need.kind !== 'bill' ? undefined : repaymentOf(categoryId);
    };
    /** As LoanRepaymentBill.NextDueOf: the need's first date on or after today and its start, on or off; null when none is left. */
    const nextDateOf = (bill: ScheduledItem) => datesFrom(bill, FIXTURE_TODAY, 1)[0] ?? null;
    /** The loan's next repayment (AccountService): the shown need by a date's next date, else the date on the terms. */
    const loanNextDue = (categoryId: string | null, loan: SeedLoan) => {
      const bill = shownRepaymentOf(categoryId);
      return bill ? nextDateOf(bill) : loan.ownNextDue;
    };
    /** As OneNeed.KeepOneLoanDate: a shown need by a date holds the date; one no longer shown hands its next date to the terms. */
    const keepOneLoanDate = (loan: SeedLoan, shownAfter: boolean, shownBefore: ScheduledItem | undefined) => {
      if (shownAfter) loan.ownNextDue = null;
      else if (shownBefore) loan.ownNextDue = nextDateOf(shownBefore);
    };
    /**
     * As OneNeed.HoldLoanDateAsync and SettleAsync: what each category shows before a write (a copy, since writes change the
     * stored item in place), and the returned settle, run after the write, hands the loan's date over.
     */
    const holdLoanDate = (...ids: (string | null | undefined)[]) => {
      const before = new Map<string, ScheduledItem | undefined>();
      for (const id of ids) {
        if (!id || before.has(id)) continue;
        const shown = shownRepaymentOf(id);
        before.set(id, shown && { ...shown, schedule: { ...shown.schedule } });
      }
      return () => {
        for (const [id, shown] of before) {
          const loan = accounts.find((x) => x.paymentCategoryId === id && x.group === 'loan')?.loan;
          if (loan) keepOneLoanDate(loan, !!shownRepaymentOf(id), shown);
        }
      };
    };
    /** The schedule the terms give: monthly on the start date's day, or every one or two weeks from it. */
    const loanSchedule = (frequency: LoanFrequency, start: string): Schedule => frequency === 'monthly'
      ? { pattern: 'monthlyOnDay', anchor: null, everyN: 1, dayOfMonth: Number(start.slice(8, 10)), secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' }
      : { pattern: 'everyNWeeks', anchor: start, everyN: frequency === 'weekly' ? 1 : 2, dayOfMonth: null, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' };
    /** True while the need still has the plain schedule of the frequency, counted so its start date is one of its dates. */
    const isPlainScheduleOf = (bill: ScheduledItem, frequency: LoanFrequency) => {
      const s = bill.schedule;
      if ((s.offsetDays ?? 0) !== 0 || (s.weekendRule ?? 'none') !== 'none' || !isOccurrence(bill, bill.startDate)) return false;
      return frequency === 'monthly'
        ? s.pattern === 'monthlyOnDay' && (s.everyN ?? 1) === 1
        : s.pattern === 'everyNWeeks' && s.everyN === (frequency === 'weekly' ? 1 : 2);
    };
    /** Moves a start date that has passed to the need's first date on or after today; its pattern stays. */
    const startNoEarlierThanToday = (bill: ScheduledItem) => {
      if (bill.startDate >= FIXTURE_TODAY) return;
      bill.startDate = datesFrom(bill, FIXTURE_TODAY, 1)[0] ?? bill.startDate;
    };
    /** The terms' schedule from a start date (the fixtures have no backfill, so nothing is rolled forward). */
    const applyLoanSchedule = (bill: ScheduledItem, frequency: LoanFrequency, start: string) => {
      bill.startDate = start;
      bill.schedule = loanSchedule(frequency, start);
    };
    /**
     * The need's next due date and the viewed month's Needed. The date is its first on or after today and its start, through
     * its weekend rule and offset (datesFrom, as ScheduledRules.NextDue). Top up asks for each repayment in the month; a
     * need the owner set aside keeps its figure; off asks nothing.
     */
    const settleRepayment = (bill: ScheduledItem) => {
      bill.nextDue = bill.isActive ? datesFrom(bill, FIXTURE_TODAY, 1)[0] ?? null : null;
      const leaf = bill.categoryId ? leafById(bill.categoryId) : undefined;
      if (!leaf) return;
      if (!bill.isActive) leaf.monthNeed = 0;
      else if (bill.mode !== 'setAside') leaf.monthNeed = bill.amountCents * occurrences(bill).filter((d) => toIso(d).startsWith(FIXTURE_MONTH)).length;
    };
    /**
     * As LoanRepaymentBill.SyncAsync: the need is the only holder of the loan's schedule, and `nextDue` is a date sent
     * with this write (a loan's first terms, or the owner moving the next repayment). No need creates one from the terms
     * and that date; a weekly, fortnightly or monthly need the owner gave wins and nothing is done; an existing need's
     * schedule follows only while it is still the plain schedule of the old frequency and the terms really changed (a new
     * frequency, or a date that is not one of its own), repeating from the date sent or else the date the account reports;
     * its amount follows only while it still equals the old repayment (not when the frequency changed under a schedule
     * that stayed put). With no need by a date shown, the terms hold the date, so a date sent is stored on them.
     */
    const syncRepayment = (a: SeedAccount, before: SeedLoan | null, now: SeedLoan, nextDue: string | undefined) => {
      const holdOnTerms = () => { if (nextDue) now.ownNextDue = nextDue; };
      if (!a.paymentCategoryId) return holdOnTerms();
      const leaf = leafById(a.paymentCategoryId);
      if (leaf?.need && leaf.need.kind !== 'bill') return holdOnTerms();
      const bill = repaymentOf(a.paymentCategoryId);
      if (!bill) {
        // Made only with the loan's first terms: a loan with terms and no need had it deleted, and that sticks (owner,
        // 3 December 2026).
        if (before || !nextDue) return holdOnTerms();
        const created: ScheduledItem = {
          // Stored under the account's name only because the field needs a value: a need by a date is named after its category.
          id: newId('si'), budgetId, kind: 'bill', name: a.name, amountCents: now.repaymentCents, categoryId: a.paymentCategoryId,
          startDate: nextDue, schedule: loanSchedule(now.frequency, nextDue), isActive: !a.isClosed, mode: 'topUp', nextDue: null,
        };
        scheduled.push(created);
        settleRepayment(created);
        keepOneLoanDate(now, true, undefined);
        return;
      }
      keepOneLoanDate(now, true, undefined);
      if (!before) return;
      const sameSchedule = now.frequency === before.frequency && (!nextDue || isOccurrence(bill, nextDue));
      const scheduleFollows = !sameSchedule && isPlainScheduleOf(bill, before.frequency);
      if (bill.amountCents === before.repaymentCents && (scheduleFollows || now.frequency === before.frequency)) bill.amountCents = now.repaymentCents;
      if (scheduleFollows) {
        const from = nextDue ?? nextDateOf(bill);
        applyLoanSchedule(bill, now.frequency, from ?? bill.startDate);
        if (!from) startNoEarlierThanToday(bill);
      }
      settleRepayment(bill);
    };
    /** The stored terms from a request, keeping the date the terms hold (syncRepayment decides where a sent date goes). */
    const loanFrom = (t: LoanTermsRequest, ownNextDue: string | null): SeedLoan =>
      ({ rateBasisPoints: t.rateBasisPoints ?? null, repaymentCents: t.repaymentCents, frequency: t.frequency, offsetAccountId: t.offsetAccountId, ownNextDue });
    /** A card's or loan's payment category kind, as PaymentCategories.KindFor; none for cash or tracking. */
    const paymentKindFor = (group: string) => (group === 'credit' ? 'cardPayment' : group === 'loan' ? 'loanPayment' : null);
    /** As PaymentCategories.CreateForAsync: the account's payment category, under its name, in the debt group. */
    /**
     * As BudgetService.RequireInSightToReceive (SPEC 4.6): a PUT that raises, a move into or funding a period of a hidden
     * card's or loan's payment category is refused in the server's words; taking money out of it never is.
     */
    const refuseIntoHiddenPayment = (leaf: SeedLeaf) => {
      if (leaf.kind !== 'normal' && hidden.has(leaf.id)) throw new ApiError(409, `${leaf.name} is hidden. Show it before putting money into it.`);
    };
    const addPaymentCategory = (name: string, group: string): string => {
      const id = newId('cat');
      const home = paymentGroup(group === 'credit' ? 'cardPayments' : 'loanPayments');
      orders.set(id, nextOrder(home.categories));
      home.categories.push({ id, name, leaf: {
        id, name, kind: group === 'credit' ? 'cardPayment' : 'loanPayment', need: null, monthNeed: 0, allocated: 0, spent: 0, available: 0, cover: 0,
      } });
      return id;
    };
    /** As LoanRepaymentBill.SetActiveAsync: off on close; on at reopen, never asking for the time it was closed. */
    const setRepaymentActive = (a: SeedAccount, active: boolean) => {
      const bill = a.group === 'loan' ? repaymentOf(a.paymentCategoryId) : undefined;
      if (!bill) return;
      bill.isActive = active;
      if (active) startNoEarlierThanToday(bill);
      settleRepayment(bill);
    };

    /** PATCH /transactions/{id}, the endpoint's own work: the previews (SPEC 4.4) run it too. */
    /**
     * As TransactionWriter.MakePayeeRuleAsync (SPEC 4.12, "Made automatically"): the rule equals the provisional payee's name, pointing
     * to the new payee (one with that kind and text is changed), and every other waiting row of the provisional payee moved there,
     * taking the new payee's category if it has no budget effect of its own.
     */
    const makePayeeRule = (row: SeedTransaction, fromId: string, toId: string): RuleMade | null => {
      const from = payees.find((p) => p.id === fromId), to = payees.find((p) => p.id === toId);
      if (!from?.provisional || !to) return null;
      let rule = payeeRules.find((r) => r.kind === 'equals' && normName(r.text) === normName(from.name));
      if (rule) Object.assign(rule, { text: from.name, payeeId: to.id });
      else payeeRules.push(rule = { id: newId('pr'), kind: 'equals', text: from.name, payeeId: to.id });
      let moved = 0;
      for (const t of txns) {
        if (t === row || t.payeeId !== from.id || !t.needsApproval || accounts.find((a) => a.id === t.accountId)?.isClosed) continue;
        t.payeeId = to.id; t.payeeName = to.name; moved++;
        // The edit's own row counts as the payee's most recent use, as on the server.
        giveMovedPayeeCategory(t, row);
      }
      return { kind: rule.kind, text: rule.text, payeeName: to.name, moved };
    };
    const updateNow = (id: string, body: UpdateTransactionRequest): Transaction & { undoStepId: string | null; approvedNow: boolean | null; ruleMade: RuleMade | null; paymentLearned: PaymentLearned | null } => {
        // As the server's PATCH answer: true when approveIfReady approved the row, false when it was sent and did not, null otherwise.
        let approvedNow: boolean | null = null;
        let ruleMade: RuleMade | null = null;
        let paymentLearned: PaymentLearned | null = null;
        // A row Unlock and save unlocked before its edit: put back as it was if the edit is refused (one write, as on the server).
        let unlockedForEdit: SeedTransaction | null = null;
        try {
        const { result, undoStepId } = recordRegister(() => withMoves((body as EditTransactionRequest).moveAllocations, (): Transaction => {
        const t = findTx(id);
        // As TransactionWriter.UpdateAsync: unlock is read first, on its own, before any other field is looked at. A key
        // left undefined is not sent (JSON drops it), so it is dropped here too before anything reads the body.
        if ('unlock' in body && (body as { unlock?: unknown }).unlock === undefined) delete (body as { unlock?: unknown }).unlock;
        if ('unlock' in body && (body as { unlock?: unknown }).unlock !== true) throw new ApiError(400, 'unlock can only be true.');
        if ('approveIfReady' in body && body.approveIfReady && ('state' in body || 'cleared' in body)) {
          throw new ApiError(400, 'Send approveIfReady without cleared or state: it decides the state itself.');
        }
        // As TransactionWriter.UpdateAsync: unlock alone unlocks; with other fields (Unlock and save, owner 8 December 2026) the row
        // is unlocked and the edit applied in the same write, a refusal leaving it reconciled (the whole write is undone below).
        const fields = Object.keys(body).filter((k) => k !== 'unlock' && (body as Record<string, unknown>)[k] !== undefined);
        const unlocks = 'unlock' in body && t.state === 'reconciled';
        if (t.state === 'reconciled' && !('unlock' in body)) {
          // As ReconciledLock.RequireForEdit: a reconciled row takes a change to its category, income or its lines' categories only.
          const changed = lockedFieldsChanged(t, body);
          // Mark not cleared alone asks in its own words (ReconciledLock.UnclearWords).
          if (changed.length) throw new ApiError(409, changed.length === 1 && changed[0] === 'cleared state' && ('state' in body ? body.state === 'uncleared' : !(body as { cleared?: boolean }).cleared)
            ? RECONCILED_TEXT.unclear(t.payeeName) : reconciledSaveWords(t.payeeName, changed), null, 'reconciled_locked');
        }
        if (unlocks) { setState(t, 'cleared'); if (fields.length) unlockedForEdit = t; }
        if ('unlock' in body && !fields.length) {
          // Unlocked above; nothing else to do.
        } else if ('state' in body) {
          // The state asked for is judged with the stored other leg, as for any other edit, by the shape rule on the stored
          // row (TransactionShape), never by the flag: a plain tracking row needs a category to clear.
          // A tick is a hand write: a loan payment takes its payment category first (TransactionWriter.EditAsync). The fixture
          // gives it before the check, which then judges it; nothing else the check refuses can stop a loan payment.
          giveLoanPaymentCategory(t);
          refuseUncategorised(t, body.state, t.transferAccountId ? otherLeg(t) : undefined, storedShapeHasCategory(t));
          if (body.state !== 'uncleared' && t.needsApproval) confirmPayee(t.payeeId);
          setState(t, body.state);
        } else {
          // What the row would be, worked out as the server's PATCH does (TransactionWriter.EditAsync), checked before
          // anything changes. A stored transfer's category or income may sit on either leg, as the server drafts it.
          const pair = t.transferAccountId ? otherLeg(t) : undefined;
          // As TransactionWriter.EditAsync (owner, 5 December 2026): unless the body names the transfer itself, a lone leg stays lone,
          // judged as the ordinary row it is; a category, income or splits are simply its own.
          const lone = isLone(t), named = body.transferAccountId !== undefined;
          const keepsLone = lone && !named;
          const transferAccountId = named ? body.transferAccountId ?? null : lone ? null : t.transferAccountId;
          let categoryId = body.categoryId !== undefined ? body.categoryId : t.categoryId ?? pair?.categoryId ?? null;
          let isIncome = t.isIncome || (pair?.isIncome ?? false);
          if (body.categoryId && body.isIncome === undefined) isIncome = false;
          if (body.isIncome !== undefined) { isIncome = body.isIncome; if (isIncome && body.categoryId === undefined) categoryId = null; }
          const to = transferTarget(t.accountId, transferAccountId, lone ? null : t.transferAccountId);
          // As TransactionWriter.EditAsync: any hand write to a loan payment gives it the loan's payment category, unless the
          // body names a category or income itself (which the check then judges).
          const rule = body.categoryId === undefined && body.isIncome !== true ? loanPaymentOnWrite(t.accountId, to?.id, t) : null;
          if (rule?.gives) { categoryId = rule.payment; isIncome = false; }
          const splits = body.splits ?? t.splits;
          checkSplits({ accountId: t.accountId, transferAccountId, amountCents: body.amountCents ?? t.amountCents, categoryId, isIncome, splits });
          checkCategoryAndIncome(t.accountId, to, categoryId, isIncome, t);
          // A hand edit never leaves a cleared row without a category, unless it is a system row or a plain row on a
          // loan (TransactionShape).
          const hasCategory = shapeHasCategory(t.accountId, to, categoryId, isIncome, splits.length);
          const keptLeg = to && pair && pair.accountId === to.id ? pair : undefined;
          // The state the edit asks for (cleared), and Save on a row waiting for approval clearing it when the edited row may
          // then be cleared (TransactionWriter.EditAsync: MayClearAsync), both before the check, which judges that state.
          const cleared = (body as { cleared?: boolean }).cleared;
          let state: TransactionState = cleared === undefined ? t.state : cleared ? 'cleared' : 'uncleared';
          if ('approveIfReady' in body && body.approveIfReady) {
            approvedNow = false;
            if (t.needsApproval && state === 'uncleared' && (hasCategory || t.isStartingBalance || t.isBalancing)) { state = 'cleared'; approvedNow = true; }
          }
          refuseUncategorised(t, state, keptLeg, hasCategory);
          // The other leg stays only while the transfer stays with the same account; a leg that goes is deleted as a
          // person's delete (with its tombstone). A reconciled leg refuses being removed, and refuses any change to its
          // date, amount, category or income (ApplyOtherLegAsync).
          const keep = to && pair && pair.accountId === to.id ? pair : undefined;
          const rowCarries = to ? carriesEffect(groupOf(t.accountId), to.group) : true;
          const newAmount = body.amountCents ?? t.amountCents;
          // A reconciled kept leg takes a change to the transfer's category or income only.
          const legLocked = keep && (keep.date !== (body.date ?? t.date) || keep.amountCents !== -newAmount);
          if ((pair && !keep && pair.state === 'reconciled') || (legLocked && keep.state === 'reconciled')) {
            throw new ApiError(409, 'The other side of this transfer is reconciled. Unlock it before changing the transfer.');
          }
          if (pair && !keep && isFedRow(pair.id)) {
            // As TransactionWriter.KeepBankLegAsync (SPEC 4.24): the bank's own row stays, plain and waiting, named as the bank named it.
            const m = pair.match;
            delete pair.match;
            Object.assign(pair, { transferAccountId: null, categoryId: null, isIncome: false, state: 'uncleared', needsApproval: true });
            if (m) {
              pair.memo = m.memo;
              const rule = m.payeeName ? matchRule(m.payeeName) : undefined;
              let p = rule ? payees.find((x) => x.id === rule.payeeId) : m.payeeName ? payeeFor(m.payeeName) : undefined;
              if (!p && m.payeeName) { p = rememberPayee(m.payeeName); p.provisional = true; }
              pair.payeeId = p?.id ?? null; pair.payeeName = p?.name ?? null;
            }
          } else if (pair && !keep) {
            for (const [importId, txId] of imported) if (txId === pair.id) { tombstones.add(`${pair.accountId}|${importId}`); imported.delete(importId); }
            txns = txns.filter((x) => x !== pair);
          }
          if (body.date !== undefined) t.date = body.date;
          if (body.amountCents !== undefined) t.amountCents = body.amountCents;
          if (body.memo !== undefined) t.memo = body.memo;
          // Approving the row confirms the payee it names once the edit is applied (TransactionWriter.ApplyAsync).
          const approves = t.needsApproval && state !== 'uncleared';
          // A payee rule may follow a change of payee on a waiting bank feed row, judged on the row as stored (SPEC 4.12).
          const waitingFeedPayee = 'payeeName' in body && t.needsApproval && isFedRow(t.id) ? t.payeeId : null;
          // As TransactionWriter.LearnPaymentAsync (SPEC 4.24): a waiting bank row made a payment teaches its provisional payee.
          const paying = t.needsApproval && isFedRow(t.id) && !t.transferAccountId && groupOf(t.accountId) === 'cash' && newAmount < 0 && to && isPayable(to)
            ? payees.find((x) => x.id === t.payeeId && x.provisional) : undefined;
          if (paying && to) { paying.paymentAccountId = to.id; paying.provisional = false; paymentLearned = { payeeName: paying.name, accountName: to.name }; }
          setState(t, state);
          t.categoryId = categoryId;
          t.isIncome = isIncome;
          t.transferAccountId = keepsLone ? t.transferAccountId : to?.id ?? null;
          t.lone = keepsLone;
          // A transfer has no payee; nor does a lone leg kept lone, whose Payee text is ignored as a transfer's is.
          const payeeName = keepsLone ? undefined : to ? null : body.payeeName;
          if (to) {
            // A transfer has no payee. Its category or income sits on the leg that carries the budget effect: this row
            // unless it is the non-cash side of a cash transfer with a loan or tracking account.
            const leg = keep ?? { ...blankTx(to.id, t.date, -t.amountCents), state: 'uncleared' as const };
            if (!keep) txns.push(leg);
            leg.transferAccountId = t.accountId;
            leg.date = t.date;
            leg.amountCents = -t.amountCents;
            leg.categoryId = rowCarries ? null : categoryId;
            leg.isIncome = !rowCarries && isIncome;
            leg.payeeId = null; leg.payeeName = null;
            if (!rowCarries) { t.categoryId = null; t.isIncome = false; }
          }
          if (payeeName !== undefined) {
            if (payeeName) { const p = namePayee(payeeName); t.payeeId = p.id; t.payeeName = p.name; } else { t.payeeId = null; t.payeeName = null; }
          }
          if (approves) confirmPayee(t.payeeId);
          if (waitingFeedPayee && t.payeeId && t.payeeId !== waitingFeedPayee) ruleMade = makePayeeRule(t, waitingFeedPayee, t.payeeId);
          if (body.splits !== undefined) {
            t.splits = body.splits.map((s) => ({ id: newId('s'), categoryId: s.categoryId, categoryName: null, amountCents: s.amountCents, memo: s.memo ?? '' }));
            if (t.splits.length) t.categoryId = null;
          }
        }
        return withRunning(t);
        }));
        return { ...result, undoStepId, approvedNow, ruleMade, paymentLearned };
        } catch (e) {
          if (unlockedForEdit) (unlockedForEdit as SeedTransaction).state = 'reconciled';
          throw e;
        }
    };
    /** POST /transactions/bulk, the endpoint's own work: the bulk preview (SPEC 4.4) runs it too. */
    /** UndoJournal.MaxRows: a step holds at most this many rows. */
    const UNDO_MAX_ROWS = 5000;
    /**
     * The rows a register step would hold for a write from `stored` to the rows now, counted as UndoJournal counts them: every
     * row changed or removed, widened to whole transactions (a split's lines, a transfer's other leg and its lines), and a
     * tombstone for each removed row that held an import id, and a BankMatch record for each match removed or changed. The
     * fixtures keep split lines and a row's match inside the row; a refused bulk action also puts back the payees it confirmed.
     */
    const undoRowsOf = (stored: SeedTransaction[], removed: ReadonlySet<string>): number => {
      const now = new Map(txns.map((t) => [t.id, t]));
      const after = txns;
      // otherLeg reads txns: judge the other legs on the rows as they were stored.
      txns = stored;
      try {
        const whole = new Map<string, SeedTransaction>();
        let extra = 0;
        for (const t of stored) {
          const changed = now.get(t.id);
          if (changed && same(t, changed)) continue;
          whole.set(t.id, t);
          // A tombstone for a removed row that held an import id, and a BankMatch record removed with its row or changed.
          if (!changed && removed.has(t.id) && importIdOf(t.id)) extra++;
          if (t.match && !same(t.match, changed?.match)) extra++;
          const other = t.transferAccountId ? otherLeg(t) : undefined;
          if (other) whole.set(other.id, other);
        }
        let rows = extra;
        for (const t of whole.values()) rows += 1 + t.splits.length;
        return rows;
      } finally {
        txns = after;
      }
    };
    const bulkNow = (body: BulkRequest): BulkResult => {
        // The rows by ids, or for setCategory by a filter (SPEC 4.4): checked in the server's order, with its codes and words.
        const named = body as { ids?: string[]; filter?: BulkFilter; expectedCount?: number; fingerprint?: string; action: string; categoryId?: string; isIncome?: boolean };
        if (named.ids && named.filter) throw new ApiError(400, 'Send ids or filter, not both.');
        if (!named.ids && !named.filter) throw new ApiError(400, 'ids is required, or for setCategory a filter.');
        if (named.filter && named.action !== 'setCategory') {
          throw new ApiError(400, 'Only setCategory can act on everything a filter matches. Tick the rows instead.', null, 'bulk_filter_action');
        }
        if (named.filter && named.expectedCount === undefined) throw new ApiError(400, 'expectedCount is required with filter: the number of transactions the list showed.');
        if (named.filter && !named.fingerprint) throw new ApiError(400, 'fingerprint is required with filter: the fingerprint of the list shown.');
        // To Unallocated (SPEC 4.4): isIncome in place of a category, never both (TransactionWriter.BulkAsync's words).
        const toIncome = named.action === 'setCategory' && named.isIncome === true;
        if (toIncome && named.categoryId) throw new ApiError(400, 'Income goes to Unallocated, so it takes no category.');
        if (named.action === 'setCategory' && !toIncome && !named.categoryId) throw new ApiError(400, 'setCategory needs a categoryId, or isIncome: true for Unallocated.');
        if (body.moveAllocations === true && named.action !== 'setCategory') throw new ApiError(400, 'Only setCategory moves allocations with it.');
        const ids = named.filter ? matchingNow(named.filter, named.expectedCount ?? 0, named.fingerprint ?? '') : (named.ids ?? []);
        const { result, undoStepId } = recordRegister(() => withMoves(named.action === 'setCategory' ? body.moveAllocations : undefined, (): Omit<BulkResult, 'undoStepId'> => {
        let changed = 0, skippedReconciled = 0, skippedNoCategory = 0, unchanged = 0, skippedTransfers = 0, skippedSplits = 0, skippedStartingBalances = 0, skippedNoIncome = 0;
        const stored = txns.map(clone);
        const provisional = payees.filter((p) => p.provisional);
        const remove = new Set<string>();
        const deletedIds: string[] = [];
        for (const id of ids) {
          const t = txns.find((x) => x.id === id);
          if (!t) continue;
          // setCategory reaches a reconciled row: it changes only the category (ReconciledLock).
          if (t.state === 'reconciled' && body.action !== 'setCategory') { skippedReconciled++; continue; }
          switch (body.action) {
            case 'clear':
              // As the server: a row with nothing to do first, then the shape rule on the stored row (review of 3 December 2026).
              if (t.state === 'cleared' && !t.needsApproval) continue;
              // A tick is a hand write: a loan payment takes its payment category first (TransactionWriter.BulkAsync).
              giveLoanPaymentCategory(t);
              if (!storedShapeHasCategory(t) && !t.isStartingBalance && !t.isBalancing) { skippedNoCategory++; continue; }
              if (t.needsApproval) confirmPayee(t.payeeId);
              setState(t, 'cleared'); break;
            case 'unclear': if (t.state === 'uncleared') continue; giveLoanPaymentCategory(t); setState(t, 'uncleared'); break;
            case 'setCategory':
              // As TransactionRules.SkipForBulkCategory, through the client's copy of it.
              { const skip = bulkCategorySkip({ ...t, loneLeg: isLone(t) });
                if (skip === 'transfer') { skippedTransfers++; continue; }
                if (skip === 'startingBalance') { skippedStartingBalances++; continue; }
                if (skip === 'split') { skippedSplits++; continue; } }
              if (toIncome) {
                if (t.isIncome && !t.categoryId) { unchanged++; continue; }
                // As TransactionShape.AcceptsIncome: only a cash account receives income.
                if (!takesBulkIncome({ ...t, loneLeg: isLone(t) }, seedAccount(t.accountId).group)) { skippedNoIncome++; continue; }
                t.categoryId = null; t.isIncome = true; break;
              }
              if (t.categoryId === body.categoryId) { unchanged++; continue; }
              t.categoryId = body.categoryId ?? null; t.isIncome = false; break;
            case 'delete': {
              // As TransactionWriter.BulkAsync: a whole transfer's other leg goes with it, and one whose other leg is reconciled is skipped.
              const pair = t.transferAccountId ? otherLeg(t) : undefined;
              if (pair?.state === 'reconciled') { skippedReconciled++; continue; }
              remove.add(id); deletedIds.push(id);
              if (pair) remove.add(pair.id);
              break;
            }
          }
          changed++;
        }
        txns = txns.filter((x) => !remove.has(x.id));
        if (undoRowsOf(stored, remove) > UNDO_MAX_ROWS) {
          txns = stored;
          for (const p of provisional) p.provisional = true;
          throw new ApiError(400, body.action === 'delete' ? 'That is too many to delete at once. Delete fewer at a time.'
            : 'That is too many to change at once. Change fewer at a time.', null, 'bulk_too_large');
        }
        return { changed, skippedReconciled, skippedNoCategory, deletedIds, unchanged, skippedTransfers, skippedSplits, skippedStartingBalances, skippedNoIncome };
        }));
        return { ...result, undoStepId: result.changed ? undoStepId : null };
    };

    return {
      budgetId,
      // ---------- 4.2 ----------
      listAccounts: () => requireSignIn(() => accounts.map((a) => accountView(a.id))),
      createAccount: (body) => requireSignIn(() => {
        // As AccountService's RequireTermsForLoan, CheckNameAsync and AccountCreation.CheckFirstTermsAsync, in their order: a card's
        // or loan's name is its payment category's, held to one name, one category (owner, 3 December 2026), and a loan's first
        // terms need its rate and the date its repayment need starts from.
        const judgeTerms = () => {
          if (body.group === 'loan' && !body.loan) throw new ApiError(400, 'A loan needs its terms: rateBasisPoints, repaymentCents, frequency and nextDue.');
          if (body.group !== 'loan' && body.loan) throw new ApiError(400, 'Only a loan account takes loan terms.');
        };
        const judge = () => {
          if (paymentKindFor(body.group)) refuseUsedName(body.name);
          if (!body.loan) return;
          if (body.loan.rateBasisPoints === undefined) throw new ApiError(400, 'loan.rateBasisPoints is required.');
          refuseRate(body.loan.rateBasisPoints);
          if (!body.loan.nextDue) throw new ApiError(400, 'loan.nextDue is required.');
          const offset = body.loan.offsetAccountId;
          if (offset && !accounts.some((a) => a.id === offset)) throw new ApiError(400, `There is no account with id ${offset}.`);
        };
        // As AccountService.CreateLinkedAsync: admins only, a cash account, a card or a loan, no opening figure, and everything
        // that can be judged here refused before the bank is read; the bank is read before anything is added.
        const linkNew = body.bankLink ? feeds.prepareNewAccount(body.group, body.openingCents ?? 0, body.bankLink, judgeTerms, judge) : null;
        // As AccountService.CreateAsync: a tracking account's opening figure is its first valuation, held to a valuation's rules.
        if (!body.bankLink) {
          judgeTerms();
          if (body.group === 'tracking') valuations.checkFirst(body.asAt, body.openingCents ?? 0);
          judge();
        }
        const id = newId('acct');
        const paymentCategoryId = paymentKindFor(body.group) ? addPaymentCategory(body.name, body.group) : null;
        accounts.push({
          id, name: body.name, group: body.group, trackingKind: body.trackingKind ?? null, isClosed: false, paymentCategoryId,
          lastReconciledAt: null, loan: body.loan ? loanFrom(body.loan, null) : null,
          ...(body.loan?.rateBasisPoints !== undefined ? { pastRates: [{ fromDate: body.bankLink ? toIso(addDays(parseIso(body.bankLink.startDate), -1)) : body.asAt, rateBasisPoints: body.loan.rateBasisPoints }] } : {}),
        });
        if (body.group === 'loan' && paymentCategoryId) {
          // As CategoryRules: a loan's payment category starts Critical.
          priorities.set(paymentCategoryId, 'critical');
          // As LoanRepaymentBill.SyncAsync for a new loan.
          const a = seedAccount(id);
          if (a.loan) syncRepayment(a, null, a.loan, body.loan?.nextDue);
        }
        if (linkNew) linkNew(id);
        else if (body.group === 'tracking') valuations.addFirst(id, body.asAt, body.openingCents ?? 0);
        else if (body.openingCents !== 0) {
          txns.push({ ...blankTx(id, body.asAt, body.openingCents), payeeName: 'Starting balance', state: 'cleared', isStartingBalance: true });
        }
        return accountView(id);
      }),
      connectBank: (body) => requireSignIn(() => feeds.connect(body)),
      listBankConnections: () => requireSignIn(() => feeds.listConnections()),
      removeBankConnection: (id) => requireSignIn(() => { feeds.removeConnection(id); }),
      listBankAccounts: () => requireSignIn(() => feeds.listBankAccounts()),
      getAssistant: () => requireSignIn(() => assistant.view()),
      makeAssistantKey: (body) => requireSignIn(() => assistant.make(body)),
      setAssistantPayees: (body) => requireSignIn(() => assistant.setPayees(body)),
      setAssistantChanges: (body) => requireSignIn(() => assistant.setChanges(body)),
      assistantChecked: (body) => requireSignIn(() => assistantChecked(body)),
      turnOffAssistant: () => requireSignIn(() => { assistant.turnOff(); }),
      linkBank: (id, body) => requireSignIn(() => feeds.link(id, body)),
      moveBankStart: (id, body) => requireSignIn(() => feeds.moveStart(id, body)),
      unlinkBank: (id) => requireSignIn(() => { feeds.unlink(id); }),
      syncBank: (id) => requireSignIn(() => feeds.sync(id)),
      updateAccount: (id, body) => requireSignIn(() => {
        const a = seedAccount(id);
        const group = body.group ?? a.group;
        // As AccountService, first: a tracking account keeps its kind (SPEC 4.29).
        if (a.group === 'tracking' && body.group !== undefined && body.group !== 'tracking') throw new ApiError(400, TRACKING_KIND_FIXED_TEXT, null, TRACKING_KIND_FIXED);
        // As AccountService, every refusal before anything changes: the name rule for a card or loan, a change of kind only
        // without transactions and a loan only with its terms, and terms only on a loan.
        const name = body.name ?? a.name;
        if (paymentKindFor(group) && ((body.name !== undefined && body.name !== a.name) || paymentKindFor(group) !== paymentKindFor(a.group))) {
          refuseUsedName(name, a.paymentCategoryId ?? undefined);
        }
        if (group !== a.group) {
          feeds.refuseKindChange(id);
          if (topLevel(id).length) throw new ApiError(409, `${a.name} has transactions, so its kind cannot change.`);
          if (group === 'loan' && !body.loan) throw new ApiError(400, 'A loan needs its terms: rateBasisPoints, repaymentCents, frequency and nextDue.');
        }
        if (body.loan && group !== 'loan') throw new ApiError(400, 'Only a loan account takes loan terms.');
        if (body.loan) {
          // As AccountCreation.ApplyLoanTermsAsync: a loan's first terms need a date.
          if (!a.loan && !body.loan.nextDue) throw new ApiError(400, 'loan.nextDue is required.');
          refuseRate(body.loan.rateBasisPoints);
        }
        if (body.name !== undefined) {
          a.name = body.name;
          const payment = a.paymentCategoryId ? findCat(a.paymentCategoryId)?.c : undefined;
          if (payment) { payment.name = body.name; if (payment.leaf) payment.leaf.name = body.name; }
        }
        if (group !== a.group) {
          // As ChangeGroupAsync: the payment category (and a loan's repayment need with it) follows the new kind.
          if (paymentKindFor(group) !== paymentKindFor(a.group)) {
            if (a.paymentCategoryId) {
              const old = a.paymentCategoryId;
              scheduled = scheduled.filter((s) => s.categoryId !== old);
              for (const g of groups) g.categories = g.categories.filter((c) => c.id !== old);
            }
            a.paymentCategoryId = paymentKindFor(group) ? addPaymentCategory(a.name, group) : null;
            if (a.paymentCategoryId && a.isClosed) hidden.add(a.paymentCategoryId);
          }
          if (group !== 'loan') { a.loan = null; loanRates.set(id, []); }
          a.group = group;
        }
        if (body.trackingKind !== undefined) a.trackingKind = body.trackingKind;
        if (body.loan) {
          // As AccountService: the terms before the edit are the stored ones, and the repayment need follows (SyncAsync).
          const before = a.loan ? { ...a.loan } : null;
          // As ChangeRateAsync: a rate already in force on that day adds nothing.
          const rateFrom = body.rateFrom ?? FIXTURE_TODAY;
          // As the server: terms sent without a rate leave the rates as they are.
          if (body.loan.rateBasisPoints !== undefined && rateOn(a, rateFrom) !== body.loan.rateBasisPoints) setRate(a, rateFrom, body.loan.rateBasisPoints);
          a.loan = loanFrom(body.loan, before?.ownNextDue ?? null);
          if (a.paymentCategoryId && !before) priorities.set(a.paymentCategoryId, 'critical');
          syncRepayment(a, before, a.loan, body.loan.nextDue);
        }
        return accountView(id);
      }),
      listLoanRates: (id) => requireSignIn(() => clone(ratesOf(loanWithRates(id)))),
      // As AccountService.SetRateAsync and RemoveRateAsync, refusals and their order included.
      addLoanRate: (id, body) => requireSignIn(() => {
        const a = loanWithRates(id);
        if (!body.fromDate) throw new ApiError(400, 'fromDate is required.');
        if (body.fromDate < '1900-01-01' || body.fromDate > '2999-12-31') throw new ApiError(400, 'fromDate must be between 1900-01-01 and 2999-12-31.');
        refuseRate(body.rateBasisPoints);
        setRate(a, body.fromDate, body.rateBasisPoints);
        return clone(ratesOf(a));
      }),
      removeLoanRate: (id, rateId) => requireSignIn(() => {
        const list = ratesOf(loanWithRates(id));
        const at = list.findIndex((r) => r.id === rateId);
        if (at < 0) throw new ApiError(404, 'There is no such rate on this loan.');
        if (list.length === 1) throw new ApiError(409, 'A loan keeps at least one rate.');
        list.splice(at, 1);
        return clone(list);
      }),
      readLoanAtBank: (id) => requireSignIn(() => feeds.loanAtBank(id)),
      runLoanSimulation: (inputs) => requireSignIn(() => sim.run(inputs)),
      startLoanSimulation: (id) => requireSignIn(() => sim.start(id)),
      getReport: (tab, filters) => requireSignIn(() => reports.getReport(tab, filters)),
      listLoanScenarios: () => requireSignIn(() => sim.list()),
      getLoanScenario: (id) => requireSignIn(() => sim.get(id)),
      createLoanScenario: (body) => requireSignIn(() => sim.create(body)),
      replaceLoanScenario: (id, body) => requireSignIn(() => sim.replace(id, body)),
      deleteLoanScenario: (id) => requireSignIn(() => { sim.remove(id); }),
      closeAccount: (id) => requireSignIn(() => {
        const a = seedAccount(id);
        // Closing a closed account changes nothing, so a payment category shown by hand stays shown.
        if (a.isClosed) return accountView(id);
        const view = accountView(id);
        if (view.group !== 'tracking' && view.balanceCents !== 0) {
          throw new ApiError(409, `${a.name} has a balance of ${centsText(view.balanceCents)}. An account can only be closed at zero.`);
        }
        a.isClosed = true;
        setRepaymentActive(a, false);
        // As the server: the payment category is hidden unless it holds money this month.
        const payment = a.paymentCategoryId ? findCat(a.paymentCategoryId)?.c.leaf : undefined;
        if (payment && payment.available === 0) hidden.add(payment.id);
        return accountView(id);
      }),
      reopenAccount: (id) => requireSignIn(() => {
        const a = seedAccount(id);
        if (!a.isClosed) return accountView(id);
        a.isClosed = false;
        setRepaymentActive(a, true);
        if (a.paymentCategoryId) hidden.delete(a.paymentCategoryId);
        return accountView(id);
      }),
      // As AccountService.OrderAsync (SPEC 4.32). The fixtures' list order is the accounts' number: the group's open accounts
      // take the places they held, in the order sent; closed accounts and other groups stay where they are.
      orderAccounts: (body) => requireSignIn(() => {
        if (!body.group) throw new ApiError(400, 'group is required: cash, credit, loan or tracking.');
        // An unknown word is the server's bind refusal (EnumWordsConverter: case ignored; RequestLog.UnreadableDetail).
        const group = (['cash', 'credit', 'loan', 'tracking'] as const).find((g) => g === String(body.group).toLowerCase());
        if (!group) throw new ApiError(400, UNREADABLE_BODY);
        const list = accounts.filter((a) => a.group === group && !a.isClosed);
        refuseOrder(list.map((a) => a.id), body.ids, body.from);
        const places = list.map((a) => accounts.indexOf(a));
        const byId = new Map(list.map((a) => [a.id, a]));
        places.forEach((place, i) => { const a = byId.get(body.ids[i] ?? ''); if (a) accounts[place] = a; });
      }),
      reconcileAccount: (id, body) => requireSignIn(() => {
        // Reconciler's words and status.
        { const a = seedAccount(id); if (a.group === 'tracking') throw new ApiError(409, `${a.name} is a tracking account; it is valued, not reconciled.`); }
        const { result, undoStepId } = recordRegister(() => {
          let cleared = accountView(id).clearedBalanceCents;
          let balanced = 0;
          if (cleared !== body.bankBalanceCents && !body.addBalancingTransaction) return { reconciled: false, differenceCents: body.bankBalanceCents - cleared, lockedCount: 0 };
          // As Reconciler: a cleared row that still needs a category is never locked; refused before anything is added.
          const needing = topLevel(id).filter((t) => t.state === 'cleared' && needsCategory(t)).length;
          if (needing) {
            throw new ApiError(409, needing === 1
              ? '1 cleared transaction needs a category. Give it one, or mark it not cleared, before reconciling.'
              : `${needing.toLocaleString('en-US')} cleared transactions need a category. Give them one, or mark them not cleared, before reconciling.`, null, 'reconcile_needs_category');
          }
          if (cleared !== body.bankBalanceCents) {
            balanced = body.bankBalanceCents - cleared;
            txns.push({ ...blankTx(id, FIXTURE_TODAY, balanced), memo: 'Balancing transaction', state: 'cleared', isIncome: seedAccount(id).group === 'cash', isBalancing: true });
            cleared = body.bankBalanceCents;
          }
          return { reconciled: true, differenceCents: balanced, lockedCount: reconcileNow(id) };
        });
        return { ...result, undoStepId: result.reconciled ? undoStepId : null };
      }),
      getValuations: (accountId) => requireSignIn(() => valuations.history(accountId)),
      addValuation: (accountId, body) => requireSignIn(() => valuations.add(accountId, body)),
      editValuation: (id, body) => requireSignIn(() => valuations.edit(id, body)),
      deleteValuation: (id) => requireSignIn(() => { valuations.remove(id); }),

      // ---------- 4.3 ----------
      listCategories: () => requireSignIn(categoriesView),
      createCategoryGroup: (body) => requireSignIn(() => {
        if (!body.name.trim()) throw new ApiError(400, 'A name is required.');
        const g: SeedGroup = { id: newId('g'), name: body.name.trim(), categories: [] };
        orders.set(g.id, body.sortOrder ?? nextOrder(groups));
        groups.push(g);
        resort();
        return { id: g.id, name: g.name, sortOrder: orderOf(g.id), systemKind: null };
      }),
      // As CategoryService.AddStarterAsync (SPEC 4.38): the same rule, order, names check and words; nothing added on a refusal.
      addStarterCategories: () => requireSignIn((): StarterResult => {
        if (!starterOffered()) throw new ApiError(409, STARTER_HAS_CATEGORIES_TEXT, null, STARTER_HAS_CATEGORIES);
        for (const [, names] of STARTER) for (const n of names) refuseUsedName(n);
        for (const [name, names] of STARTER) {
          const g: SeedGroup = { id: newId('g'), name, categories: [] };
          orders.set(g.id, nextOrder(groups));
          groups.push(g);
          names.forEach((n, i) => {
            const leaf = blankLeaf(newId('cat'), n);
            orders.set(leaf.id, i);
            g.categories.push({ id: leaf.id, name: leaf.name, leaf });
          });
        }
        resort();
        return { groupCount: STARTER.length, categoryCount: STARTER.reduce((t, [, names]) => t + names.length, 0) };
      }),
      updateCategoryGroup: (id, body) => requireSignIn(() => {
        const g = groups.find((x) => x.id === id);
        if (!g) throw new ApiError(404, 'There is no such group.');
        if (body.name !== undefined) g.name = body.name;
        if (body.sortOrder !== undefined) orders.set(id, body.sortOrder);
        resort();
        return { id: g.id, name: g.name, sortOrder: orderOf(g.id), systemKind: g.systemKind ?? null };
      }),
      // As CategoryService.DeleteGroupAsync (SPEC 4.9, "Deleting a group"): the same checks, order and words.
      deleteCategoryGroup: (id) => requireSignIn(() => {
        const g = groups.find((x) => x.id === id);
        if (!g) throw new ApiError(404, `There is no category group with id ${id}.`);
        if (g.systemKind) throw new ApiError(409, `${g.name} is where ${g.systemKind === 'cardPayments' ? 'card payment' : 'loan repayment'} categories are kept, so it cannot be deleted.`);
        if (g.categories.length) throw new ApiError(409, `${g.name} still holds categories. Move or delete them first.`);
        groups.splice(groups.indexOf(g), 1);
      }),
      // As CategoryService.OrderGroupsAsync and OrderAsync (SPEC 4.32): another budget's group or parent holds nothing here.
      orderCategoryGroups: (ids, from) => requireSignIn(() => {
        refuseOrder(groups.map((g) => g.id), ids, from);
        ids.forEach((id, i) => orders.set(id, i));
        resort();
      }),
      orderCategories: (body) => requireSignIn(() => {
        if (!body.groupId) throw new ApiError(400, 'groupId is required.');
        const g = groups.find((x) => x.id === body.groupId);
        const list = !g ? [] : body.parentId == null ? g.categories : g.categories.find((c) => c.id === body.parentId)?.items ?? [];
        refuseOrder(list.map((c) => c.id), body.ids, body.from);
        body.ids.forEach((id, i) => orders.set(id, i));
        resort();
      }),
      previewMergeCategory: (id, intoId) => requireSignIn(() => planMerge(id, { intoId }).view),
      mergeCategory: (id, body) => requireSignIn(() => {
        const plan = planMerge(id, body);
        const v = plan.view;
        if ((body.expectedTransactions !== undefined && body.expectedTransactions !== v.transactionCount)
          || (body.expectedReconciled !== undefined && body.expectedReconciled !== v.reconciledCount)) {
          throw new ApiError(409, `${plan.source.name} changed since you were asked: ${v.transactionCount === 1 ? '1 transaction' : `${v.transactionCount} transactions`} now, `
            + `${v.reconciledCount === 0 ? 'none' : v.reconciledCount} of them reconciled. Nothing was merged; ask again.`, null, MERGE_CHANGED);
        }
        // A need moved onto a loan's payment category takes the date off the loan's terms (OneNeed.KeepOneLoanDate).
        const settle = holdLoanDate(body.intoId);
        plan.apply();
        settle();
        return v;
      }),
      createCategory: (body) => requireSignIn(() => {
        const g = groups.find((x) => x.id === body.groupId);
        if (!g) throw new ApiError(400, `There is no category group with id ${body.groupId}.`);
        refusePaymentGroup('normal', g);
        if (!body.name.trim()) throw new ApiError(400, 'A name is required.');
        refuseUsedName(body.name);
        const hold = body.holdExistingAs;
        if (hold != null && !body.parentId) throw new ApiError(400, 'holdExistingAs goes with parentId: the category whose history it holds.');
        const leaf = blankLeaf(newId('cat'), body.name.trim());
        if (body.parentId) {
          const found = findCat(body.parentId);
          if (!found) throw new ApiError(400, `There is no category with id ${body.parentId}.`);
          refuseItemsUnderBuffer(found.c);
          requireCanHoldItems(found, hold != null);
          if (found.g !== g) throw new ApiError(400, 'A line item must be in the same group as the category that holds it.');
          // A line item added to savings is savings too, flexible until it has an amount (SPEC 4.46).
          if (isSavings(priorityOf(found.c.id))) priorities.set(leaf.id, 'savings');
          const parent = hold != null ? holdExisting(found, refuseHoldName(hold, body.name)) : found.c;
          orders.set(leaf.id, body.sortOrder ?? nextOrder(parent.items ?? []));
          takeItem(parent, leaf);
        } else {
          orders.set(leaf.id, body.sortOrder ?? nextOrder(g.categories));
          g.categories.push({ id: leaf.id, name: leaf.name, leaf });
        }
        resort();
        return summary(leaf.id);
      }),
      updateCategory: (id, body) => requireSignIn(() => {
        // As CategoryService.UpdateAsync (owner, 21 December 2026): Hide is the one way to hide; the patch only shows again.
        if (body.isHidden === true) throw new ApiError(400, HIDE_THROUGH_HIDE);
        const f = findCat(id);
        if (!f) throw new ApiError(404, 'There is no such category.');
        if (body.holdExistingAs != null && !body.parentId) throw new ApiError(400, 'holdExistingAs goes with parentId: the category whose history it holds.');
        // Everything is judged before anything changes, in the server's order: the name, the priority, a move, then the buffer.
        if (body.name !== undefined) {
          if (!body.name.trim()) throw new ApiError(400, 'A name is required.');
          refuseUsedName(body.name, id);
        }
        if (body.priority === null) throw new ApiError(400, 'priority cannot be empty: critical, important, flexible, savings or criticalSavings.');
        if (body.priority !== undefined) {
          const leaf = f.c.leaf, byDate = !!(leaf && billOf(leaf));
          const why = savingsRefusal(body.priority, leaf?.kind ?? 'normal', byDate, leaf && !byDate ? needOf(leaf)?.mode ?? null : null, leaf && !byDate ? needOf(leaf)?.amountCents ?? 0 : 0);
          if (why) throw new ApiError(409, why, null, SAVINGS_NEED);
        }
        const moving = 'groupId' in body || 'parentId' in body ? planMove(f, body) : null;
        // The monthly buffer (SPEC 4.9): judged before anything changes, in the server's words and codes.
        if ('isMonthlyBuffer' in body && (body.isMonthlyBuffer === null || body.isMonthlyBuffer === undefined)) throw new ApiError(400, 'isMonthlyBuffer cannot be empty.');
        if (body.isMonthlyBuffer === true && !buffers.has(id)) refuseBuffer(id);
        if (body.name !== undefined) {
          f.c.name = body.name.trim();
          if (f.c.leaf) f.c.leaf.name = f.c.name;
          if (f.parent) { const it = f.parent.items?.find((x) => x.id === id); if (it) it.name = f.c.name; }
          else { const top = f.g.categories.find((x) => x.id === id); if (top) top.name = f.c.name; }
        }
        if (body.priority !== undefined) priorities.set(id, body.priority);
        if (body.isHidden === false) hidden.delete(id);
        // A sortOrder is stored as sent; with a move it is the number in the new place (CategoryService.MoveAsync).
        if (body.sortOrder !== undefined && !moving) orders.set(id, body.sortOrder);
        if (moving) moving(body.sortOrder);
        resort();
        // Nominating one clears every other; nothing about it is an undo step.
        if (body.isMonthlyBuffer === true) { buffers.clear(); buffers.add(id); } else if (body.isMonthlyBuffer === false) buffers.delete(id);
        return summary(id);
      }),
      deleteCategory: (id) => requireSignIn(() => {
        const f = findCat(id);
        if (!f) throw new ApiError(404, 'There is no such category.');
        const leaf = f.c.leaf;
        if (leaf && leaf.kind !== 'normal') throw new ApiError(409, `${f.c.name} is the payment category of an account, so it cannot be deleted while the account exists.`);
        if (!leaf && f.c.items?.length) throw new ApiError(409, `${f.c.name} holds line items. Delete or move them first.`);
        if (txns.some((t) => t.categoryId === id)) throw new ApiError(409, `${f.c.name} has transactions. Move them to another category first.`);
        if (leaf?.allocated) throw new ApiError(409, `${f.c.name} has money allocated in the budget, so it cannot be deleted.`);
        if (scheduled.some((s) => s.categoryId === id)) throw new ApiError(409, `${f.c.name} has a need by a date. Delete it or move it to another category first.`);
        for (const g of groups) g.categories = g.categories.filter((c) => c.id !== id).map((c) => (c.items ? { ...c, items: c.items.filter((i) => i.id !== id) } : c));
        // The flag goes with the row.
        buffers.delete(id);
      }),
      // A category's need, one read and one write (SPEC 4.9): ./needs.ts.
      getNeed: (id) => requireSignIn(() => needs.getNeed(id)),
      setNeed: (id, body) => requireSignIn(() => {
        // On a loan's payment category the date changes holder with the need by a date (OneNeed.KeepOneLoanDate).
        const settle = holdLoanDate(id);
        const answer = needs.setNeed(id, body);
        settle();
        return answer;
      }),
      previewNeed: (id, body) => requireSignIn(() => needs.previewNeed(id, body)),
      categoryTransactions: (id, limit = 5) => requireSignIn(() => {
        if (!findCat(id)) throw new ApiError(404, 'There is no such category.');
        const rows = txns.flatMap((t) => [
          ...(t.categoryId === id ? [{ id: t.id, budgetId, date: t.date, payeeName: t.payeeName, amountCents: t.amountCents, accountId: t.accountId }] : []),
          ...t.splits.filter((s) => s.categoryId === id).map((s) => ({ id: s.id, budgetId, date: t.date, payeeName: t.payeeName, amountCents: s.amountCents, accountId: t.accountId })),
        ]);
        return rows.sort((a, b) => b.date.localeCompare(a.date)).slice(0, Math.max(1, Math.min(50, limit)));
      }),
      listScheduledItems: () => requireSignIn(() => scheduled),
      createScheduledItem: (body) => requireSignIn(() => {
        if (!body.name.trim()) throw new ApiError(400, 'A name is required.');
        if (body.kind === 'pay' && body.mode !== null && body.mode !== undefined) throw new ApiError(400, 'A pay has no mode.');
        refuseOneOffAtDoor(body.schedule);
        refuseScheduledAmount(body.amountCents);
        if (body.kind === 'bill' && !body.categoryId) throw new ApiError(400, 'A need by a date needs a categoryId: the category whose need it is.');
        if (body.kind === 'bill' && body.categoryId) { refuseBillOnBuffer(body.categoryId); refuseBillOnSavings(body.categoryId); }
        if (body.kind === 'bill' && scheduled.some((s) => s.categoryId === body.categoryId)) {
          const name = leafById(body.categoryId ?? '')?.name ?? 'That category';
          throw new ApiError(409, `${name} already has a need by a date. A category has one need.`);
        }
        const created: ScheduledItem = {
          ...body, budgetId, id: newId('si'), mode: body.kind === 'bill' ? body.mode ?? 'topUp' : null,
          nextDue: body.isActive ? firstDue(body.startDate, body.schedule) : null,
        };
        const settle = holdLoanDate(body.categoryId);
        scheduled.push(created);
        if (body.categoryId) { const leaf = leafById(body.categoryId); if (leaf) leaf.need = null; }
        settle();
        return created;
      }),
      updateScheduledItem: (id, body) => requireSignIn(() => {
        const found = scheduled.find((s) => s.id === id);
        if (!found) throw new ApiError(404, 'There is no such scheduled item.');
        const was = found.kind, before = found.mode;
        const kind = body.kind ?? was;
        if ('mode' in body) {
          if (kind === 'pay' && body.mode !== null) throw new ApiError(400, 'A pay has no mode.');
          if (kind === 'bill' && body.mode === null) throw new ApiError(400, 'mode cannot be empty: topUp or setAside.');
        }
        if (body.schedule) refuseOneOffAtDoor(body.schedule);
        if ('amountCents' in body) refuseScheduledAmount(body.amountCents);
        const categoryId = 'categoryId' in body ? body.categoryId : found.categoryId;
        // A stored one-off may change its amount or name here; what would break its shape is refused (ScheduledRules.OneOffRefusalAsync).
        if (found.schedule.pattern === 'once' && !body.schedule) {
          if (kind === 'pay') throw new ApiError(400, 'A pay repeats, so it cannot be set up to happen once.');
          if (body.startDate && body.startDate !== found.schedule.anchor) throw new ApiError(400, 'A need by a date that does not repeat counts from its date: its start date is the date.');
          if (categoryId && findCat(categoryId)?.c.leaf?.kind === 'loanPayment') {
            throw new ApiError(400, "A loan's repayment repeats, so it cannot be set up as a need that does not repeat.");
          }
        }
        if (kind === 'bill' && categoryId && (categoryId !== found.categoryId || was !== 'bill')) { refuseBillOnBuffer(categoryId); refuseBillOnSavings(categoryId); }
        const settle = holdLoanDate(found.categoryId, categoryId);
        Object.assign(found, body);
        // Like the server: a pay shows no mode, and a change of kind starts top up unless the request names a mode.
        found.mode = kind === 'pay' ? null : body.mode ?? (kind !== was ? 'topUp' : before ?? 'topUp');
        // Its next due date (and a loan's, which reads it) and its month's Needed follow the change, as the server's reads do.
        if (kind === 'bill') settleRepayment(found);
        else found.nextDue = found.isActive ? datesFrom(found, FIXTURE_TODAY, 1)[0] ?? null : null;
        settle();
        return found;
      }),
      deleteScheduledItem: (id) => requireSignIn(() => {
        // Like the server: no transaction is ever linked to an item, so deleting one touches none.
        const gone = scheduled.find((s) => s.id === id);
        const settle = holdLoanDate(gone?.categoryId);
        scheduled = scheduled.filter((s) => s.id !== id);
        settle();
        // A category left with no need asks for nothing (BudgetSnapshot.BuildNeeds), so its Needed reads 0.
        const leaf = gone?.kind === 'bill' && gone.categoryId ? leafById(gone.categoryId) : undefined;
        if (leaf && !billOf(leaf) && (!leaf.need || leaf.need.kind === 'bill')) leaf.monthNeed = 0;
      }),
      previewSchedule: (body) => requireSignIn(() => {
        if (body.schedule.pattern === 'monthlyOnDay' && !body.schedule.dayOfMonth) throw new ApiError(400, 'The schedule is not valid: Monthly on a day needs dayOfMonth.');
        // Invented dates, four weeks apart: the fixtures have no recurrence engine.
        const start = parseIso(body.startDate);
        return { dates: Array.from({ length: Math.min(24, body.count ?? 6) }, (_, i) => toIso(addDays(start, i * 28))) };
      }),

      // ---------- 4.4 ----------
      getRegister: (accountId, q) => requireSignIn(() => {
        accountView(accountId);
        // Read by the same code as All accounts' dates (TransactionQueries.ParseDate): 400 bad_query.
        queryDate(q.from, 'from');
        queryDate(q.to, 'to');
        const ordered = orderRegister(topLevel(accountId).map(txView));
        const transactions = ordered.filter((t) =>
          (q.includeReconciled !== false || t.state !== 'reconciled') && (!q.from || t.date >= q.from) && (!q.to || t.date <= q.to));
        // Real transactions only: a need by a date or a pay never appears in a register (SPEC 4.15).
        return { transactions };
      }),
      // All accounts (SPEC 4.4): as the server's TransactionQueries.AllAccountsAsync, in its order, words and codes. The
      // server reads ids as GUIDs; the fixtures' ids are words, so an id here is letters, digits and hyphens.
      listAllTransactions: (q) => requireSignIn(() => allAccountsRead(q).list),
      createTransaction: (body) => requireSignIn(() => {
        const { result, undoStepId } = recordRegister((): Transaction => {
        const from = seedAccount(body.accountId);
        // The server's order: the transfer (same account, then the other account) before the split lines.
        const to = transferTarget(from.id, body.transferAccountId, null);
        // As TransactionWriter.CreateAsync: a loan payment takes the loan's payment category unless the body names one.
        const payment = !body.categoryId && !body.isIncome ? loanPaymentCategory(from.id, to?.id) : null;
        if (payment) body = { ...body, categoryId: payment, isIncome: false };
        checkSplits({
          accountId: body.accountId, transferAccountId: body.transferAccountId ?? null, amountCents: body.amountCents,
          categoryId: body.categoryId ?? null, isIncome: body.isIncome ?? false, splits: body.splits ?? [],
        });
        checkCategoryAndIncome(from.id, to, body.categoryId, body.isIncome);
        if (to) {
          // As TransactionShape.Check for a new row by hand: a transfer between cash and a loan or tracking account carries
          // a budget effect on its cash leg, so it needs a category or income, from whichever side it is entered.
          if (!withoutEffect(from.group, to.group) && !body.categoryId && !body.isIncome) {
            throw new ApiError(400, 'Choose a category for this transaction.');
          }
          // As the server's NewLeg: the other leg starts uncleared, with an empty memo and no payee. The category or
          // income sits only on the leg that carries the budget effect.
          const rowCarries = carriesEffect(from.group, to.group);
          const leg = {
            ...blankTx(body.accountId, body.date, body.amountCents), transferAccountId: to.id, memo: body.memo ?? '', state: body.cleared ? 'cleared' as const : 'uncleared' as const,
            categoryId: rowCarries ? body.categoryId ?? null : null, isIncome: rowCarries && (body.isIncome ?? false),
          };
          txns.push(leg, {
            ...blankTx(to.id, body.date, -body.amountCents), transferAccountId: from.id,
            categoryId: rowCarries ? null : body.categoryId ?? null, isIncome: !rowCarries && (body.isIncome ?? false),
          });
          return withRunning(leg);
        }
        // Everything needs a category (SPEC 3): income, a category, or a split whose lines each have one. A plain row
        // PlainRowTakesNoCategory exempts (on a loan) takes none.
        if (!plainRowTakesNone(body.accountId, null) && !body.categoryId && !body.isIncome && !(body.splits?.length && body.splits.every((x) => x.categoryId))) {
          throw new ApiError(400, 'Choose a category for this transaction.');
        }
        const payee = body.payeeName ? namePayee(body.payeeName) : null;
        const t: SeedTransaction = {
          ...blankTx(body.accountId, body.date, body.amountCents), payeeId: payee?.id ?? null, payeeName: payee?.name ?? null,
          categoryId: body.splits?.length ? null : body.categoryId ?? null, memo: body.memo ?? '', state: body.cleared ? 'cleared' : 'uncleared',
          isIncome: body.isIncome ?? false,
          splits: (body.splits ?? []).map((s) => ({ id: newId('s'), categoryId: s.categoryId, categoryName: null, amountCents: s.amountCents, memo: s.memo ?? '' })),
        };
        txns.push(t);
        return withRunning(t);
        });
        return { ...result, undoStepId };
      }),
      updateTransaction: (id, body) => requireSignIn(() => withStayed(Object.entries(body).every(([k, v]) => v === undefined || k === 'state' || k === 'cleared'), () => updateNow(id, body))),
      deleteTransaction: (id, unlock) => requireSignIn(() => {
        const t = findTx(id);
        // As TransactionWriter.DeleteAsync: a reconciled row is refused in the question's words unless the unlock comes with it
        // (Unlock and delete, owner 8 December 2026), one write whose undo puts it back reconciled.
        if (t.state === 'reconciled' && !unlock) throw new ApiError(409, RECONCILED_TEXT.delete(t.payeeName), null, 'reconciled_locked');
        // As TransactionWriter.DeleteAsync: a whole transfer's other leg goes with it; a lone leg has none.
        const pair = t.transferAccountId ? otherLeg(t) : undefined;
        if (pair?.state === 'reconciled') throw new ApiError(409, 'The other side of this transfer is reconciled. Unlock it before changing the transfer.');
        return recordRegister(() => {
          for (const gone of [t, pair]) {
            if (!gone) continue;
            for (const [importId, txId] of imported) if (txId === gone.id) { tombstones.add(`${gone.accountId}|${importId}`); imported.delete(importId); }
          }
          txns = txns.filter((x) => x.id !== id && x !== pair);
        }).undoStepId;
      }).then((undoStepId) => ({ undoStepId })),
      bulkTransactions: (body) => requireSignIn(() => withStayed(body.action === 'clear' || body.action === 'unclear', () => bulkNow(body))),
      previewTransactionMoves: (id, body) => requireSignIn(() => previewMoves(() => updateNow(id, { ...body, moveAllocations: undefined }))),
      previewBulkMoves: (body) => requireSignIn(() => {
        if (body.action !== 'setCategory') throw new ApiError(400, 'Only setCategory moves allocations with it.');
        return previewMoves(() => bulkNow({ ...body, moveAllocations: undefined }));
      }),
      // ---------- 4.19 matching bank rows with typed ones ----------
      mergeTransactions: (body) => requireSignIn(() => {
        const bank = findTx(body.bankId), typed = findTx(body.typedId);
        // In BankMatchWriter.MergeAsync's order, with its words (the fixtures hold no split line ids, so a line is never named).
        const notPossible = (words: string) => new ApiError(400, words, null, MERGE_CODE);
        const bankKey = importIdOf(bank.id);
        if (!bankKey?.startsWith('bank-feed:')) throw notPossible(MERGE_TEXT.notBank);
        if (!bank.needsApproval) throw notPossible(MERGE_TEXT.bankApproved);
        if (bank.match) throw notPossible(MERGE_TEXT.bankIsMatch);
        // A row waiting with no import id is the fixtures' stand-in for a row from the bank; the server has none.
        if (importIdOf(typed.id) || typed.needsApproval) throw notPossible(MERGE_TEXT.typedImported);
        if (typed.isStartingBalance || typed.isBalancing) throw notPossible(MERGE_TEXT.typedSystem);
        if (typed.state === 'reconciled') throw notPossible(MERGE_TEXT.typedReconciled);
        if (typed.accountId !== bank.accountId) throw notPossible(MERGE_TEXT.accounts);
        if (typed.amountCents !== bank.amountCents) throw notPossible(MERGE_TEXT.amounts);
        const leg = typed.transferAccountId ? otherLeg(typed) : undefined;
        // As BankMatching.KeepsDates and DateLocked: an other leg holding an import id moves no date; a reconciled one never moves.
        const moves = !(leg && importIdOf(leg.id));
        if (moves && leg?.state === 'reconciled' && typed.date !== bank.date) throw new ApiError(409, OTHER_LEG_RECONCILED);
        const bankLeg = bank.transferAccountId ? otherLeg(bank) : undefined;
        if (bankLeg && importIdOf(bankLeg.id)) throw new ApiError(409, MERGE_TEXT.bankLegImported);
        if (bankLeg?.state === 'reconciled') throw new ApiError(409, OTHER_LEG_RECONCILED);
        const { undoStepId } = recordRegister(() => {
          // As BankMatching.Apply: the typed row keeps what was typed, takes the bank's import id and date, and waits.
          typed.match = { date: typed.date, state: typed.state, needsApproval: typed.needsApproval, bankDate: bank.date, amountCents: bank.amountCents,
            payeeName: bank.payeeName ?? '', memo: bank.memo, dateMoved: moves };
          if (leg && moves) leg.date = bank.date;
          Object.assign(typed, { date: moves ? bank.date : typed.date, state: 'uncleared', needsApproval: true });
          // The bank row goes without a tombstone: its import id lives on in the typed row.
          txns = txns.filter((x) => x !== bank && x !== bankLeg);
          imported.set(bankKey, typed.id);
        });
        return { ...withRunning(typed), undoStepId };
      }),
      unmatchTransaction: (id) => requireSignIn(() => {
        const t = findTx(id);
        const m = t.match;
        const key = importIdOf(t.id);
        if (!m || !t.needsApproval || !key) throw new ApiError(409, UNMATCH_TEXT, null, UNMATCH_CODE);
        const leg = t.transferAccountId ? otherLeg(t) : undefined;
        // As BankMatchWriter.UnmatchAsync: the typed date comes back only where the match moved it and the row still holds the
        // bank's date; a reconciled other leg never moves.
        const restoreDate = m.dateMoved && t.date === m.bankDate;
        if (restoreDate && leg?.state === 'reconciled' && leg.date !== m.date) throw new ApiError(409, OTHER_LEG_RECONCILED);
        const { undoStepId } = recordRegister(() => {
          if (leg && restoreDate) leg.date = m.date;
          Object.assign(t, { date: restoreDate ? m.date : t.date, state: m.state, needsApproval: m.needsApproval });
          delete t.match;
          // As IngestService.AddUnmatchedAsync, the fed path: a payee rule decides the payee, else one found, else a new provisional one.
          const rule = m.payeeName ? matchRule(m.payeeName) : undefined;
          let p = rule ? payees.find((x) => x.id === rule.payeeId) : m.payeeName ? payeeFor(m.payeeName) : undefined;
          const made = !p && !!m.payeeName;
          if (!p && m.payeeName) { p = rememberPayee(m.payeeName); p.provisional = true; }
          const pick = made ? null : payeeCategoryOf(p, t.accountId);
          const back: SeedTransaction = { ...blankTx(t.accountId, m.bankDate, m.amountCents), payeeId: p?.id ?? null, payeeName: p?.name ?? null,
            categoryId: pick?.categoryId ?? null, isIncome: pick?.isIncome ?? false, memo: m.memo, needsApproval: true };
          txns.push(back);
          imported.set(key, back.id);
        });
        return { ...withRunning(t), undoStepId };
      }),
      undoStep: (id) => undoEndpoint(id, 'undo'),
      redoStep: (id) => undoEndpoint(id, 'redo'),
      searchPayees: (query) => requireSignIn(() => {
        // Like the server: any name a payee answers to matches, and the payee it belongs to is returned.
        const q = normName(query);
        const list = listedPayees().filter((p) => p.names.some((n) => normName(n.name).includes(q)));
        const starts = (p: FixturePayee) => (p.names.some((n) => normName(n.name).startsWith(q)) ? 0 : 1);
        return list.sort((a, b) => starts(a) - starts(b) || a.name.localeCompare(b.name)).map(payeeView);
      }),

      // ---------- 4.12 ----------
      listAllPayees: () => requireSignIn(() =>
        listedPayees().sort((a, b) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base' }) || a.id.localeCompare(b.id)).map(payeeDetail)),
      updatePayee: (id, body) => requireSignIn(() => {
        const p = findPayee(id);
        // A Payees-window operation on a payee is a person naming it (PayeeService.UpdateAsync).
        confirmPayee(p.id);
        // As the server binds it (EnumWordsConverter, PatchBody): a word, case ignored; null is the endpoint's words; anything else
        // is the bind refusal naming the field. Read before anything changes.
        let choice = p.categoryChoice;
        if ('categoryChoice' in body) {
          const wanted: unknown = body.categoryChoice;
          if (wanted === null || wanted === undefined) throw new ApiError(400, CATEGORY_CHOICE_EMPTY);
          const word = typeof wanted === 'string' ? (['mostUsed', 'lastUsed'] as const).find((w) => w.toLowerCase() === wanted.toLowerCase()) : undefined;
          if (!word) throw new ApiError(400, `${UNREADABLE_BODY} Field: $.categoryChoice.`);
          choice = word;
        }
        if (body.paymentAccountId) {
          const a = accounts.find((x) => x.id === body.paymentAccountId);
          if (!isPayable(a) || a?.isClosed) throw new ApiError(400, PAYMENT_ACCOUNT_REFUSAL);
        }
        if ('name' in body) renamePayee(p, body.name);
        p.categoryChoice = choice;
        if (body.paymentAccountId !== undefined) p.paymentAccountId = body.paymentAccountId;
        return payeeDetail(p);
      }),
      mergePayee: (id, intoId) => requireSignIn(() => {
        const first = findPayee(id);
        if (!intoId) throw new ApiError(400, 'intoId is required: the payee to merge this one into.');
        if (intoId === id) throw new ApiError(400, 'A payee cannot be merged into itself. Choose another payee.');
        const into = findPayee(intoId);
        mergeInto(first, into);
        showPayeeOnRows(into);
        return payeeDetail(into);
      }),
      deletePayee: (id) => requireSignIn(() => {
        const p = findPayee(id);
        // As PayeeService.DeleteAsync: the words name rules whenever a rule points to the payee.
        if (!payeeUnused(p)) {
          throw new ApiError(409, payeeRules.some((r) => r.payeeId === p.id)
            ? `${p.name} is used by transactions or rules, so it cannot be deleted. Merge it into another payee instead.`
            : p.paymentAccountId && !txns.some((t) => t.payeeId === p.id) ? `${p.name} is used for payments, so it cannot be deleted. Merge it into another payee instead.`
            : `${p.name} is used by transactions, so it cannot be deleted. Merge it into another payee instead.`);
        }
        payees = payees.filter((x) => x !== p);
      }),
      deleteUnusedPayees: (expectedCount) => requireSignIn(() => {
        // As PayeeService.DeleteUnusedAsync: the question named the list's count, so a different number unused now deletes nothing.
        // Provisional payees are never counted or deleted (SPEC 4.12).
        const unused = listedPayees().filter(payeeUnused).length;
        if (unused !== expectedCount) {
          throw new ApiError(409, `The unused payees changed since the list was read: ${unused} are unused now, not ${expectedCount}. Nothing was deleted; check the list and try again.`,
            null, 'unused_count_changed');
        }
        payees = payees.filter((p) => p.provisional || !payeeUnused(p));
        return { deletedCount: unused };
      }),
      removePayeeName: (id, nameId) => requireSignIn(() => {
        const p = findPayee(id);
        const name = p.names.find((n) => n.id === nameId);
        if (!name) throw new ApiError(404, `There is no name with id ${nameId} on this payee.`);
        if (normName(name.name) === normName(p.name)) throw new ApiError(409, `${name.name} is the payee's own name, so it cannot be removed. Rename the payee first.`);
        p.names = p.names.filter((n) => n !== name);
        return payeeDetail(p);
      }),
      // Payee rules (SPEC 4.12, "Payees window"), as PayeeService: no undo step; add and change apply the rules to waiting rows.
      addPayeeRule: (payeeId, kind, text) => requireSignIn(() => {
        const p = findPayee(payeeId);
        const k = requireRuleKind(kind, 'kind is required: equals or contains.');
        const shown = ruleText(text);
        requireRuleFree(k, shown);
        confirmPayee(p.id);
        payeeRules.push({ id: newId('pr'), kind: k, text: shown, payeeId: p.id });
        const applied = applyRulesToWaiting();
        return { payee: payeeDetail(p), applied };
      }),
      updatePayeeRule: (id, body) => requireSignIn(() => {
        const rule = payeeRules.find((r) => r.id === id);
        if (!rule) throw new ApiError(404, `There is no payee rule with id ${id}.`);
        const kind = 'kind' in body ? requireRuleKind(body.kind, 'kind cannot be empty: equals or contains.', true) : rule.kind;
        const text = 'text' in body ? ruleText(body.text) : rule.text;
        if ('payeeId' in body && !body.payeeId) throw new ApiError(400, 'payeeId cannot be empty.');
        const p = findPayee('payeeId' in body && body.payeeId ? body.payeeId : rule.payeeId);
        requireRuleFree(kind, text, rule.id);
        confirmPayee(p.id);
        Object.assign(rule, { kind, text, payeeId: p.id });
        const applied = applyRulesToWaiting();
        return { payee: payeeDetail(p), applied };
      }),
      deletePayeeRule: (id) => requireSignIn(() => {
        if (!payeeRules.some((r) => r.id === id)) throw new ApiError(404, `There is no payee rule with id ${id}.`);
        payeeRules = payeeRules.filter((r) => r.id !== id);
      }),

      // ---------- 4.31 ----------
      previewFileImport: (accountId, body) => requireSignIn(() => files.preview(accountId, body)),
      importFile: (accountId, body) => requireSignIn(() => files.importFile(accountId, body)),

      // ---------- 4.5 ----------
      ingest: (accountId, body) => requireSignIn(() => {
        accountView(accountId);
        // As the server: a bank-feed: import id is the bank feed's alone, and one such row refuses the whole batch.
        const forged = body.transactions.findIndex((row) => row.importId.startsWith('bank-feed:'));
        if (forged >= 0) throw new ApiError(400, `Transaction ${forged + 1}: ${INGEST_BANK_FEED_REFUSAL} Nothing was imported.`);
        let created = 0, duplicates = 0;
        const results = body.transactions.map((row) => {
          if (tombstones.has(`${accountId}|${row.importId}`)) { duplicates++; return { importId: row.importId, status: 'previouslyDeleted' as const, transactionId: null }; }
          const existing = imported.get(row.importId);
          if (existing) { duplicates++; return { importId: row.importId, status: 'duplicate' as const, transactionId: existing }; }
          // The payee's category (payeeCategoryOf); a payee the row makes has none.
          const found = payeeFor(row.payeeName);
          const p = namePayee(row.payeeName);
          const pick = found ? payeeCategoryOf(p, accountId) : null;
          const t: SeedTransaction = { ...blankTx(accountId, row.date, row.amountCents), payeeId: p.id, payeeName: p.name,
            categoryId: pick?.categoryId ?? null, isIncome: pick?.isIncome ?? false, memo: row.memo ?? '', needsApproval: true };
          txns.push(t);
          imported.set(row.importId, t.id);
          created++;
          return { importId: row.importId, status: 'created' as const, transactionId: t.id };
        });
        return { created, duplicates, results };
      }),

      // ---------- 4.6 ----------
      getBudget: (month, scale, mode) => requireSignIn(() => budget(month, readScale(scale), mode)),
      setAllocation: (month, id, allocatedCents, scale = 'month', mode = 'now') => requireSignIn(() => {
        readScale(scale);
        // Like the server: bounded either way, before anything else is looked at.
        if (allocatedCents > MAX_CENTS || allocatedCents < -MAX_CENTS) throw new ApiError(400, BEYOND_LARGEST);
        const leaf = leafById(id);
        if (!leaf) throw new ApiError(404, 'There is no such category.');
        if (allocatedCents > allocIn(leaf, month)) refuseIntoHiddenPayment(leaf);
        let undoStepId: string | null = null;
        if (keeps(leaf, month)) {
          // Like the server: never refused for want of money; Unallocated may go below zero.
          undoStepId = recordAllocation(month, [{ id, before: allocIn(leaf, month), after: allocatedCents }], () => ({ kind: 'set', other: null }));
          writeAlloc(leaf, month, allocatedCents);
        }
        return { ...budget(month, scale, mode), undoStepId };
      }),
      snoozeNeed: (month, id, snoozed, scale = 'month', mode = 'now') => requireSignIn(() => {
        readScale(scale);
        if (!leafById(id)) {
          const found = findCat(id);
          throw found ? new ApiError(409, `${found.c.name} holds line items. Snooze its line items instead.`) : new ApiError(404, `There is no category with id ${id}.`);
        }
        if (snoozed) snoozes.add(`${month}|${id}`);
        else snoozes.delete(`${month}|${id}`);
        return budget(month, scale, mode);
      }),
      moveMoney: (month, body, scale = 'month', mode = 'now') => requireSignIn(() => {
        readScale(scale);
        // Like the server: the same checks in the same order and words; never refused for want of money.
        const amount = body.amountCents;
        if (!(amount > 0)) throw new ApiError(400, 'amountCents must be more than zero.');
        if (amount > MAX_CENTS) throw new ApiError(400, BEYOND_LARGEST);
        if (body.fromCategoryId === null && body.toCategoryId === null) throw new ApiError(400, 'Choose a category to move money from or to.');
        if (body.fromCategoryId === body.toCategoryId) throw new ApiError(400, 'Money cannot be moved from a category to itself.');
        const sides = [[body.fromCategoryId, -amount], [body.toCategoryId, amount]] as const;
        const leaves = sides.flatMap(([id, change]) => {
          if (id === null) return [];
          const leaf = leafById(id);
          if (leaf) return [{ leaf, change }];
          const found = findCat(id);
          throw found ? new ApiError(409, `${found.c.name} holds line items. Allocate to its line items instead.`) : new ApiError(404, `There is no category with id ${id}.`);
        });
        for (const { leaf, change } of leaves) if (change > 0) refuseIntoHiddenPayment(leaf);
        let undoStepId: string | null = null;
        // The invented server keeps one month of allocations, as for a typed allocation.
        if (month === FIXTURE_MONTH) {
          undoStepId = recordAllocation(month, leaves.map(({ leaf, change }) => ({ id: leaf.id, before: leaf.allocated, after: leaf.allocated + change })),
            (c) => (c.id === body.fromCategoryId ? { kind: 'movedOut', other: body.toCategoryId } : { kind: 'movedIn', other: body.fromCategoryId }));
          for (const { leaf, change } of leaves) writeAlloc(leaf, month, leaf.allocated + change);
        }
        return { ...budget(month, scale, mode), undoStepId };
      }),
      hideCategory: (month, categoryId, scale = 'month', mode = 'now') => requireSignIn((): HideResult => {
        readScale(scale);
        // As BudgetService.HideAsync (SPEC 4.6, "Hide"): the same checks in the same order, words and codes.
        const f = findCat(categoryId);
        if (!f) throw new ApiError(404, `There is no category with id ${categoryId}.`);
        const answer = (returnedCents: number, laterCents: number, undoStepId: string | null): HideResult =>
          ({ returnedCents, laterCents, month: { ...budget(month, scale, mode), undoStepId }, undoStepId });
        if (hidden.has(categoryId)) return answer(0, 0, null);
        if (buffers.has(categoryId)) {
          throw new ApiError(409, `${f.c.name} is the monthly buffer. Choose another category as the buffer, or none, before hiding it.`, null, BUFFER_STAYS_SHOWN);
        }
        const leaf = f.c.leaf;
        if (leaf && leaf.kind !== 'normal') { refusePaymentHide(f.c.name, leaf); hidden.add(categoryId); return answer(0, 0, null); }
        if (!leaf) {
          // As the server: per line item, a later allocation per row; a hidden one holding money is named.
          const held = (f.c.items ?? []).filter((i) => leafFigures(i, month).availableCents !== 0 || hasLaterOf(i, month));
          const hid = held.find((i) => hidden.has(i.id));
          if (hid) throw hiddenItemRefusal(hid, f.c.name, month);
          if (held.length) throw new ApiError(409, `${f.c.name} has line items holding money. Hide each line item first.`, null, 'line_items_hold_money');
          hidden.add(categoryId);
          return answer(0, 0, null);
        }
        const available = leafFigures(leaf, month).availableCents;
        if (available < 0) throw new ApiError(409, `${leaf.name} is overspent by ${formatMoney(-available)}. Cover it first.`, null, 'category_overspent');
        // Simplified: the invented server keeps December (and the tests' later months) only, so a return elsewhere returns nothing.
        const returned = available > 0 && keeps(leaf, month) ? available : 0;
        const later = [...(laterAlloc.get(leaf.id) ?? [])].filter(([m]) => m > month);
        const changes: AllocationStep['changes'] = [
          ...(returned ? [{ id: leaf.id, before: allocIn(leaf, month), after: allocIn(leaf, month) - returned }] : []),
          ...later.map(([m, cents]) => ({ id: leaf.id, before: cents, after: 0, month: m })),
        ];
        const undoStepId = recordAllocation(month, changes, () => ({ kind: 'returnedOnHide', other: null }));
        for (const c of changes) stepWrite(leaf, month, c.month, c.after);
        hidden.add(categoryId);
        return answer(returned, later.reduce((t, [, cents]) => t + cents, 0), undoStepId);
      }),
      hideCategoryGroup: (month, groupId, scale = 'month', mode = 'now') => requireSignIn((): HideGroupResult => {
        readScale(scale);
        // As BudgetService.HideGroupAsync (SPEC 4.6, "Hide a group"): the same checks in the same order, words and codes.
        const g = groups.find((x) => x.id === groupId);
        if (!g) throw new ApiError(404, `There is no category group with id ${groupId}.`);
        const answer = (returnedCents: number, laterCents: number, hiddenCount: number, undoStepId: string | null): HideGroupResult =>
          ({ returnedCents, laterCents, hiddenCount, month: { ...budget(month, scale, mode), undoStepId }, undoStepId });
        const shown = g.categories.filter((c) => !hidden.has(c.id));
        if (!shown.length) return answer(0, 0, 0, null);
        const shownItems = shown.flatMap((c) => (c.items ?? []).filter((i) => !hidden.has(i.id)));
        const flagged = [...shown.map((c) => ({ id: c.id, name: c.name })), ...shownItems].find((c) => buffers.has(c.id));
        if (flagged) {
          throw new ApiError(409, `${g.name} holds ${flagged.name}, the monthly buffer. Choose another category as the buffer, or none, before hiding the group.`, null, BUFFER_STAYS_SHOWN);
        }
        for (const c of shown) if (c.leaf && c.leaf.kind !== 'normal') refusePaymentHide(c.name, c.leaf);
        for (const c of shown.filter((x) => x.items)) {
          const hid = (c.items ?? []).find((i) => hidden.has(i.id) && (leafFigures(i, month).availableCents !== 0 || hasLaterOf(i, month)));
          if (hid) throw hiddenItemRefusal(hid, c.name, month);
        }
        const cleared = groupCleared(g);
        const over = cleared.filter((l) => leafFigures(l, month).availableCents < 0);
        if (over.length === 1) throw new ApiError(409, `${over[0]?.name} is overspent by ${formatMoney(-leafFigures(over[0] as SeedLeaf, month).availableCents)}. Cover it first.`, null, 'category_overspent');
        if (over.length > 1) throw new ApiError(409, `${over.slice(0, -1).map((l) => l.name).join(', ')} and ${over[over.length - 1]?.name} are overspent. Cover them first.`, null, 'category_overspent');
        const changes: AllocationStep['changes'] = [];
        let returned = 0, later = 0;
        for (const leaf of cleared) {
          const available = leafFigures(leaf, month).availableCents;
          // Simplified, as a single hide: the invented server keeps December (and the tests' later months) only.
          const back = available > 0 && keeps(leaf, month) ? available : 0;
          if (back) changes.push({ id: leaf.id, before: allocIn(leaf, month), after: allocIn(leaf, month) - back });
          returned += back;
          for (const [m, cents] of [...(laterAlloc.get(leaf.id) ?? [])].filter(([x]) => x > month)) {
            changes.push({ id: leaf.id, before: cents, after: 0, month: m });
            later += cents;
          }
        }
        const undoStepId = recordAllocation(month, changes, () => ({ kind: 'returnedOnHide', other: null }));
        for (const c of changes) { const leaf = leafById(c.id); if (leaf) stepWrite(leaf, month, c.month, c.after); }
        for (const c of shown) hidden.add(c.id);
        return answer(returned, later, shown.length, undoStepId);
      }),
      fundUnderfunded: (month, categoryIds, scale = 'month', mode = 'now', belowZero = false, fromCategoryId) => requireSignIn(() => {
        readScale(scale);
        // Like the server (SPEC 4.6): a source with belowZero is refused first, then the source is checked as a move's side.
        if (fromCategoryId && belowZero) throw new ApiError(400, 'Choose a category to fund from or below zero, not both.');
        if (fromCategoryId) {
          const source = leafById(fromCategoryId);
          if (!source) {
            const found = findCat(fromCategoryId);
            throw found ? new ApiError(409, `${found.c.name} holds line items. Allocate to its line items instead.`) : new ApiError(404, `There is no category with id ${fromCategoryId}.`);
          }
          // As the server: the source's own Underfunded as the write read it.
          const sourceUnderfundedCents = leafFigures(source, month).underfundedCents;
          const plan = fundPlan(month, spareOf(source, month), categoryIds, source.id);
          if (allocIn(source, month) - plan.totalCents < -MAX_CENTS) throw new ApiError(400, 'This would take an allocation beyond the largest amount the app can hold.');
          const changes = plan.funded.flatMap((f) => { const l = leafById(f.categoryId); return l ? [{ l, change: f.amountCents }] : []; });
          if (changes.length) changes.push({ l: source, change: -plan.totalCents });
          const undoStepId = recordAllocation(month, changes.map(({ l, change }) => ({ id: l.id, before: allocIn(l, month), after: allocIn(l, month) + change })),
            (c) => (c.id === source.id ? { kind: 'fundedOthers', other: null } : { kind: 'fundedUnderfunded', other: source.id }));
          // Unallocated does not move: the source gives what the targets take (writeAlloc's own change to it is put back).
          for (const { l, change } of changes) {
            if (keeps(l, month) && month !== FIXTURE_MONTH) { writeAlloc(l, month, allocIn(l, month) + change); unallocated += change; }
            else { l.allocated += change; l.available += change; }
          }
          return { undoStepId, allocatedCents: plan.totalCents, funded: plan.funded, leftShort: plan.leftShort, month: budget(month, scale, mode), sourceUnderfundedCents };
        }
        const plan = fundPlan(month, belowZero ? null : fundPurse(month), categoryIds);
        const changes: { id: string; before: number; after: number }[] = [];
        for (const f of plan.funded) {
          const l = allLeaves().find((x) => x.id === f.categoryId);
          if (!l) continue;
          changes.push({ id: l.id, before: l.allocated, after: l.allocated + f.amountCents });
          l.allocated += f.amountCents; l.available += f.amountCents;
        }
        unallocated -= plan.totalCents;
        const undoStepId = recordAllocation(month, changes, () => ({ kind: 'fundedUnderfunded', other: null }));
        return { undoStepId, allocatedCents: plan.totalCents, funded: plan.funded, leftShort: plan.leftShort, month: budget(month, scale, mode), sourceUnderfundedCents: null };
      }),
      fundUntilPay: (month, mode = 'now', belowZero = false, fromCategoryId) => requireSignIn(() => {
        // Like the server (SPEC 4.6, "Fund until next pay"): the same checks in the same order and words.
        if (fromCategoryId && belowZero) throw new ApiError(400, 'Choose a category to fund from or below zero, not both.');
        const source = fromCategoryId ? leafById(fromCategoryId) : undefined;
        if (fromCategoryId && !source) {
          const found = findCat(fromCategoryId);
          throw found ? new ApiError(409, `${found.c.name} holds line items. Allocate to its line items instead.`) : new ApiError(404, `There is no category with id ${fromCategoryId}.`);
        }
        if (month !== FIXTURE_MONTH) throw new ApiError(409, 'Fund until next pay works only in this month. Go to this month to use it.', null, 'fund_until_pay_not_this_month');
        const period = untilPayPeriod(month);
        if (!period) throw new ApiError(409, `There is no pay in the next ${UNTIL_PAY_MAX_MONTHS} months to fund until. Set one up in Income first.`, null, 'fund_until_pay_no_pay');
        const partsBy = new Map(allLeaves().map((l) => [l.id, untilPayParts(l, month, period.throughDate)]));
        const amountOf = (l: SeedLeaf) => (partsBy.get(l.id) ?? []).reduce((t, p) => t + p.addCents, 0);
        const plan = fundPlan(month, source ? spareOf(source, month) : belowZero ? null : untilPayPurse(month, period.throughDate), undefined, source?.id, amountOf);
        // Each category's funded amount goes to its parts earliest month first, as the server's targets do.
        const parts = plan.funded.flatMap((f) => {
          let left = f.amountCents;
          return (partsBy.get(f.categoryId) ?? []).flatMap((p) => {
            const give = Math.min(left, p.addCents);
            left -= give;
            return give > 0 ? [{ categoryId: f.categoryId, month: p.month, addCents: give }] : [];
          });
        });
        const changes = parts.flatMap((p) => { const l = leafById(p.categoryId); return l ? [{ l, month: p.month, change: p.addCents }] : []; });
        if (source && changes.length) changes.push({ l: source, month, change: -plan.totalCents });
        for (const { l, month: m, change } of changes) {
          const after = allocIn(l, m) + change;
          if (after > MAX_CENTS || after < -MAX_CENTS) throw new ApiError(400, 'This would take an allocation beyond the largest amount the app can hold.');
        }
        const writes = changes.map(({ l, month: m, change }) => ({ l, id: l.id, month: m, before: allocIn(l, m), after: allocIn(l, m) + change }));
        const undoStepId = recordAllocation(month, writes.map(({ id, month: m, before, after }) => ({ id, month: m, before, after })),
          (c) => (source && c.id === source.id ? { kind: 'fundedOthers', other: null } : { kind: 'fundedUntilPay', other: source?.id ?? null }));
        for (const w of writes) stepWrite(w.l, month, w.month, w.after);
        return {
          allocatedCents: plan.totalCents, through: period.throughDate, funded: plan.funded, leftShort: plan.leftShort,
          parts, month: budget(month, 'month', mode), undoStepId,
        };
      }),
      fundPeriod: (month, body, mode = 'now') => requireSignIn(() => {
        // Like the server (SPEC 4.6, "Fund a period"): the same checks in the same order and words; the parts are worked
        // out again here, never taken from the client. Never refused for want of money.
        if (!body.categoryId) throw new ApiError(400, 'categoryId is required.');
        if (!body.scale) throw new ApiError(400, 'scale is required: week, fortnight or month.');
        if (!(['week', 'fortnight', 'month'] as string[]).includes(body.scale)) throw new ApiError(400, 'scale must be week, fortnight or month.');
        const leaf = leafById(body.categoryId);
        if (!leaf) {
          const found = findCat(body.categoryId);
          throw found ? new ApiError(409, `${found.c.name} holds line items. Allocate to its line items instead.`) : new ApiError(404, `There is no category with id ${body.categoryId}.`);
        }
        const add = keeps(leaf, month) ? periodAdd(leaf, month, body.scale, body.to === 'plan' ? 'plan' : 'needed') : 0;
        if (add > 0) refuseIntoHiddenPayment(leaf);
        const before = allocIn(leaf, month);
        if (before + add > MAX_CENTS) throw new ApiError(400, 'This would take an allocation beyond the largest amount the app can hold.');
        let undoStepId: string | null = null;
        if (add > 0) {
          undoStepId = recordAllocation(month, [{ id: leaf.id, before, after: before + add }], () => ({ kind: 'fundedPeriod', other: null }));
          writeAlloc(leaf, month, before + add);
        }
        // The month as the table reads it, whatever period was funded (owner, 3 December 2026).
        return { allocatedCents: add, parts: partsOf(month, add), month: budget(month, 'month', mode), undoStepId };
      }),
      getRunway: (month, scale) => requireSignIn(() => runway(month, scale)),
      categoryMoves: (month, id) => requireSignIn(() => {
        // Like the server: newest first, at most 200, with a gap line wherever two rows do not join, one on top when the
        // newest does not end at the stored figure, and an opening line when the oldest shown does not start from zero, or
        // an older line in its place, always, when there are more than 200 (one more is read to find out).
        if (!findCat(id)) throw new ApiError(404, `There is no category with id ${id}.`);
        const leaf = leafById(id);
        const stored = leaf && keeps(leaf, month) ? allocIn(leaf, month) : 0;
        const read = moveLog.filter((r) => r.month === month && r.categoryId === id).reverse().slice(0, 201);
        const older = read.length > 200;
        const rows = read.slice(0, 200);
        const unexplained = (line: 'gap' | 'opening' | 'older', before: number, after: number): MoveLine =>
          ({ line, id: null, at: null, kind: null, beforeCents: before, afterCents: after, deltaCents: after - before, otherCategoryId: null, otherCategoryName: null });
        const lines: MoveLine[] = [];
        let above = stored;
        for (const r of rows) {
          if (r.after !== above) lines.push(unexplained('gap', r.after, above));
          lines.push({ line: 'change', id: r.id, at: r.at, kind: r.kind, beforeCents: r.before, afterCents: r.after, deltaCents: r.after - r.before,
            otherCategoryId: r.other, otherCategoryName: r.other === null ? null : findCat(r.other)?.c.name ?? null });
          above = r.before;
        }
        // The row past the cap is checked against the oldest shown row like any other pair (review of 3 December 2026).
        const beyond = read[200];
        if (older && beyond) {
          if (beyond.after !== above) lines.push(unexplained('gap', beyond.after, above));
          lines.push(unexplained('older', 0, beyond.after));
        }
        else if (above !== 0) lines.push(unexplained('opening', 0, above));
        return { month, categoryId: id, allocatedCents: stored, lines };
      }),

      // ---------- 4.7 ----------
      updateSettings: (body) => requireSignIn(() => {
        const b = budgets.find((x) => x.id === budgetId);
        if (b) b.weekCountWeekday = body.weekCountWeekday;
        return { weekCountWeekday: weekday() };
      }),

      // ---------- 4.11 (answers only; see ynabImport.ts for the fake tokens) ----------
      ynabPlans: (token) => requireSignIn(() => ynab.plans(token)),
      ynabPreview: (body) => requireSignIn(() => ynab.preview(body)),
      ynabApply: (body) => requireSignIn(() => ynab.apply(body)),
    };
  }

  return {
    forBudget,
    // ---------- 4.16 ----------
    getVersion: () => signedInOnly(versionRead),
    // SPEC 4.36: Install asks the invented tray, which always takes it and does nothing more: no new tab opens.
    installUpdate: () => signedInOnly(() => {
      requireAdmin();
      const view = fixtureVersionView(options, true);
      if (view.installKind !== 'windows') throw new ApiError(409, UPDATE_NOT_WINDOWS, null, 'update_not_windows');
      if (view.latest === null) throw new ApiError(409, UPDATE_NOT_READY, null, 'update_not_ready');
      return { from: view.version, version: view.latest };
    }),
    // SPEC 4.36: Check for updates asks the invented check, which ends at the press's own moment and shows from the second
    // read after it. The minute rule is the server's alone: every press here checks.
    checkForUpdates: () => signedInOnly(() => {
      requireAdmin();
      if (options.updateCheck === 'off') throw new ApiError(409, 'Dosh' + UPDATE_CHECK_OFF, null, 'update_check_off');
      const now = Date.now();
      const at = (ms: number) => new Date(ms).toISOString().replace('Z', '+00:00');
      const kind = options.updateCheck ?? 'upToDate';
      checkRecords = kind === 'downloading' ? [{ at: at(now), outcome: 'downloading' }, { at: at(now + 1), outcome: 'found' }]
        : kind === 'downloadFailed' ? [{ at: at(now), outcome: 'downloading' }, { at: at(now + 1), outcome: 'downloadFailed' }]
          : [{ at: at(now), outcome: kind as LastCheck['outcome'] }];
      checkWait = 1;
      return { since: at(now) };
    }),
    // ---------- 4.10 ----------
    listBudgets: () => signedInOnly(visibleBudgets),
    createBudget: (name, from) => signedInOnly(() => {
      requireAdmin();
      const v = budgetNamed(name);
      // As BudgetsFeature.CreateAsync (SPEC 4.43): the shape of `from`, then the name, then the source.
      if (from && !from.budgetId) throw new ApiError(400, 'Choose the budget to start from.');
      if (from && !from.categories && !from.payees) throw new ApiError(400, 'Choose what to keep from the other budget: its categories, its payees or both.');
      if (nameTaken(v)) throw new ApiError(409, 'Another budget already has that name.');
      if (from && !budgets.some((x) => x.id === from.budgetId)) throw new ApiError(400, 'That budget no longer exists.');
      if (from) forBudget(from.budgetId); // the source's data is made on first use
      const copier = from ? copyOf.get(from.budgetId) : undefined;
      const copy = from && copier ? copier(from.categories, from.payees) : null;
      // A moment later than the one made before it, so which budget came first is never a tie.
      const b: StoredBudget = {
        id: newId('b'), name: v, weekCountWeekday: copy?.seed.weekCountWeekday ?? 'friday',
        createdAt: new Date(fixtureNow().getTime() + (++budgetsMade) * 1000).toISOString(),
      };
      if (copy) SEEDS[b.id] = () => copy.seed;
      budgets = byName([...budgets, b]);
      return copy ? { ...budgetFor(b), copied: copy.copied } : budgetFor(b);
    }),
    renameBudget: (id, name) => signedInOnly(() => {
      requireAdmin();
      const b = budgets.find((x) => x.id === id);
      if (!b) throw new ApiError(404, 'There is no such budget.');
      const v = budgetNamed(name);
      if (nameTaken(v, id)) throw new ApiError(409, 'Another budget already has that name.');
      b.name = v;
      budgets = byName(budgets);
      return budgetFor(b);
    }),
    deleteBudget: (id, body) => signedInOnly(() => {
      requireAdmin();
      const b = budgets.find((x) => x.id === id);
      if (!b) throw new ApiError(404, 'There is no such budget.');
      if (body.confirmName !== b.name) throw new ApiError(400, "Type the budget's name exactly as it is shown to confirm deleting it.");
      requireFresh(body.proof);
      budgets = budgets.filter((x) => x.id !== id);
      for (const x of [...users, ...invites]) x.budgets = x.budgets.filter((g) => g.budgetId !== id);
      bound.delete(id);
    }),
    setUserBudgets: (id, body) => signedInOnly(() => {
      requireAdmin();
      const u = users.find((x) => x.id === id);
      if (!u) throw new ApiError(404, 'There is no such user.');
      const wanted = judgeGrants(body, true);
      // Like the server: more than the stored row gives (none to view, none to edit, view to edit) needs a fresh sign-in; less does not.
      const rises = (g: BudgetGrant) => { const now = u.budgets.find((x) => x.budgetId === g.budgetId)?.access; return !now || (now === 'view' && g.access === 'edit'); };
      if (wanted.some(rises)) requireFresh(body.proof);
      u.budgets = wanted;
      return { ...u };
    }),

    // ---------- 4.1 ----------
    getAuthConfig: () => {
      const c = getSignInCase();
      const config: AuthConfig = {
        appName: 'Dosh', passwordEnabled: c !== 'sso', oidcEnabled: c === 'both' || c === 'sso', oidcLabel: 'Single sign-on', needsSetup: c === 'setup',
        // The dev server has no /phone/, so the fixtures never move a phone or offer Phone version (SPEC 4.44).
        phoneVersion: false,
        oidcIconUrl: storedIcon(),
      };
      return wait(config);
    },
    setup: (body) => {
      if (getSignInCase() !== 'setup') return fail(409, 'This server already has its first account. Sign in instead.');
      const refused = refusePassword(body.password, body.username, body.displayName);
      if (refused) return fail(400, refused);
      const owner = users[0];
      if (owner) Object.assign(owner, { username: body.username, displayName: body.displayName });
      setSignInCase('both');
      setSignedIn(true);
      return wait(undefined);
    },
    login: (body) => {
      // Any username works; the password "wrong" shows the refusal message and "busy" the 429.
      if (body.password === 'busy') return fail(429, 'Too many sign-in attempts. Wait a few minutes and try again.');
      if (!body.username || body.password === 'wrong') return fail(401, 'That username and password did not match an account.');
      try {
        factors.signIn(currentUserId, body.code, getSignInCase() === 'code');
      } catch (e) {
        return e instanceof ApiError ? fail(e.status, e.message, e.freshSignIn, e.code) : Promise.reject(e);
      }
      setSignedIn(true);
      return wait(undefined);
    },
    // Any code is taken but "spent", which the server's one refusal answers (SPEC 4.41).
    appSession: (body) => {
      if (body.code === 'spent') return fail(400, 'That sign-in has expired or was already used. Start again.', null, 'app_code_refused');
      setSignedIn(true);
      return wait(undefined);
    },
    logout: () => { setSignedIn(false); return wait(undefined); },
    // 204, as the server answers, and the fixture session is signed out (SPEC 4.1d).
    logoutEverywhere: () => {
      if (!signedIn) return fail(401, 'Sign in first.');
      setSignedIn(false);
      return wait(undefined);
    },
    getMe: () => {
      const u = users.find((x) => x.id === currentUserId);
      if (!signedIn || !u) return fail(401, 'Sign in first.');
      // Like the server's cookie validation: a request on a session records the day it was used (SPEC 4.1d).
      u.lastUsedOn = dayFromNow(0);
      return wait(meView(u));
    },
    oidcStartUrl: (returnUrl) => {
      // No provider in fixtures: signing in by SSO lands straight back in the app.
      setSignedIn(true);
      return returnUrl.startsWith('/') && !returnUrl.startsWith('//') ? returnUrl : '/';
    },
    listUsers: () => signedInOnly(() => { requireAdmin(); return users; }),
    getSignInSettings: () => signedInOnly(() => { requireAdmin(); return signInView(); }),
    updateSignInSettings: (body) => signedInOnly(() => { requireAdmin(); return updateSignIn(body); }),
    uploadSignInIcon: (file) => signedInOnly(async () => {
      requireAdmin();
      if (file.size > ICON_MAX_BYTES) throw new ApiError(413, 'Use an image of at most 64 KB.');
      const bytes = await readBytes(file);
      const kind = fixtureImageKind(bytes);
      if (!kind) throw new ApiError(400, 'Use a PNG, JPEG, WebP or SVG image.');
      let binary = '';
      for (const b of bytes) binary += String.fromCharCode(b);
      store()?.setItem(ICON_KEY, `data:${kind};base64,${btoa(binary)}`);
      return wait(signInView());
    }),
    removeSignInIcon: () => signedInOnly(() => {
      requireAdmin();
      store()?.removeItem(ICON_KEY);
      return signInView();
    }),
    testSignInProvider: (issuer) => signedInOnly(() => {
      if (!issuer.startsWith('https://')) return { ok: false, detail: 'The issuer must be an https address.' };
      if (issuer.includes('fail')) return { ok: false, detail: 'The provider could not be reached.' };
      return { ok: true, detail: 'The provider answered and names this issuer.' };
    }),
    oidcReauthUrl: (returnUrl) => {
      // No provider in fixtures: the round trip counts as done and lands straight back.
      reauthed = true;
      return returnUrl;
    },
    startOidcLink: (body) => signedInOnly(() => {
      if (!signInView().oidc.issuer.value) throw new ApiError(404, 'Single sign-on is not set up on this server.');
      if (me().hasOidc) throw new ApiError(409, 'Your account is already connected to single sign-on.');
      requireFresh(body.proof);
      me().hasOidc = true;
      return { url: body.returnUrl };
    }),
    unlinkOidc: (body) => signedInOnly(() => {
      const u = me();
      if (!u.hasOidc) throw new ApiError(409, 'Your account is not connected to single sign-on.');
      if (!(signInView().passwordEnabled.value && u.hasPassword)) {
        throw new ApiError(409, 'Disconnecting would leave you no way to sign in. You need a password, with password sign-in turned on, first.');
      }
      requireFresh(body.proof);
      u.hasOidc = false;
    }),
    createUser: (body) => signedInOnly(() => {
      requireAdmin();
      const weak = body.password === undefined ? null : refusePassword(body.password, body.username, body.displayName);
      if (weak) throw new ApiError(400, weak);
      requireFresh(body.proof);
      if (users.some((u) => u.username.toLowerCase() === body.username.toLowerCase())) throw new ApiError(409, 'That username is already in use.');
      const u: UserSummary = {
        id: newId('u'), username: body.username, displayName: body.displayName, isAdmin: body.isAdmin, isDisabled: false, hasPassword: !!body.password, hasOidc: false, hasSecondFactor: false, lastSignedInAt: null, lastUsedOn: null,
        budgets: [],
      };
      users.push(u);
      return u;
    }),
    updateUser: (id, body) => signedInOnly(() => {
      requireAdmin();
      const u = users.find((x) => x.id === id);
      if (!u) throw new ApiError(404, 'There is no such user.');
      const weak = body.password === undefined ? null : refusePassword(body.password, u.username, body.displayName ?? u.displayName);
      if (weak) throw new ApiError(400, weak);
      if (body.password || body.isAdmin === true || body.isDisabled === false) requireFresh(body.proof, body.password && id === me().id ? 'both' : 'fresh');
      const losing = u.isAdmin && !u.isDisabled && (body.isAdmin === false || body.isDisabled === true);
      if (losing && !users.some((x) => x.id !== id && x.isAdmin && !x.isDisabled)) {
        throw new ApiError(409, 'There must always be at least one enabled administrator. Make someone else an administrator first.');
      }
      if (body.displayName !== undefined) u.displayName = body.displayName;
      if (body.isAdmin !== undefined) u.isAdmin = body.isAdmin;
      if (body.isDisabled !== undefined) u.isDisabled = body.isDisabled;
      if (body.password) u.hasPassword = true;
      // Like the server: an administrator who loses their rights takes their invites with them.
      if (losing) invites = invites.filter((i) => i.createdBy !== u.id);
      return u;
    }),

    // ---------- 4.1b ----------
    updateMe: (body) => signedInOnly(() => {
      const u = me();
      // All or nothing: the proof is checked before anything changes.
      const weak = body.password === undefined ? null : refusePassword(body.password, u.username, body.displayName ?? u.displayName);
      if (weak) throw new ApiError(400, weak);
      if (body.password !== undefined) {
        if (!signInView().passwordEnabled.value) throw new ApiError(409, 'Password sign-in is turned off, so a password cannot be set.');
        requireFresh(body.proof, 'both');
      }
      if (body.displayName !== undefined) {
        if (!body.displayName.trim()) throw new ApiError(400, 'A name cannot be empty.');
        u.displayName = body.displayName.trim();
      }
      if (body.password) { u.hasPassword = true; reauthed = false; }
      return meView(u);
    }),
    // ---------- 4.45 ----------
    getSecondFactor: () => signedInOnly(() => {
      const u = me();
      return { state: !passwordUsable(u) ? 'unavailable' as const : factors.isOn(u.id) ? 'on' as const : 'off' as const, backupCodesLeft: factors.left(u.id) };
    }),
    startSecondFactor: (body) => signedInOnly(() => {
      const u = me();
      requireTwoStepAvailable();
      if (factors.isOn(u.id)) throw new ApiError(409, TWO_STEP.on, null, 'second_factor_on');
      if (!signInView().keysInDataDir) throw new ApiError(409, TWO_STEP.keysNotKept, null, 'second_factor_keys_not_kept');
      requireFresh(body.proof);
      return factors.start(u.id, 'Dosh', u.username);
    }),
    confirmSecondFactor: (code) => signedInOnly(() => {
      requireTwoStepAvailable();
      const backupCodes = factors.confirm(me().id, code);
      me().hasSecondFactor = true;
      return { backupCodes };
    }),
    newBackupCodes: (body) => signedInOnly(() => {
      requireTwoStepAvailable();
      if (!factors.isOn(me().id)) throw new ApiError(409, TWO_STEP.off, null, 'second_factor_off');
      requireFresh(body.proof, 'both');
      return { backupCodes: factors.renew(me().id) };
    }),
    turnOffSecondFactor: (body) => signedInOnly(() => {
      const u = me();
      if (!factors.isOn(u.id)) return;
      requireFresh(body.proof, 'both');
      factors.off(u.id);
      u.hasSecondFactor = false;
    }),
    turnOffSecondFactorFor: (id, body) => signedInOnly(() => {
      requireAdmin();
      const u = users.find((x) => x.id === id);
      if (!u) throw new ApiError(404, 'There is no such user.');
      if (u.id === me().id) throw new ApiError(409, TWO_STEP.notYours);
      if (!factors.isOn(id)) return u;
      requireFresh(body.proof);
      factors.off(id);
      u.hasSecondFactor = false;
      return u;
    }),
    listInvites: () => signedInOnly(() => {
      requireAdmin();
      return [...invites].sort((a, b) => b.createdAt.localeCompare(a.createdAt)).map(inviteView);
    }),
    createInvite: (body) => signedInOnly(() => {
      requireAdmin();
      // The server's order: the name, the budgets, then the fresh sign-in.
      if (!body.displayName.trim()) throw new ApiError(400, 'Enter a name.');
      const given = judgeGrants(body, false);
      requireFresh(body.proof);
      const inv: FixtureInvite = { id: newId('inv'), displayName: body.displayName.trim(), isAdmin: body.isAdmin, createdAt: fixtureNow().toISOString(), expiresAt: daysFromNow(INVITE_DAYS), createdBy: me().id, budgets: given };
      invites.push(inv);
      return { invite: inviteView(inv), token: issueToken(inv.id) };
    }),
    renewInvite: (id, body) => signedInOnly(() => {
      requireAdmin();
      const inv = invites.find((i) => i.id === id);
      if (!inv) throw new ApiError(404, 'There is no such invite. It may have been accepted or cancelled.');
      requireFresh(body.proof);
      inv.expiresAt = daysFromNow(INVITE_DAYS);
      return { invite: inviteView(inv), token: issueToken(inv.id) };
    }),
    cancelInvite: (id) => signedInOnly(() => {
      requireAdmin();
      if (!invites.some((i) => i.id === id)) throw new ApiError(404, 'There is no such invite. It may have been accepted or cancelled.');
      invites = invites.filter((i) => i.id !== id);
      for (const [t, x] of tokens) if (x === id) tokens.delete(t);
    }),
    lookupInvite: (token) => {
      try {
        const inv = liveInvite(token);
        const c = getSignInCase();
        return wait({ displayName: inv.displayName, suggestedUsername: suggestUsername(inv.displayName), passwordEnabled: c !== 'sso', oidcEnabled: c === 'both' || c === 'sso', oidcLabel: 'Single sign-on', oidcIconUrl: storedIcon() });
      } catch (e) {
        return e instanceof ApiError ? fail(e.status, e.message) : Promise.reject(e);
      }
    },
    acceptInvite: (body) => {
      try {
        const { inv, username, displayName } = checkJoin(body);
        if (getSignInCase() === 'sso') throw new ApiError(400, 'Password sign-in is turned off here. Continue with single sign-on instead.');
        const weak = refusePassword(body.password, username, displayName);
        if (weak) throw new ApiError(400, weak);
        join(inv, username, displayName, 'password');
        return wait(undefined);
      } catch (e) {
        return e instanceof ApiError ? fail(e.status, e.message) : Promise.reject(e);
      }
    },
    // ---------- bank feed (admin; docs/SPEC.md 4.17) ----------
    getBankFeed: () => signedInOnly(() => { requireAdmin(); return bankFeedView(); }),
    makeBankFeedKeys: (body) => signedInOnly(() => {
      // The server's order: administrator, keys kept, readable keys replaced only when asked, then the fresh sign-in.
      requireAdmin();
      if (!bankFeed.keysInDataDir) throw new ApiError(409, BF_KEYS_NOT_KEPT, null, 'bank_feed_keys_not_kept');
      if (bankFeed.keys === 'ready' && !body.replace) throw new ApiError(409, BF_KEYS_EXIST, null, 'bank_feed_keys_exist');
      requireFresh(body.proof);
      if (bankFeed.keys !== 'none') bankFeed.pair += 1;
      bankFeed.keys = 'ready';
      return bankFeedView();
    }),
    setBankFeedApp: (body) => signedInOnly(() => {
      requireAdmin();
      const refusal = bankFeedAppRefusal(body.clientId, body.appId);
      if (refusal) throw new ApiError(400, refusal, null, 'bank_feed_app_invalid');
      bankFeed.clientId = body.clientId.trim().toLowerCase();
      bankFeed.appId = body.appId.trim().toLowerCase();
      return bankFeedView();
    }),

    startInviteOidc: (body) => {
      try {
        if (getSignInCase() === 'password') throw new ApiError(404, 'Single sign-on is not set up on this server.');
        const { inv, username, displayName } = checkJoin(body);
        // No provider in fixtures: the round trip counts as done, and lands in the budget signed in.
        join(inv, username, displayName, 'oidc');
        return wait({ url: '/budget' });
      } catch (e) {
        return e instanceof ApiError ? fail(e.status, e.message) : Promise.reject(e);
      }
    },
  };
}
