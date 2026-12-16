// The invented server's bank feed connections and links (docs/SPEC.md 4.18): one budget's, with the server's statuses,
// codes and words (src/Api/BankFeed/*.cs, pinned by bankFeedLinks.test.ts). Nothing here reaches openfeed: Connect answers
// an address back to the page it was asked from, as if openfeed had connected at once. Every bank, account and figure is
// invented ("Example Bank").
import { ApiError } from '../api';
import { takesBankFeed } from '../../bankFeed/logic';
import type { AccountGroup, BankAccountChoice, BankConnection, BankFeedLinkView, BankLinkMoved, BankLinkRequest, LoanAtBank } from '../types';

export type FixtureConnectionState = 'working' | 'reconnectNeeded' | 'sharingStopped' | 'creditsOut';
export type FixtureLinkState = 'working' | 'notUpdating' | 'noLongerShared';

/** Tests only: where the household's bank feeds start. */
export interface FixtureBankFeedLinksSeed {
  /** The state of the connection Everyday is fed through (default working). */
  everydayConnection?: FixtureConnectionState;
  /** The state of Everyday's own link (default working). */
  everydayLink?: FixtureLinkState;
  /** A pull is running: Sync now answers bank_feed_busy. */
  busy?: boolean;
  /** The bank gives no current balance for any account. */
  noBalance?: boolean;
  /** openfeed does not answer: Sync now's pull does not run, and the view comes back unchanged. */
  openfeedDown?: boolean;
  /** Sync now's pull finds the connection refused: it stops in this state, the last sync unchanged. */
  syncStops?: FixtureConnectionState;
  /** The first this many bank accounts reads answer an empty list, as openfeed may just after a connect. */
  emptyListReads?: number;
  /** What the bank gives for a loan (Fill in from bank); without it, every figure. */
  loanAtBank?: LoanAtBank;
  /** The home loan starts linked, through Everyday's connection. */
  loanLinked?: boolean;
}

// The server's words (BankFeedConnections.cs, BankLinking.cs, BankFeedConnectEndpoints.cs, BankFeedSyncEndpoint.cs).
const WORDS: Record<FixtureConnectionState | 'noLongerShared', string> = {
  working: 'Working.',
  reconnectNeeded: 'Reconnect needed.',
  sharingStopped: 'Sharing was stopped at openfeed.',
  creditsOut: 'openfeed credits ran out. Top up at openfeed.',
  noLongerShared: 'This account is no longer shared.',
};
const NO_CONNECTION = 'There is no bank connection with that id.';
const KIND = 'Only cash accounts, cards and loans can take a bank feed.';
const NEW_LOAN = 'Add the loan first, then connect its bank account.';
const CLOSED = 'Only an open account can take a bank feed. Reopen it first.';
const ACCOUNT_LINKED = 'This account already has a bank feed.';
const BANK_LINKED = 'That bank account already feeds an account in this budget.';
const NO_BALANCE_NEW = 'The bank did not give a current balance for this account. Try again later, or create the account without a bank feed.';
const NO_BALANCE = 'The bank did not give a current balance for this account. Try again later.';
const START_INVALID = 'The start date cannot be after today.';
const UNAVAILABLE = 'That bank account cannot be linked now. Choose it again from the list, or connect the bank again.';
export const BANK_FEED_ADMIN_ONLY = 'Only an administrator can manage bank feeds.';
const OPENING = 'A new account with a bank feed takes its starting balance from the bank: leave openingCents out.';
const NOT_SET_UP = 'Set up the bank feed in Settings first.';
const RETURN_INVALID = 'Return to a page of this budget.';
const BUSY = 'This bank feed is already being updated.';
const NO_LINK = 'That account has no bank feed.';
const KIND_CHANGE = 'This account has a bank feed. Stop the feed before changing its kind.';
const START_LATER = 'The start date can only move earlier.';
const START_HISTORY = 'This account has its own starting balance or transactions from before its bank feed started, so the start date cannot move earlier.';
const MOVE_UNAVAILABLE = "This account's bank feed cannot reach its bank account just now. Try again later, or connect the bank again.";
const NOT_LOAN = 'Only a loan account has loan details.';
const UNREACHABLE = 'openfeed did not answer. Try again in a few minutes.';
const START_LOCKED = 'The starting balance is reconciled, so the start date cannot move earlier. Unlock it first.';
/** As BankFeedOptions.TopUpText with the default consent address. */
const TOP_UP = 'https://app.openfeed.au/';

const MONTH_LONG = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'];
/** As the server's BankFeedConnections.When: "7 December 2026, 2:04 pm" (the fixtures' local time stands in for the server's zone). */
const when = (d: Date) => {
  const h = d.getHours();
  return `${d.getDate()} ${MONTH_LONG[d.getMonth()]} ${d.getFullYear()}, ${h % 12 === 0 ? 12 : h % 12}:${String(d.getMinutes()).padStart(2, '0')} ${h < 12 ? 'am' : 'pm'}`;
};

interface Bank { id: string; name: string; maskedNumber: string; institution: string; currentCents: number; availableCents: number; limitCents: number | null }
interface Connection { id: string; state: FixtureConnectionState; since: Date; createdAt: Date; institutions: string[]; banks: Bank[] }
interface Link {
  accountId: string; connectionId: string; bankAccountId: string; name: string; maskedNumber: string; institution: string;
  state: FixtureLinkState; linkedAt: Date; lastPullAt: Date | null; startDate: string;
  currentCents: number | null; availableCents: number | null; limitCents: number | null; unavailable: boolean;
}

export interface BankFeedDeps {
  budgetId: string;
  /** Whether the household seed applies (the household budget only). */
  seeded: boolean;
  seed: FixtureBankFeedLinksSeed;
  isAdmin: () => boolean;
  /** The settings GET's connectReady. */
  connectReady: () => boolean;
  /** Today and now, as the invented server's clock. */
  today: string;
  now: () => Date;
  at: (dayOffset: number, h: number, m: number) => Date;
  newId: (prefix: string) => string;
  account: (id: string) => { id: string; name: string; group: AccountGroup; isClosed: boolean } | undefined;
  hasTransactions: (id: string) => boolean;
  /** Writes a starting balance row on the account. */
  addStartingBalance: (accountId: string, date: string, cents: number) => void;
  /**
   * The account's stored rows dated before `date` and its starting balances wherever they are dated (the objects
   * themselves, so a starting balance can be re-dated).
   */
  rowsToJudge: (accountId: string, date: string) => { date: string; isStartingBalance: boolean; state: string }[];
}

/** As the server's BankFeedReturn.IsInBudget: a path of this budget, no fragment, backslash, `//`, dot segment or `%`. */
function isInBudget(value: unknown, budgetId: string): boolean {
  if (typeof value !== 'string' || !value || value.length > 1000 || !value.startsWith('/b/')) return false;
  for (const c of value) {
    const code = c.charCodeAt(0);
    if (code <= 32 || code >= 0x7f || '\\#"<>`{}|^'.includes(c)) return false;
  }
  const query = value.indexOf('?');
  const path = query < 0 ? value : value.slice(0, query);
  const rest = path.slice(3);
  const slash = rest.indexOf('/');
  if ((slash < 0 ? rest : rest.slice(0, slash)) !== budgetId) return false;
  if (path.includes('//') || path.includes('%')) return false;
  return path.split('/').every((s) => s !== '.' && s !== '..');
}

const dayBefore = (iso: string) => {
  const [y, m, d] = iso.split('-').map(Number) as [number, number, number];
  const x = new Date(Date.UTC(y, m - 1, d - 1));
  return x.toISOString().slice(0, 10);
};

export function fixtureBankFeedLinks(deps: BankFeedDeps) {
  const s = deps.seed;
  // Built inside the call: a production build keeps no top-level fixture data.
  const connections: Connection[] = deps.seeded ? [
    {
      id: 'bc-1', state: s.everydayConnection ?? 'working', since: deps.at(-8, 9, 10), createdAt: deps.at(-8, 9, 10), institutions: ['Example Bank'],
      banks: [
        { id: 'ba-1234', name: 'Everyday', maskedNumber: '••1234', institution: 'Example Bank', currentCents: 482310, availableCents: 471285, limitCents: null },
        { id: 'ba-4410', name: 'Bills Saver', maskedNumber: '••4410', institution: 'Example Bank', currentCents: 295000, availableCents: 295000, limitCents: null },
        { id: 'ba-9032', name: 'Low Rate Card', maskedNumber: '••9032', institution: 'Example Bank', currentCents: -128455, availableCents: 871545, limitCents: 1000000 },
      ],
    },
    {
      id: 'bc-2', state: 'sharingStopped', since: deps.at(-5, 11, 20), createdAt: deps.at(-5, 11, 0), institutions: ['Example Bank'],
      banks: [{ id: 'ba-7781', name: 'Rewards Card', maskedNumber: '••7781', institution: 'Example Bank', currentCents: -64220, availableCents: 935780, limitCents: 1000000 }],
    },
  ] : [];
  // The seeded links started on the first of this month.
  const seedStart = `${deps.today.slice(0, 8)}01`;
  let links: Link[] = deps.seeded ? [
    { accountId: 'everyday', connectionId: 'bc-1', bankAccountId: 'ba-1234', name: 'Everyday', maskedNumber: '••1234', institution: 'Example Bank', state: s.everydayLink ?? 'working', linkedAt: deps.at(-8, 9, 12), startDate: seedStart,
      lastPullAt: s.everydayLink === 'notUpdating' ? deps.at(-1, 16, 2) : deps.at(0, 8, 2), currentCents: 482310, availableCents: 471285, limitCents: null, unavailable: false },
    { accountId: 'card', connectionId: 'bc-2', bankAccountId: 'ba-7781', name: 'Rewards Card', maskedNumber: '••7781', institution: 'Example Bank', state: 'working', linkedAt: deps.at(-5, 11, 2), startDate: seedStart,
      lastPullAt: deps.at(-1, 16, 2), currentCents: -64220, availableCents: 935780, limitCents: 1000000, unavailable: false },
  ] : [];
  if (deps.seeded && s.loanLinked) {
    links.push({ accountId: 'mortgage', connectionId: 'bc-1', bankAccountId: 'ba-4410', name: 'Bills Saver', maskedNumber: '••4410', institution: 'Example Bank', state: 'working', linkedAt: deps.at(-8, 9, 12),
      startDate: seedStart, lastPullAt: deps.at(0, 8, 2), currentCents: null, availableCents: null, limitCents: null, unavailable: true });
  }
  let readAt = deps.at(0, 9, 14);
  let emptyReadsLeft = s.emptyListReads ?? 0;

  const requireAdmin = () => { if (!deps.isAdmin()) throw new ApiError(403, BANK_FEED_ADMIN_ONLY); };
  const connectionOf = (link: Link) => connections.find((c) => c.id === link.connectionId);

  /** As BankFeedLinkView.For: the connection's state when it is not working, otherwise the link's. */
  const view = (link: Link): BankFeedLinkView => {
    const c = connectionOf(link);
    const shown = c?.state ?? 'reconnectNeeded';
    const stopped = shown !== 'working' || link.state !== 'working';
    const [state, words] = shown !== 'working' ? [shown, WORDS[shown]]
      : link.state === 'notUpdating' ? ['notUpdating' as const, `Not updating since ${when(link.lastPullAt ?? link.linkedAt)}.`]
      : [link.state, WORDS[link.state]];
    return {
      state, words, stopped, lastSyncAt: link.lastPullAt?.toISOString() ?? null, startDate: link.startDate,
      institution: link.institution, name: link.name, maskedNumber: link.maskedNumber, topUpUrl: shown === 'creditsOut' ? TOP_UP : null,
      bank: { currentCents: link.currentCents, availableCents: link.availableCents, limitCents: link.limitCents, unavailable: link.unavailable },
    };
  };

  /** The account's feed view, whoever asks: the account list gives it to an admin and its `stopped` to everyone. */
  const viewFor = (accountId: string): BankFeedLinkView | null => {
    const link = links.find((l) => l.accountId === accountId);
    return link ? view(link) : null;
  };

  /** As BankLinking.RequireLinkableAsync. */
  const requireLinkable = (accountId: string) => {
    const a = deps.account(accountId);
    if (!a) throw new ApiError(404, `There is no account with id ${accountId}.`);
    if (!takesBankFeed(a.group)) throw new ApiError(400, KIND, null, 'bank_feed_account_kind');
    if (a.isClosed) throw new ApiError(400, CLOSED, null, 'bank_feed_account_kind');
    if (links.some((l) => l.accountId === accountId)) throw new ApiError(409, ACCOUNT_LINKED, null, 'bank_feed_already_linked');
  };

  /** As BankLinking.PrepareAsync, in its order: the body, the connection, a bank account linked elsewhere, listed, a balance. */
  const prepare = (body: BankLinkRequest, needsBalance: boolean, newAccount: boolean) => {
    if (!body.connectionId) throw new ApiError(400, 'connectionId is required.');
    if (!body.bankAccountId?.trim()) throw new ApiError(400, 'bankAccountId is required.');
    if (!body.startDate) throw new ApiError(400, 'startDate is required.');
    if (body.startDate > deps.today) throw new ApiError(400, START_INVALID, null, 'bank_feed_start_invalid');
    if (!/^[A-Za-z0-9_=-]{1,200}$/.test(body.bankAccountId)) throw new ApiError(409, UNAVAILABLE, null, 'bank_feed_account_unavailable');
    const c = connections.find((x) => x.id === body.connectionId);
    if (!c || c.state !== 'working') throw new ApiError(409, UNAVAILABLE, null, 'bank_feed_account_unavailable');
    if (links.some((l) => l.bankAccountId === body.bankAccountId)) throw new ApiError(409, BANK_LINKED, null, 'bank_feed_already_linked');
    const bank = c.banks.find((b) => b.id === body.bankAccountId);
    if (!bank) throw new ApiError(409, UNAVAILABLE, null, 'bank_feed_account_unavailable');
    if (needsBalance && s.noBalance) throw new ApiError(409, newAccount ? NO_BALANCE_NEW : NO_BALANCE, null, 'bank_feed_no_balance');
    return { c, bank, startDate: body.startDate };
  };

  /** Stages the link and, when the account holds no transactions, its starting balance: the bank's balance (no rows come in here). */
  const commit = (accountId: string, p: ReturnType<typeof prepare>, startingBalance: boolean): BankFeedLinkView => {
    const now = deps.now();
    const link: Link = {
      accountId, connectionId: p.c.id, bankAccountId: p.bank.id, name: p.bank.name, maskedNumber: p.bank.maskedNumber, institution: p.bank.institution,
      state: 'working', linkedAt: now, lastPullAt: now, startDate: p.startDate,
      currentCents: s.noBalance ? null : p.bank.currentCents, availableCents: s.noBalance ? null : p.bank.availableCents,
      limitCents: s.noBalance ? null : p.bank.limitCents, unavailable: !!s.noBalance,
    };
    links.push(link);
    // As BankLinking.OpeningFrom: a loan's is money owed, whichever sign the bank sends it with.
    const opening = deps.account(accountId)?.group === 'loan' ? -Math.abs(p.bank.currentCents) : p.bank.currentCents;
    if (startingBalance && !s.noBalance && opening !== 0) deps.addStartingBalance(accountId, dayBefore(p.startDate), opening);
    return view(link);
  };

  return {
    viewFor,

    /** The linked account's newest posted date (BankLink.NewestPostedDate): here, the day before its last pull; null with no link. */
    newestPostedOf(accountId: string): string | null {
      const link = links.find((l) => l.accountId === accountId);
      if (!link?.lastPullAt) return null;
      const d = new Date(link.lastPullAt.getFullYear(), link.lastPullAt.getMonth(), link.lastPullAt.getDate() - 1);
      return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
    },
    isLinked: (accountId: string): boolean => links.some((l) => l.accountId === accountId),

    /** As AccountService: a linked account keeps its kind until the feed is stopped. */
    refuseKindChange(accountId: string): void {
      if (links.some((l) => l.accountId === accountId)) throw new ApiError(400, KIND_CHANGE, null, 'bank_feed_account_kind');
    },

    /** POST /accounts with `bankLink`, before the account is added: the refusals, then a function that links it. */
    prepareNewAccount(group: AccountGroup, openingCents: number, body: BankLinkRequest): (accountId: string) => void {
      requireAdmin();
      if (!takesBankFeed(group)) throw new ApiError(400, KIND, null, 'bank_feed_account_kind');
      if (group === 'loan') throw new ApiError(400, NEW_LOAN, null, 'bank_feed_account_kind');
      if (openingCents !== 0) throw new ApiError(400, OPENING);
      const p = prepare(body, true, true);
      return (accountId) => { commit(accountId, p, true); };
    },

    connect(body: { returnTo: string }): { authorizationUrl: string } {
      requireAdmin();
      if (!deps.connectReady()) throw new ApiError(409, NOT_SET_UP, null, 'bank_feed_not_set_up');
      if (!isInBudget(body.returnTo, deps.budgetId)) throw new ApiError(400, RETURN_INVALID, null, 'bank_feed_return_invalid');
      // Instead of openfeed's address: straight back, connected.
      return { authorizationUrl: `${body.returnTo}${body.returnTo.includes('?') ? '&' : '?'}bankFeed=connected` };
    },

    listConnections(): BankConnection[] {
      requireAdmin();
      const name = (id: string) => deps.account(id)?.name ?? '';
      return [...connections].sort((a, b) => a.createdAt.getTime() - b.createdAt.getTime() || (a.id < b.id ? -1 : 1)).map((c) => ({
        id: c.id, state: c.state, stateWords: WORDS[c.state], since: c.since.toISOString(), institutions: [...c.institutions],
        links: links.filter((l) => l.connectionId === c.id)
          .map((l) => ({ accountId: l.accountId, accountName: name(l.accountId) }))
          .sort((a, b) => a.accountName.localeCompare(b.accountName, undefined, { sensitivity: 'base' }) || (a.accountId < b.accountId ? -1 : 1)),
      }));
    },

    removeConnection(id: string): void {
      requireAdmin();
      const at = connections.findIndex((c) => c.id === id);
      if (at < 0) throw new ApiError(404, NO_CONNECTION);
      connections.splice(at, 1);
      links = links.filter((l) => l.connectionId !== id);
    },

    listBankAccounts(): BankAccountChoice[] {
      requireAdmin();
      if (!deps.connectReady()) return [];
      if (emptyReadsLeft > 0) { emptyReadsLeft--; return []; }
      readAt = deps.now();
      return connections.filter((c) => c.state === 'working').flatMap((c) => c.banks
        .filter((b) => !links.some((l) => l.bankAccountId === b.id))
        .sort((a, b) => a.institution.localeCompare(b.institution, undefined, { sensitivity: 'base' }) || a.name.localeCompare(b.name, undefined, { sensitivity: 'base' }))
        .map((b) => ({
          connectionId: c.id, bankAccountId: b.id, name: b.name, maskedNumber: b.maskedNumber, institution: b.institution, closed: false,
          currentCents: s.noBalance ? null : b.currentCents, availableCents: s.noBalance ? null : b.availableCents, limitCents: s.noBalance ? null : b.limitCents,
          balanceReadAt: s.noBalance ? null : readAt.toISOString(), balanceUnavailable: !!s.noBalance,
        })));
    },

    link(accountId: string, body: BankLinkRequest): BankFeedLinkView {
      requireAdmin();
      requireLinkable(accountId);
      const needsBalance = !deps.hasTransactions(accountId);
      return commit(accountId, prepare(body, needsBalance, false), needsBalance);
    },

    unlink(accountId: string): void {
      requireAdmin();
      if (!deps.account(accountId)) throw new ApiError(404, `There is no account with id ${accountId}.`);
      if (!links.some((l) => l.accountId === accountId)) throw new ApiError(404, NO_LINK);
      links = links.filter((l) => l.accountId !== accountId);
    },

    /**
     * As BankLinking.MoveStartAsync, in its order: the date, no link, the same date (nothing changes), a later date, history
     * before the start or a reconciled starting balance, a closed account, then the lock and the connection (in the move's
     * own words). The invented bank has nothing in the gap, so no rows come in and a starting balance is only re-dated,
     * which answers moved.
     */
    moveStart(accountId: string, body: { startDate: string }): BankLinkMoved {
      requireAdmin();
      if (!deps.account(accountId)) throw new ApiError(404, `There is no account with id ${accountId}.`);
      if (!body.startDate) throw new ApiError(400, 'startDate is required.');
      if (body.startDate <= '1900-01-01' || body.startDate > '2999-12-31') {
        throw new ApiError(400, 'startDate must be between 1900-01-02 and 2999-12-31.', null, 'bank_feed_start_invalid');
      }
      const link = links.find((l) => l.accountId === accountId);
      if (!link) throw new ApiError(404, NO_LINK);
      if (body.startDate === link.startDate) return { link: view(link), added: 0, startingBalance: 'unchanged' };
      if (body.startDate > link.startDate) throw new ApiError(400, START_LATER, null, 'bank_feed_start_later');
      const before = deps.rowsToJudge(accountId, link.startDate);
      const opening = before[0];
      if (before.length > 1 || (opening && (!opening.isStartingBalance || opening.date !== dayBefore(link.startDate)))) {
        throw new ApiError(409, START_HISTORY, null, 'bank_feed_start_has_history');
      }
      if (opening?.state === 'reconciled') throw new ApiError(409, START_LOCKED, null, 'bank_feed_start_locked');
      if (deps.account(accountId)?.isClosed) throw new ApiError(400, CLOSED, null, 'bank_feed_account_kind');
      if (s.busy) throw new ApiError(409, BUSY, null, 'bank_feed_busy');
      const c = connectionOf(link);
      if (!c || c.state !== 'working' || !c.banks.some((b) => b.id === link.bankAccountId)) {
        throw new ApiError(409, MOVE_UNAVAILABLE, null, 'bank_feed_account_unavailable');
      }
      if (opening) opening.date = dayBefore(body.startDate);
      link.startDate = body.startDate;
      return { link: view(link), added: 0, startingBalance: opening ? 'moved' : 'unchanged' };
    },

    /** As BankLinking.ReadLoanAsync: a refused connection stops in its state, in the move's own words. */
    loanAtBank(accountId: string): LoanAtBank {
      requireAdmin();
      const a = deps.account(accountId);
      if (!a) throw new ApiError(404, `There is no account with id ${accountId}.`);
      const link = links.find((l) => l.accountId === accountId);
      if (!link) throw new ApiError(404, NO_LINK);
      if (a.group !== 'loan') throw new ApiError(400, NOT_LOAN);
      if (s.busy) throw new ApiError(409, BUSY, null, 'bank_feed_busy');
      const c = connectionOf(link);
      if (c && c.state === 'working' && s.syncStops) { c.state = s.syncStops; c.since = deps.now(); }
      if (c?.state !== 'working') throw new ApiError(409, MOVE_UNAVAILABLE, null, 'bank_feed_account_unavailable');
      if (s.openfeedDown) throw new ApiError(502, UNREACHABLE, null, 'bank_feed_unreachable');
      return structuredClone(s.loanAtBank ?? { rates: [{ rateBasisPoints: 524, kind: 'variable' }], minRepaymentCents: 298000, frequency: 'monthly', nextRepayment: '2026-12-21' });
    },

    sync(accountId: string): BankFeedLinkView {
      requireAdmin();
      const link = links.find((l) => l.accountId === accountId);
      if (!link) throw new ApiError(404, NO_LINK);
      if (s.busy) throw new ApiError(409, BUSY, null, 'bank_feed_busy');
      // A pull only runs on a working connection that answers; the answer is the view either way, as the server's is.
      const c = connectionOf(link);
      if (c && c.state === 'working' && s.syncStops) { c.state = s.syncStops; c.since = deps.now(); return view(link); }
      if (s.openfeedDown) return view(link);
      // A successful one clears temporary trouble.
      if (c?.state === 'working' && link.state !== 'noLongerShared') {
        link.lastPullAt = deps.now();
        link.state = 'working';
      }
      return view(link);
    },
  };
}
