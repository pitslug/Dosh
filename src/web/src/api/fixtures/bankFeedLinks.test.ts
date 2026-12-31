import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID, type FixtureOptions } from '.';

// The server's words and codes for bank feed step 2 (docs/SPEC.md 4.18), copied here and checked against the server's
// own files on disk below, so a change on either side fails.
const WORKING = 'Working.';
const AWAITING = 'Waiting for sharing to be agreed at openfeed.';
const RECONNECT = 'Reconnect needed.';
const SHARING_STOPPED = 'Sharing was stopped at openfeed.';
const CREDITS_OUT = 'openfeed credits ran out. Top up at openfeed.';
const NO_LONGER_SHARED = 'This account is no longer shared.';
const NO_CONNECTION = 'There is no bank connection with that id.';
const KIND = 'Only cash accounts, cards and loans can take a bank feed.';
const CLOSED = 'Only an open account can take a bank feed. Reopen it first.';
const ACCOUNT_LINKED = 'This account already has a bank feed.';
const BANK_LINKED = 'That bank account already feeds an account in this budget.';
const NO_BALANCE_NEW = 'The bank did not give a current balance for this account. Try again later, or create the account without a bank feed.';
const NO_BALANCE = 'The bank did not give a current balance for this account. Try again later.';
const START_INVALID = 'The start date cannot be after today.';
const UNAVAILABLE = 'That bank account cannot be linked now. Choose it again from the list, or connect the bank again.';
const ADMIN_ONLY = 'Only an administrator can manage bank feeds.';
const NOT_SET_UP = 'Set up the bank feed in Settings first.';
const RETURN_INVALID = 'Return to a page of this budget.';
const BUSY = 'This bank feed is already being updated.';
const NO_LINK = 'That account has no bank feed.';
const APP_MISSING = 'Send both the client ID and the App ID. To clear them, send both empty.';
const KIND_CHANGE = 'This account has a bank feed. Stop the feed before changing its kind.';
const START_LATER = 'The start date can only move earlier.';
const START_HISTORY = 'This account has its own starting balance or transactions from before its bank feed started, so the start date cannot move earlier.';
const MOVE_UNAVAILABLE = "This account's bank feed cannot reach its bank account just now. Try again later, or connect the bank again.";
const MOVE_TOO_LARGE = 'The starting balance would be too large, so the start date cannot move earlier.';
const START_LOCKED = 'The starting balance is reconciled, so the start date cannot move earlier. Unlock it first.';
const NOT_LOAN = 'Only a loan account has loan details.';
const UNREACHABLE = 'openfeed did not answer. Try again in a few minutes.';
const APP_SHAPE = "The client ID starts with app- and the App ID is the plain ID openfeed showed beside it. Copy both from openfeed's developer portal.";

/** The server's bank feed files, read from disk (Node's types are not in the client's build, hence the casts). */
async function serverSource(): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return ['BankFeedConnections.cs', 'BankLinking.cs', 'BankFeedConnectEndpoints.cs', 'BankFeedSyncEndpoint.cs', 'BankFeedEndpoints.cs']
    .map((f) => fs.readFileSync(`${cwd}/../Api/BankFeed/${f}`, 'utf8')).join(' ');
}

const CLIENT_ID = 'app-3f6c2a9e-0b41-4d7a-9c55-1e8f20d4b7a6';
const APP_ID = '3f6c2a9e-0b41-4d7a-9c55-1e8f20d4b7a6';
const READY: FixtureOptions['bankFeed'] = { keys: 'ready', clientId: CLIENT_ID, appId: APP_ID };
const admin = (extra: FixtureOptions = {}) => createFixtureApi({ signedIn: true, viewer: 'admin', bankFeed: READY, ...extra });
const home = (extra: FixtureOptions = {}) => admin(extra).forBudget(FIXTURE_BUDGET_ID);
/** The item, failing the test when it is missing. */
function must<T>(v: T | undefined): T {
  if (v === undefined) throw new Error('missing');
  return v;
}
const problem = (status: number, code: string | null, message: string) => ({ status, code, message });

describe('fixture bank feed links', () => {
  it('copies every word from the server’s own source, as one whole string literal there', async () => {
    const source = await serverSource();
    for (const words of [WORKING, AWAITING, RECONNECT, SHARING_STOPPED, CREDITS_OUT, NO_LONGER_SHARED, NO_CONNECTION, KIND, CLOSED,
      ACCOUNT_LINKED, BANK_LINKED, NO_BALANCE_NEW, NO_BALANCE, START_INVALID, UNAVAILABLE, ADMIN_ONLY, NOT_SET_UP, RETURN_INVALID, BUSY,
      NO_LINK, APP_MISSING, APP_SHAPE, KIND_CHANGE, START_LATER, START_HISTORY, START_LOCKED, MOVE_UNAVAILABLE, MOVE_TOO_LARGE, NOT_LOAN, UNREACHABLE]) {
      expect(source, words).toContain(`"${words}"`);
    }
    expect(source).toContain('$"Not updating since {');
    for (const code of ['bank_feed_account_kind', 'bank_feed_already_linked', 'bank_feed_no_balance', 'bank_feed_start_invalid',
      'bank_feed_account_unavailable', 'bank_feed_not_set_up', 'bank_feed_return_invalid', 'bank_feed_busy', 'bank_feed_app_invalid',
      'bank_feed_start_later', 'bank_feed_start_has_history', 'bank_feed_start_locked']) {
      expect(source, code).toContain(`"${code}"`);
    }
  });

  it('gives an admin each linked account’s feed view and everyone the stopped flag', async () => {
    const accounts = await home().listAccounts();
    const everyday = accounts.find((a) => a.id === 'everyday');
    const card = accounts.find((a) => a.id === 'card');
    expect(everyday?.bankFeed).toMatchObject({ state: 'working', words: WORKING, stopped: false, bank: { currentCents: 482310, availableCents: 471285, limitCents: null, unavailable: false } });
    expect(everyday?.bankFeedStopped).toBe(false);
    expect(card?.bankFeed).toMatchObject({ state: 'sharingStopped', words: SHARING_STOPPED, stopped: true });
    expect(card?.bankFeedStopped).toBe(true);
    expect(accounts.find((a) => a.id === 'bills')).toMatchObject({ bankFeed: null, bankFeedStopped: false });

    const member = createFixtureApi({ signedIn: true, viewer: 'member', bankFeed: READY }).forBudget(FIXTURE_BUDGET_ID);
    const seen = await member.listAccounts();
    expect(seen.find((a) => a.id === 'card')).toMatchObject({ bankFeed: null, bankFeedStopped: true });
    expect(seen.find((a) => a.id === 'everyday')).toMatchObject({ bankFeed: null, bankFeedStopped: false });
  });

  it('names the bank account from the link, never its id, and gives the top-up address only while credits ran out', async () => {
    const everyday = (await home().listAccounts()).find((a) => a.id === 'everyday');
    expect(everyday?.bankFeed).toMatchObject({ institution: 'Example Bank', name: 'Everyday', maskedNumber: '••1234', topUpUrl: null });
    expect(JSON.stringify(everyday)).not.toContain('ba-1234');
    const out = (await home({ bankFeedLinks: { everydayConnection: 'creditsOut' } }).listAccounts()).find((a) => a.id === 'everyday');
    expect(out?.bankFeed?.topUpUrl).toBe('https://app.openfeed.au/');
  });

  it('answers Sync now with the link view whether or not a pull ran: unchanged when openfeed is down or the connection stopped', async () => {
    const before = (await home().listAccounts()).find((a) => a.id === 'everyday')?.bankFeed?.lastSyncAt;
    const down = await home({ bankFeedLinks: { openfeedDown: true } }).syncBank('everyday');
    expect(down).toMatchObject({ state: 'working', stopped: false, lastSyncAt: before });
    const stopped = await home({ bankFeedLinks: { everydayConnection: 'reconnectNeeded' } }).syncBank('everyday');
    expect(stopped).toMatchObject({ state: 'reconnectNeeded', stopped: true, lastSyncAt: before });
    const stops = await home({ bankFeedLinks: { syncStops: 'sharingStopped' } }).syncBank('everyday');
    expect(stops).toMatchObject({ state: 'sharingStopped', words: SHARING_STOPPED, stopped: true, lastSyncAt: before });
  });

  it('refuses a change of kind on a linked account, as the server does', async () => {
    await expect(home().updateAccount('everyday', { group: 'credit' })).rejects.toMatchObject(problem(400, 'bank_feed_account_kind', KIND_CHANGE));
  });

  it('seeds each state, with the server’s words and a not-updating time from the link’s last pull', async () => {
    const states: [NonNullable<FixtureOptions['bankFeedLinks']>, string, string][] = [
      [{ everydayConnection: 'reconnectNeeded' }, 'reconnectNeeded', RECONNECT],
      [{ everydayConnection: 'creditsOut' }, 'creditsOut', CREDITS_OUT],
      [{ everydayLink: 'noLongerShared' }, 'noLongerShared', NO_LONGER_SHARED],
    ];
    for (const [seed, state, words] of states) {
      const everyday = (await home({ bankFeedLinks: seed }).listAccounts()).find((a) => a.id === 'everyday');
      expect(everyday?.bankFeed).toMatchObject({ state, words, stopped: true });
      expect(everyday?.bankFeedStopped).toBe(true);
    }
    const late = (await home({ bankFeedLinks: { everydayLink: 'notUpdating' } }).listAccounts()).find((a) => a.id === 'everyday');
    expect(late?.bankFeed?.state).toBe('notUpdating');
    expect(late?.bankFeed?.words).toMatch(/^Not updating since \d{1,2} [A-Z][a-z]+ \d{4}, \d{1,2}:\d{2} (am|pm)\.$/);
  });

  it('lists the connections with their words, institutions and linked accounts, and removes one keeping its rows', async () => {
    const b = home();
    const list = await b.listBankConnections();
    expect(list.map((c) => [c.state, c.stateWords, c.institutions, c.links.map((l) => l.accountName)])).toEqual([
      ['working', WORKING, ['Example Bank'], ['Everyday']],
      ['sharingStopped', SHARING_STOPPED, ['Example Bank'], ['Credit card']],
    ]);
    const before = (await b.getRegister('card', { includeReconciled: true })).transactions.length;
    await b.removeBankConnection(must(list[1]).id);
    expect((await b.listBankConnections()).map((c) => c.state)).toEqual(['working']);
    expect((await b.listAccounts()).find((a) => a.id === 'card')).toMatchObject({ bankFeed: null, bankFeedStopped: false });
    expect((await b.getRegister('card', { includeReconciled: true })).transactions.length).toBe(before);
    await expect(b.removeBankConnection(must(list[1]).id)).rejects.toMatchObject(problem(404, null, NO_CONNECTION));
  });

  it('lists the unlinked bank accounts of working connections with their balances as served', async () => {
    const choices = await home().listBankAccounts();
    expect(choices.map((c) => [c.institution, c.name, c.maskedNumber, c.currentCents, c.limitCents])).toEqual([
      ['Example Bank', 'Bills Saver', '••4410', 295000, null],
      ['Example Bank', 'Low Rate Card', '••9032', -128455, 1000000],
    ]);
    expect(choices.every((c) => !c.balanceUnavailable && c.balanceReadAt !== null)).toBe(true);
    // Not set up: nothing is listed, as the server answers.
    expect(await createFixtureApi({ signedIn: true, viewer: 'admin', bankFeed: { keys: 'ready' } }).forBudget(FIXTURE_BUDGET_ID).listBankAccounts()).toEqual([]);
    expect(await admin().forBudget(FIXTURE_SECOND_BUDGET_ID).listBankAccounts()).toEqual([]);
  });

  it('is for an admin only, with the filter’s words', async () => {
    const member = createFixtureApi({ signedIn: true, viewer: 'member', bankFeed: READY }).forBudget(FIXTURE_BUDGET_ID);
    const forbidden = problem(403, null, ADMIN_ONLY);
    await expect(member.listBankConnections()).rejects.toMatchObject(forbidden);
    await expect(member.listBankAccounts()).rejects.toMatchObject(forbidden);
    await expect(member.connectBank({ returnTo: `/b/${FIXTURE_BUDGET_ID}/budget` })).rejects.toMatchObject(forbidden);
    await expect(member.syncBank('everyday')).rejects.toMatchObject(forbidden);
    await expect(member.unlinkBank('everyday')).rejects.toMatchObject(forbidden);
  });

  it('connects back to the page asked for, never to openfeed, and refuses as the server does', async () => {
    const b = home();
    const page = `/b/${FIXTURE_BUDGET_ID}/accounts/everyday?bankFeedFor=everyday`;
    const { authorizationUrl } = await b.connectBank({ returnTo: page });
    expect(authorizationUrl).toBe(`${page}&bankFeed=connected`);
    await expect(b.connectBank({ returnTo: '/b/other/budget' })).rejects.toMatchObject(problem(400, 'bank_feed_return_invalid', RETURN_INVALID));
    await expect(b.connectBank({ returnTo: `/b/${FIXTURE_BUDGET_ID}/../x` })).rejects.toMatchObject(problem(400, 'bank_feed_return_invalid', RETURN_INVALID));
    const notReady = createFixtureApi({ signedIn: true, viewer: 'admin', bankFeed: { keys: 'ready', clientId: CLIENT_ID } }).forBudget(FIXTURE_BUDGET_ID);
    await expect(notReady.connectBank({ returnTo: page })).rejects.toMatchObject(problem(409, 'bank_feed_not_set_up', NOT_SET_UP));
  });

  it('links an existing account, writing a starting balance only when it holds no transactions', async () => {
    const b = home();
    const saver = must((await b.listBankAccounts())[0]);
    const empty = await b.createAccount({ name: 'Spare cash', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    const view = await b.linkBank(empty.id, { connectionId: saver.connectionId, bankAccountId: saver.bankAccountId, startDate: '2026-12-01' });
    expect(view).toMatchObject({ state: 'working', words: WORKING, stopped: false, bank: { currentCents: 295000 } });
    const rows = (await b.getRegister(empty.id, { includeReconciled: true })).transactions;
    expect(rows).toHaveLength(1);
    expect(rows[0]).toMatchObject({ date: '2026-11-30', amountCents: 295000, isStartingBalance: true });
    expect((await b.listBankAccounts()).map((c) => c.name)).toEqual(['Low Rate Card']);
    expect(must((await b.listBankConnections())[0]).links.map((l) => l.accountName)).toEqual(['Everyday', 'Spare cash']);
  });

  it('refuses a link in the server’s order, with its codes and words', async () => {
    const b = home();
    const saver = must((await b.listBankAccounts())[0]);
    const body = { connectionId: saver.connectionId, bankAccountId: saver.bankAccountId, startDate: '2026-12-01' };
    const house = await b.createAccount({ name: 'House', group: 'tracking', trackingKind: 'property', openingCents: 0, asAt: '2026-12-01' });
    await expect(b.linkBank(house.id, body)).rejects.toMatchObject(problem(400, 'bank_feed_account_kind', KIND));
    await expect(b.linkBank('oldsave', body)).rejects.toMatchObject(problem(400, 'bank_feed_account_kind', CLOSED));
    await expect(b.linkBank('everyday', body)).rejects.toMatchObject(problem(409, 'bank_feed_already_linked', ACCOUNT_LINKED));
    await expect(b.linkBank('bills', { ...body, startDate: '2026-12-11' })).rejects.toMatchObject(problem(400, 'bank_feed_start_invalid', START_INVALID));
    await expect(b.linkBank('bills', { ...body, bankAccountId: 'ba-1234' })).rejects.toMatchObject(problem(409, 'bank_feed_already_linked', BANK_LINKED));
    await expect(b.linkBank('bills', { ...body, bankAccountId: 'ba-0000' })).rejects.toMatchObject(problem(409, 'bank_feed_account_unavailable', UNAVAILABLE));
    const noBalance = home({ bankFeedLinks: { noBalance: true } });
    const spare = await noBalance.createAccount({ name: 'Spare cash', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    await expect(noBalance.linkBank(spare.id, body)).rejects.toMatchObject(problem(409, 'bank_feed_no_balance', NO_BALANCE));
    await expect(noBalance.createAccount({ name: 'New saver', group: 'cash', openingCents: 0, asAt: '2026-12-01', bankLink: body }))
      .rejects.toMatchObject(problem(409, 'bank_feed_no_balance', NO_BALANCE_NEW));
  });

  it('creates a new account and its link in one write, the starting balance from the bank', async () => {
    const b = home();
    const card = must((await b.listBankAccounts())[1]);
    const made = await b.createAccount({ name: 'Low rate', group: 'credit', openingCents: 0, asAt: '2026-12-10',
      bankLink: { connectionId: card.connectionId, bankAccountId: card.bankAccountId, startDate: '2026-12-01' } });
    expect(made).toMatchObject({ name: 'Low rate', balanceCents: -128455, bankFeedStopped: false, bankFeed: { state: 'working' } });
    await expect(b.createAccount({ name: 'Loan', group: 'loan', openingCents: 0, asAt: '2026-12-10',
      bankLink: { connectionId: card.connectionId, bankAccountId: 'ba-4410', startDate: '2026-12-01' } }))
      .rejects.toMatchObject(problem(400, null, 'A loan needs its terms: rateBasisPoints, repaymentCents, frequency and nextDue.'));
    // As on the server, everything the request itself gets wrong is refused before the bank is asked: this bank account is not there.
    const loan = { rateBasisPoints: 500, repaymentCents: 80000, frequency: 'monthly' as const, nextDue: '2026-12-21', offsetAccountId: null };
    const wrong = (terms: object) => b.createAccount({ name: 'Loan', group: 'loan', openingCents: 0, asAt: '2026-12-10', loan: { ...loan, ...terms },
      bankLink: { connectionId: card.connectionId, bankAccountId: 'not-there', startDate: '2026-12-01' } });
    await expect(wrong({ rateBasisPoints: 20000 })).rejects.toMatchObject(problem(400, null, 'A loan rate must be between 0% and 100%.'));
    await expect(wrong({ nextDue: undefined })).rejects.toMatchObject(problem(400, null, 'loan.nextDue is required.'));
    await expect(wrong({ offsetAccountId: 'nope' })).rejects.toMatchObject(problem(400, null, 'There is no account with id nope.'));
    await expect(wrong({})).rejects.toMatchObject({ status: 409 });
    await expect(b.createAccount({ name: 'House', group: 'tracking', trackingKind: 'property', openingCents: 0, asAt: '2026-12-10',
      bankLink: { connectionId: card.connectionId, bankAccountId: 'ba-4410', startDate: '2026-12-01' } }))
      .rejects.toMatchObject(problem(400, 'bank_feed_account_kind', KIND));
  });

  it('links a loan that already exists: one with rows gets no starting balance, one with none owes what the bank holds, whichever sign it comes with', async () => {
    const b = home();
    const [saver, card] = await b.listBankAccounts();
    const start = { startDate: '2026-12-01' };
    const before = (await b.getRegister('mortgage', { includeReconciled: true })).transactions.length;
    expect(await b.linkBank('mortgage', { connectionId: must(saver).connectionId, bankAccountId: must(saver).bankAccountId, ...start })).toMatchObject({ state: 'working' });
    expect((await b.getRegister('mortgage', { includeReconciled: true })).transactions.length).toBe(before);
    await b.unlinkBank('mortgage');

    const loan = { rateBasisPoints: 550, repaymentCents: 50000, frequency: 'monthly' as const, nextDue: '2026-12-21', offsetAccountId: null };
    for (const [i, choice] of [must(saver), must(card)].entries()) {
      const made = await b.createAccount({ name: `Car loan ${i}`, group: 'loan', openingCents: 0, asAt: '2026-12-01', loan });
      await b.linkBank(made.id, { connectionId: choice.connectionId, bankAccountId: choice.bankAccountId, ...start });
      const rows = (await b.getRegister(made.id, { includeReconciled: true })).transactions;
      expect(rows.map((t) => [t.date, t.amountCents, t.isStartingBalance])).toEqual([['2026-11-30', -Math.abs(choice.currentCents ?? 0), true]]);
    }
  });

  it('unlinks keeping the rows, and syncs, answering busy while a pull runs', async () => {
    const b = home();
    const synced = await b.syncBank('everyday');
    expect(synced).toMatchObject({ state: 'working', words: WORKING });
    expect(synced.lastSyncAt).not.toBeNull();
    await expect(home({ bankFeedLinks: { busy: true } }).syncBank('everyday')).rejects.toMatchObject(problem(409, 'bank_feed_busy', BUSY));
    const before = (await b.getRegister('everyday', { includeReconciled: true })).transactions.length;
    await b.unlinkBank('everyday');
    expect((await b.listAccounts()).find((a) => a.id === 'everyday')).toMatchObject({ bankFeed: null, bankFeedStopped: false });
    expect((await b.getRegister('everyday', { includeReconciled: true })).transactions.length).toBe(before);
    await expect(b.unlinkBank('everyday')).rejects.toMatchObject(problem(404, null, NO_LINK));
    await expect(b.syncBank('everyday')).rejects.toMatchObject(problem(404, null, NO_LINK));
  });

  it('moves a link’s start date earlier, re-dating its starting balance, and refuses as the server does', async () => {
    const b = home();
    const made = await b.createAccount({ name: 'Moved', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    const saver = must((await b.listBankAccounts()).find((c) => c.name === 'Bills Saver'));
    expect(await b.linkBank(made.id, { connectionId: saver.connectionId, bankAccountId: saver.bankAccountId, startDate: '2026-12-01' }))
      .toMatchObject({ startDate: '2026-12-01' });
    expect(await b.moveBankStart(made.id, { startDate: '2026-12-01' })).toMatchObject({ added: 0, startingBalance: 'unchanged', link: { startDate: '2026-12-01' } });
    await expect(b.moveBankStart(made.id, { startDate: '2026-12-02' })).rejects.toMatchObject(problem(400, 'bank_feed_start_later', START_LATER));
    await expect(b.moveBankStart(made.id, { startDate: '1900-01-01' })).rejects.toMatchObject({ status: 400, code: 'bank_feed_start_invalid' });
    await expect(home({ bankFeedLinks: { busy: true } }).moveBankStart('everyday', { startDate: '2026-11-01' }))
      .rejects.toMatchObject(problem(409, 'bank_feed_start_has_history', START_HISTORY));

    // An account's own opening row on the start date: nothing is before it, but moving would make a second starting balance.
    const own = await b.createAccount({ name: 'Own opening', group: 'cash', openingCents: 5000, asAt: '2026-12-01' });
    const card = must((await b.listBankAccounts()).find((c) => c.name === 'Low Rate Card'));
    await b.linkBank(own.id, { connectionId: card.connectionId, bankAccountId: card.bankAccountId, startDate: '2026-12-01' });
    await expect(b.moveBankStart(own.id, { startDate: '2026-11-20' })).rejects.toMatchObject(problem(409, 'bank_feed_start_has_history', START_HISTORY));

    // A re-dated starting balance answers moved.
    expect(await b.moveBankStart(made.id, { startDate: '2026-11-20' })).toMatchObject({ added: 0, startingBalance: 'moved', link: { startDate: '2026-11-20' } });
    const rows = (await b.getRegister(made.id, { includeReconciled: true })).transactions;
    expect(rows.map((t) => t.date)).toEqual(['2026-11-19']);
    await b.reconcileAccount(made.id, { bankBalanceCents: (await b.listAccounts()).find((a) => a.id === made.id)?.balanceCents ?? 0, addBalancingTransaction: false });
    await expect(b.moveBankStart(made.id, { startDate: '2026-11-10' })).rejects.toMatchObject(problem(409, 'bank_feed_start_locked', START_LOCKED));
    await expect(b.moveBankStart('bills', { startDate: '2026-11-10' })).rejects.toMatchObject(problem(404, null, NO_LINK));
    await expect(admin({ viewer: 'member' }).forBudget(FIXTURE_BUDGET_ID).moveBankStart(made.id, { startDate: '2026-11-10' }))
      .rejects.toMatchObject({ status: 403 });
  });

  it('refuses a move on a closed account or a connection that stopped, with the move’s own words', async () => {
    // A fed account with no rows at all (its starting balance deleted), so only the clause tested is true.
    const fedAndEmpty = async (b: ReturnType<typeof home>, name: string) => {
      const made = await b.createAccount({ name, group: 'cash', openingCents: 0, asAt: '2026-12-01' });
      const saver = must((await b.listBankAccounts()).find((c) => c.name === 'Bills Saver'));
      await b.linkBank(made.id, { connectionId: saver.connectionId, bankAccountId: saver.bankAccountId, startDate: '2026-12-01' });
      for (const t of (await b.getRegister(made.id, { includeReconciled: true })).transactions) await b.deleteTransaction(t.id);
      return made.id;
    };
    const b = home();
    const closed = await fedAndEmpty(b, 'Closed fed');
    await b.closeAccount(closed);
    await expect(b.moveBankStart(closed, { startDate: '2026-11-10' })).rejects.toMatchObject(problem(400, 'bank_feed_account_kind', CLOSED));

    const stopping = home({ bankFeedLinks: { syncStops: 'reconnectNeeded' } });
    const stopped = await fedAndEmpty(stopping, 'Stopped fed');
    await stopping.syncBank(stopped);
    await expect(stopping.moveBankStart(stopped, { startDate: '2026-11-10' })).rejects.toMatchObject(problem(409, 'bank_feed_account_unavailable', MOVE_UNAVAILABLE));
  });

  it('saves the app IDs lower-cased and says when connecting is ready, refusing a bad pair with the server’s words', async () => {
    const api = createFixtureApi({ signedIn: true, viewer: 'admin', bankFeed: { keys: 'ready' } });
    expect(await api.getBankFeed()).toMatchObject({ clientId: '', appId: '', connectReady: false });
    expect(await api.setBankFeedApp({ clientId: ` ${CLIENT_ID.toUpperCase()} `, appId: APP_ID })).toMatchObject({ clientId: CLIENT_ID, appId: APP_ID, connectReady: true });
    await expect(api.setBankFeedApp({ clientId: 'app-x', appId: APP_ID })).rejects.toMatchObject(problem(400, 'bank_feed_app_invalid', APP_SHAPE));
    await expect(api.setBankFeedApp({ clientId: CLIENT_ID } as never)).rejects.toMatchObject(problem(400, 'bank_feed_app_invalid', APP_MISSING));
    expect(await api.setBankFeedApp({ clientId: '', appId: '' })).toMatchObject({ clientId: '', appId: '', connectReady: false });
  });

  it('reads a linked loan at its bank, refusing as the server does, in its order', async () => {
    const linked = async (extra: FixtureOptions['bankFeedLinks'] = {}) => {
      const b = home({ bankFeedLinks: extra });
      const saver = must((await b.listBankAccounts())[0]);
      await b.linkBank('mortgage', { connectionId: saver.connectionId, bankAccountId: saver.bankAccountId, startDate: '2026-12-01' });
      return b;
    };
    expect(await (await linked()).readLoanAtBank('mortgage')).toEqual({
      rates: [{ rateBasisPoints: 524, kind: 'variable' }], minRepaymentCents: 298000, frequency: 'monthly', nextRepayment: '2026-12-21' });
    await expect(home().readLoanAtBank('mortgage')).rejects.toMatchObject(problem(404, null, NO_LINK));
    await expect(home().readLoanAtBank('everyday')).rejects.toMatchObject(problem(400, null, NOT_LOAN));
    await expect((await linked({ busy: true })).readLoanAtBank('mortgage')).rejects.toMatchObject(problem(409, 'bank_feed_busy', BUSY));
    await expect((await linked({ openfeedDown: true })).readLoanAtBank('mortgage')).rejects.toMatchObject(problem(502, 'bank_feed_unreachable', UNREACHABLE));
    const stopping = await linked({ syncStops: 'creditsOut' });
    await expect(stopping.readLoanAtBank('mortgage')).rejects.toMatchObject(problem(409, 'bank_feed_account_unavailable', MOVE_UNAVAILABLE));
    expect((await stopping.listAccounts()).find((a) => a.id === 'mortgage')?.bankFeed?.state).toBe('creditsOut');
    const member = createFixtureApi({ signedIn: true, viewer: 'member', bankFeed: READY }).forBudget(FIXTURE_BUDGET_ID);
    await expect(member.readLoanAtBank('mortgage')).rejects.toMatchObject(problem(403, null, ADMIN_ONLY));
  });
});
