using System.Data;
using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Ingest;
using Budgeting.Api.Logging;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.BankFeed;

/// <summary>What links a bank account to a Dosh account (docs/SPEC.md 4.18 "Link"): the body of <c>PUT /accounts/{id}/bank-link</c> and <c>bankLink</c> on <c>POST /accounts</c>.</summary>
public sealed record BankLinkInput(Guid? ConnectionId, string? BankAccountId, DateOnly? StartDate);

/// <summary>The body of <c>PATCH /accounts/{id}/bank-link</c> (docs/SPEC.md 4.18 "Move the start date earlier").</summary>
public sealed record BankLinkStartInput(DateOnly? StartDate);

/// <summary>Move the start date earlier's answer: the link view, the rows added and what happened to the starting balance.</summary>
public sealed record BankLinkMoved(BankFeedLinkView Link, int Added, string StartingBalance);

/// <summary>
/// Linking a bank account to a Dosh account (docs/SPEC.md 4.18 "Link"), on a new account (<c>POST /accounts</c> with
/// <c>bankLink</c>) or an existing one (<c>PUT /accounts/{id}/bank-link</c>), in three steps the caller runs in order:
/// <list type="number">
/// <item><see cref="PrepareAsync"/> takes the connection's <see cref="BankFeedLocks"/> lock (held until the prepared link is
/// disposed), renews the access token through the pull's own <see cref="BankFeedPuller.RenewAsync"/> (a rotated refresh
/// token is saved there at once, and a refusal sets the connection's state as a pull would), lists the grant's accounts (the
/// bank account must be listed, and only a listed id is ever put in a request path), reads the bank's balance and every
/// posted transaction from the start date. It stages nothing, so nothing of the link rides on those saves.</item>
/// <item><see cref="StageAsync"/> stages the link, its rows (through <see cref="IngestService.LoadFedLookupsAsync"/> once
/// and <see cref="IngestService.AddFedAsync"/>) and, only when the Dosh account holds no transactions, the starting balance
/// row: the bank's current balance (a loan's as money owed, docs/SPEC.md 4.22) less the rows created, dated the day before the start date. It raises the connection's
/// <see cref="BankConnection.Revision"/>, so a Remove racing the link fails one of the two, and holds an existing account's
/// <see cref="Account.IsClosed"/>.</item>
/// <item><see cref="SaveAsync"/> is the one save of the account (when new), the link, its rows and the starting balance.</item>
/// </list>
/// The caller runs the last two through <see cref="CommitAsync"/>, in one serialisable transaction that first reads the
/// account's kind and state again, so a kind change or close landing while the bank was read refuses the link, and a
/// concurrent one clashes (409 <c>bank_feed_busy</c>). The renewal stays outside it: its token save comes first, on its own.
/// Every writer or remover of a connection or its links (the pull, Link, Unlink, Remove connection) holds the connection's
/// lock, so within one process none of them race.
/// Refusals throw <see cref="ApiProblem"/> with the codes SPEC 4.18 lists. No detail names an account, a bank account, an
/// amount or a payee, and the log carries ids and counts only. No undo step is recorded.
/// </summary>
public sealed class BankLinking(AppDbContext db, BankFeedKeys keys, BankFeedPuller puller, OpenfeedClient client, BankFeedLocks locks,
    IngestService ingest, TimeProvider time, ILoggerFactory loggers, BankFeedOptions options, FileImport.FileImportGates fileGates)
{
    public const string KindCode = "bank_feed_account_kind";
    public const string KindText = "Only cash accounts, cards and loans can take a bank feed.";
    public const string NewLoanText = "Add the loan first, then connect its bank account.";
    public const string ClosedText = "Only an open account can take a bank feed. Reopen it first.";
    public const string KindChangeText = "This account has a bank feed. Stop the feed before changing its kind.";

    public const string AlreadyLinkedCode = "bank_feed_already_linked";
    public const string AccountLinkedText = "This account already has a bank feed.";
    public const string BankLinkedText = "That bank account already feeds an account in this budget.";
    public const string RacedText = "This account or that bank account was given a bank feed at the same time. Nothing was saved.";

    public const string NoBalanceCode = "bank_feed_no_balance";
    public const string NoBalanceText = "The bank did not give a current balance for this account. Try again later, or create the account without a bank feed.";
    public const string NoBalanceExistingText = "The bank did not give a current balance for this account. Try again later.";

    public const string StartInvalidCode = "bank_feed_start_invalid";
    public const string StartInvalidText = "The start date cannot be after today.";

    public const string StartLaterCode = "bank_feed_start_later";
    public const string StartLaterText = "The start date can only move earlier.";
    public const string StartHistoryCode = "bank_feed_start_has_history";
    public const string StartHistoryText = "This account has its own starting balance or transactions from before its bank feed started, so the start date cannot move earlier.";
    public const string StartLockedCode = "bank_feed_start_locked";
    public const string StartLockedText = "The starting balance is reconciled, so the start date cannot move earlier. Unlock it first.";

    public const string MoveUnavailableText = "This account's bank feed cannot reach its bank account just now. Try again later, or connect the bank again.";
    public const string NotLoanText = "Only a loan account has loan details.";
    public const string MoveTooLargeText = "The starting balance would be too large, so the start date cannot move earlier.";

    /// <summary>What Move the start date earlier did with the starting balance (the answer's <c>startingBalance</c>).</summary>
    public const string MovedMoved = "moved", MovedRemoved = "removed", MovedWritten = "written", MovedUnchanged = "unchanged";

    public const string UnavailableCode = "bank_feed_account_unavailable";
    public const string UnavailableText = "That bank account cannot be linked now. Choose it again from the list, or connect the bank again.";

    public const string ForbiddenText = "Only an administrator can manage bank feeds.";
    public const string OpeningText = "A new account with a bank feed takes its starting balance from the bank: leave openingCents out.";

    private const char LineBreak = (char)10;
    private readonly ILogger _logger = loggers.CreateLogger(AppEvents.BankFeedCategory);

    /// <summary>The kinds of account that may take a bank feed: cash accounts, cards and loans (docs/SPEC.md 4.22), never a tracking account.</summary>
    public static bool TakesFeed(AccountGroup group) => group is AccountGroup.Cash or AccountGroup.Credit or AccountGroup.Loan;

    /// <summary>
    /// The account's balance that a bank's current balance means, for the starting balance: as the bank sends it, except on a
    /// loan, where it is money owed whichever sign it comes with (docs/SPEC.md 4.22: that sign is not documented). A bank's
    /// figure is within <see cref="Import.ImportPlanner.MaxCents"/> (<see cref="FeedAmounts"/>), so turning it round cannot overflow.
    /// </summary>
    private static long OpeningFrom(AccountGroup group, long currentCents) => group == AccountGroup.Loan && currentCents > 0 ? -currentCents : currentCents;

    /// <summary>An existing account may be linked: one that takes a feed (<see cref="TakesFeed"/>), open, and not linked already.</summary>
    internal async Task RequireLinkableAsync(Account account, CancellationToken ct)
    {
        if (!TakesFeed(account.Group)) throw ApiProblem.BadInput(KindText, KindCode);
        if (account.IsClosed) throw ApiProblem.BadInput(ClosedText, KindCode);
        if (await db.Set<BankLink>().AnyAsync(l => l.AccountId == account.Id, ct)) throw ApiProblem.Conflict(AccountLinkedText, AlreadyLinkedCode);
    }

    /// <summary>
    /// Checks the body, takes the connection's lock and reads from openfeed (step 1 above). <paramref name="needsBalance"/>:
    /// the Dosh account holds no transactions (a new account always), so a starting balance will be written and the bank's
    /// current balance is required; <paramref name="newAccount"/> chooses the words when it is missing. The caller disposes the
    /// answer, which lets the lock go.
    /// </summary>
    internal async Task<PreparedLink> PrepareAsync(BankLinkInput? input, bool needsBalance, bool newAccount, CancellationToken ct)
    {
        if (input is null) throw ApiProblem.BadInput("bankLink needs connectionId, bankAccountId and startDate.");
        var connectionId = input.ConnectionId ?? throw ApiProblem.BadInput("connectionId is required.");
        if (string.IsNullOrWhiteSpace(input.BankAccountId)) throw ApiProblem.BadInput("bankAccountId is required.");
        var startDate = DateBounds.Check(input.StartDate ?? throw ApiProblem.BadInput("startDate is required."), "startDate");
        // The starting balance is dated the day before the start date, which must be a date the app accepts too.
        if (startDate <= DateBounds.Min)
            throw ApiProblem.BadInput($"startDate must be between {DateBounds.Min.AddDays(1):yyyy-MM-dd} and {DateBounds.Max:yyyy-MM-dd}.");
        // A start in the future would bring no rows yet and date the starting balance ahead of rows the bank already counts.
        if (startDate > time.Today()) throw ApiProblem.BadInput(StartInvalidText, StartInvalidCode);
        // An id that could never have been listed is refused before anything is sent: it never reaches a request path.
        var bankAccountId = input.BankAccountId;
        if (!BankFeedIds.IsBankAccountId(bankAccountId)) throw Unavailable();

        var read = await ReadBankAsync(connectionId, bankAccountId, startDate, readBalance: true, UnavailableText, async () =>
        {
            if (await db.Set<BankLink>().AnyAsync(l => l.BankAccountId == bankAccountId, ct)) throw ApiProblem.Conflict(BankLinkedText, AlreadyLinkedCode);
        }, ct);
        try
        {
            var balance = read.Balance!;
            long? current = balance.Value is { } b && (b.Currency is null || string.Equals(b.Currency, "AUD", StringComparison.Ordinal))
                && FeedAmounts.TryParseCents(b.Current, out var cents) ? cents : null;
            if (needsBalance && current is null) throw ApiProblem.Conflict(newAccount ? NoBalanceText : NoBalanceExistingText, NoBalanceCode);

            var counts = new PullCounts();
            var rows = MapRows(read, startDate, counts);
            return new PreparedLink(read, balance, current, rows, counts, startDate, needsBalance);
        }
        catch
        {
            read.Dispose();
            throw;
        }
    }

    /// <summary>
    /// What Link and Move the start date earlier read from openfeed: <see cref="OpenAsync"/>, then the bank's balance (when
    /// <paramref name="readBalance"/>) and every posted transaction from <paramref name="oldest"/>. It stages nothing.
    /// </summary>
    private async Task<BankRead> ReadBankAsync(Guid connectionId, string bankAccountId, DateOnly oldest, bool readBalance, string unavailableText,
        Func<Task> underLock, CancellationToken ct)
    {
        var bank = await OpenAsync(connectionId, bankAccountId, unavailableText, underLock, ct);
        try
        {
            OpenfeedResult<OpenfeedBalance>? balance = null;
            if (readBalance)
            {
                balance = await client.BalanceAsync(bank.Setup.Signing!, bank.AccessToken, bank.Account.Id, ct);
                await StopIfConnectionRefusedAsync(bank.Connection, balance.Outcome, bank.Now, unavailableText, ct);
            }
            var read = await client.TransactionsAsync(bank.Setup.Signing!, bank.AccessToken, bank.Account.Id, oldest, ct);
            var transactions = await ValueOrRefuseAsync(bank, read, unavailableText, ct);
            return new BankRead(bank, bank.Setup, bank.Connection, bank.Account, balance, transactions, bank.Now);
        }
        catch
        {
            bank.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The loan's figures at its bank (docs/SPEC.md 4.25 "Fill in from bank"), in Move's refusal words. Nothing of it is stored.
    /// </summary>
    internal async Task<LoanAtBank> ReadLoanAsync(Account account, CancellationToken ct)
    {
        var link = await db.Set<BankLink>().AsNoTracking().SingleOrDefaultAsync(l => l.AccountId == account.Id, ct)
            ?? throw ApiProblem.NotFound(BankFeedSyncEndpoint.NoLinkText);
        if (account.Group != AccountGroup.Loan) throw ApiProblem.BadInput(NotLoanText);
        using var bank = await OpenAsync(link.ConnectionId, link.BankAccountId, MoveUnavailableText, async () =>
        {
            // Read again under the lock: an unlink may have finished before it let go.
            if (!await db.Set<BankLink>().AnyAsync(l => l.Id == link.Id, ct)) throw ApiProblem.NotFound(BankFeedSyncEndpoint.NoLinkText);
        }, ct);
        var read = await client.LoanAsync(bank.Setup.Signing!, bank.AccessToken, bank.Account.Id, ct);
        return LoanAtBank.From(await ValueOrRefuseAsync(bank, read, MoveUnavailableText, ct));
    }

    /// <summary>The value of a read about the account, or Link's refusal: the connection stopped, the account not shared, or no answer.</summary>
    private async Task<T> ValueOrRefuseAsync<T>(OpenBank bank, OpenfeedResult<T> read, string unavailableText, CancellationToken ct) where T : class
    {
        await StopIfConnectionRefusedAsync(bank.Connection, read.Outcome, bank.Now, unavailableText, ct);
        return read.Value ?? throw (read.Outcome == OpenfeedOutcome.NotShared ? Unavailable(unavailableText)
            : ApiProblem.BadGateway(BankFeedConnectEndpoints.UnreachableText, BankFeedConnectEndpoints.UnreachableCode));
    }

    /// <summary>
    /// A bank account ready to be read, in this order: takes the connection's lock (held until
    /// the answer is disposed); reads the connection under it, through the budget filter (another budget's is not found);
    /// refuses one that is not working or was made with other keys; runs <paramref name="underLock"/>, the caller's own checks
    /// of what the lock now holds still; renews the access token (<see cref="BankFeedPuller.RenewAsync"/>: a rotated refresh
    /// token is saved there at once, and a refusal sets the connection's state as a pull would); lists the grant's accounts
    /// (the bank account must be listed, and only a listed id is ever put in a request path). It stages nothing.
    /// <paramref name="unavailableText"/> is the caller's words for 409 <c>bank_feed_account_unavailable</c>.
    /// </summary>
    private async Task<OpenBank> OpenAsync(Guid connectionId, string bankAccountId, string unavailableText, Func<Task> underLock, CancellationToken ct)
    {
        if (!locks.TryEnter(connectionId, out var release))
            throw ApiProblem.Conflict(BankFeedConnectEndpoints.BusyText, BankFeedConnectEndpoints.BusyCode);
        BankFeedSetup? setup = null;
        try
        {
            var connection = await db.Set<BankConnection>().SingleOrDefaultAsync(c => c.Id == connectionId, ct) ?? throw Unavailable(unavailableText);
            setup = await BankFeedSetup.ReadAsync(db, keys, ct);
            if (connection.State != BankConnectionState.Working || !setup.Made(connection)) throw Unavailable(unavailableText);
            await underLock();

            var now = Timestamps.ToMicroseconds(time.GetUtcNow());
            var renewal = await puller.RenewAsync(connection, setup, now, ct);
            if (renewal.Lost) throw ApiProblem.Conflict(BankFeedConnectEndpoints.BusyText, BankFeedConnectEndpoints.BusyCode);
            if (renewal.AccessToken is not { } accessToken) throw RefusedOrUnreachable(connection, unavailableText);

            var listed = await client.AccountsAsync(setup.Signing!, accessToken, ct);
            if (listed.Value is not { } accounts)
            {
                await puller.RefusedAsync(connection, listed.Outcome, now, ct);
                throw RefusedOrUnreachable(connection, unavailableText);
            }
            connection.Institutions = InstitutionsOf(accounts);
            var bank = accounts.FirstOrDefault(a => string.Equals(a.Id, bankAccountId, StringComparison.Ordinal)) ?? throw Unavailable(unavailableText);
            return new OpenBank(release, setup, connection, bank, accessToken, now);
        }
        catch
        {
            setup?.Dispose();
            release.Dispose();
            throw;
        }
    }

    /// <summary>The bank's transactions as a pull maps them (<see cref="FeedRows.Map"/> from <paramref name="startDate"/>), the skipped ones counted.</summary>
    private List<FeedRow> MapRows(BankRead read, DateOnly startDate, PullCounts counts)
    {
        var rows = new List<FeedRow>();
        foreach (var t in read.Transactions)
        {
            var (row, skip) = FeedRows.Map(t, read.Bank.Id, startDate, time.LocalTimeZone);
            if (row is null) BankFeedPuller.Count(counts, skip!.Value);
            else rows.Add(row);
        }
        return rows;
    }

    /// <summary>
    /// Steps 2 and 3 in one serialisable transaction (<see cref="InSerialisableAsync"/>): the link is staged and saved, and
    /// the log written only once it is committed.
    /// </summary>
    internal async Task CommitAsync(PreparedLink prepared, Account account, bool accountIsNew, CancellationToken ct)
    {
        await InSerialisableAsync(account, accountIsNew, () => StageAsync(prepared, account, accountIsNew, ct), ct);
        var link = prepared.Link!;
        var counts = prepared.Counts;
        AppEvents.BankFeedLinked(_logger, link.Id, link.ConnectionId, link.AccountId, prepared.WroteStartingBalance);
        AppEvents.BankFeedLinkPulled(_logger, link.Id, counts.Created, counts.Matched, counts.AlreadyIn, counts.PreviouslyDeleted, counts.Pending, counts.BeforeStart,
            counts.NoDate, counts.BadAmount, counts.NotAud, counts.NoId, counts.FromFile);
    }

    /// <summary>
    /// Runs <paramref name="stage"/> and the one save in one serialisable transaction, which first reads an existing
    /// account's kind and state again (a kind change or close that landed while the bank was read refuses as the first check
    /// would have). A serialisation clash with a concurrent write (a kind-change PATCH is serialisable too) is 409
    /// <c>bank_feed_busy</c>, with nothing saved. Link and Move the start date earlier both commit through it.
    /// <para>
    /// It also holds the account's bank file import gate (<see cref="FileImport.FileImportGates"/>) while it stages and saves, so a
    /// file import into the same account never interleaves with it (docs/SPEC.md 4.31). Lock order: the connection's lock (taken
    /// earlier, in <see cref="OpenAsync"/>), then the gate. A file import takes the gate first and only ever tries the connection's
    /// lock, never waiting for it, so the two cannot deadlock.
    /// </para>
    /// </summary>
    private async Task InSerialisableAsync(Account account, bool accountIsNew, Func<Task> stage, CancellationToken ct)
    {
        using var gate = await fileGates.EnterAsync(account.Id, ct);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (!accountIsNew)
            {
                var fresh = await db.Set<Account>().AsNoTracking().Where(a => a.Id == account.Id).Select(a => new { a.Group, a.IsClosed }).SingleOrDefaultAsync(ct)
                    ?? throw ApiProblem.NotFound($"There is no account with id {account.Id}.");
                if (!TakesFeed(fresh.Group)) throw ApiProblem.BadInput(KindText, KindCode);
                if (fresh.IsClosed) throw ApiProblem.BadInput(ClosedText, KindCode);
                // Another kind that takes a feed: the starting balance was judged for the kind it was (a loan is money owed).
                if (fresh.Group != account.Group) throw ApiProblem.Conflict(BankFeedConnectEndpoints.BusyText, BankFeedConnectEndpoints.BusyCode);
            }
            await stage();
            await SaveAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (Exception busy) when (Budgeting.Api.Budget.BudgetService.IsDatabaseBusy(busy))
        {
            // A lock wait that ran out is not another person's change: never retried, never worded as one (docs/SPEC.md 4.33).
            throw ApiProblem.DatabaseBusy();
        }
        catch (Exception e) when (Budget.BudgetService.IsSerialisationClash(e))
        {
            AppEvents.BankFeedSaveLost(_logger, e.GetType().Name);
            throw ApiProblem.Conflict(BankFeedConnectEndpoints.BusyText, BankFeedConnectEndpoints.BusyCode);
        }
    }

    /// <summary>
    /// Move the start date earlier (docs/SPEC.md 4.18): brings in the bank's posted transactions from
    /// <paramref name="requested"/> up to the day before the link's current start date and moves the start date there, keeping
    /// the account's balance by moving its starting balance. Same date: the link as it stands, nothing sent. Refusals, in
    /// order: the date (400), no link (404), a later date (400), history before the start or a reconciled starting balance
    /// (409), a closed account (400, Link's words), all judged before the lock and anything sent, then Link's own lock,
    /// renewal and listing refusals in the move's own words. The history check runs again inside the transaction, but that
    /// is a courtesy against serialisable writers only: a hand write is not serialisable, so a typed row racing the move
    /// lands beside the gap's rows, and the balance is still the sum of the rows. The lock, renewal and serialisable transaction are Link's (<see cref="ReadBankAsync"/>,
    /// <see cref="InSerialisableAsync"/>). No undo step is recorded.
    /// </summary>
    internal async Task<BankLinkMoved> MoveStartAsync(Account account, DateOnly? requested, CancellationToken ct)
    {
        var startDate = requested ?? throw ApiProblem.BadInput("startDate is required.");
        // The starting balance is dated the day before the start date, which must be a date the app accepts too.
        if (startDate <= DateBounds.Min || startDate > DateBounds.Max)
            throw ApiProblem.BadInput($"startDate must be between {DateBounds.Min.AddDays(1):yyyy-MM-dd} and {DateBounds.Max:yyyy-MM-dd}.", StartInvalidCode);
        var link = await db.Set<BankLink>().AsNoTracking().SingleOrDefaultAsync(l => l.AccountId == account.Id, ct)
            ?? throw ApiProblem.NotFound(BankFeedSyncEndpoint.NoLinkText);
        var oldStart = link.StartDate;
        if (startDate == oldStart) return new BankLinkMoved(await ViewAsync(link, ct), 0, MovedUnchanged);
        if (startDate > oldStart) throw ApiProblem.BadInput(StartLaterText, StartLaterCode);
        // Everything the database can judge comes before the lock and the renewal, which rotates the stored token even when the
        // move is then refused. The history check runs again inside the transaction.
        await StartingBalanceBeforeAsync(account.Id, oldStart, track: false, ct);
        if (account.IsClosed) throw ApiProblem.BadInput(ClosedText, KindCode);

        using var read = await ReadBankAsync(link.ConnectionId, link.BankAccountId, startDate, readBalance: false, MoveUnavailableText, async () =>
        {
            // Read again under the lock: what a pull or unlink saved before it let go.
            var held = await db.Set<BankLink>().AsNoTracking().Where(l => l.Id == link.Id).Select(l => (DateOnly?)l.StartDate).SingleOrDefaultAsync(ct)
                ?? throw ApiProblem.NotFound(BankFeedSyncEndpoint.NoLinkText);
            if (held != oldStart) throw ApiProblem.Conflict(BankFeedConnectEndpoints.BusyText, BankFeedConnectEndpoints.BusyCode);
        }, ct);
        var counts = new PullCounts();
        // On or after the current start date is the pull's to bring.
        var rows = MapRows(read, startDate, counts).Where(r => r.Date < oldStart).ToList();

        BankLink? saved = null;
        var outcome = MovedUnchanged;
        await InSerialisableAsync(account, accountIsNew: false, async () =>
        {
            var tracked = await db.Set<BankLink>().SingleOrDefaultAsync(l => l.Id == link.Id, ct) ?? throw ApiProblem.NotFound(BankFeedSyncEndpoint.NoLinkText);
            if (tracked.StartDate != oldStart) throw ApiProblem.Conflict(BankFeedConnectEndpoints.BusyText, BankFeedConnectEndpoints.BusyCode);
            var opening = await StartingBalanceBeforeAsync(account.Id, oldStart, track: true, ct);

            // Matches nothing, as Unmatch does: the starting balance gives back only what the rows added, so a gap row matched to a
            // typed row (one up to BankMatching.DaysAfter after the old start can be its pair) would leave the account off the bank
            // by that row for good. Each comes in as a bank row; a Merge by hand then does the arithmetic right.
            var known = await ingest.LoadFedLookupsAsync(account.Id, rows, ct, matchTyped: false);
            var createdAt = Timestamps.ToMicroseconds(read.Now);
            var order = 1;
            long added = 0;
            foreach (var row in rows)
            {
                switch (await ingest.AddFedAsync(account, row, createdAt.AddMicroseconds(order++), known))
                {
                    case IngestStatus.Created:
                        counts.Created++;
                        added = checked(added + row.AmountCents);
                        break;
                    case IngestStatus.Duplicate: counts.AlreadyIn++; break;
                    case IngestStatus.PreviouslyDeleted: counts.PreviouslyDeleted++; break;
                    case IngestStatus.Matched: counts.Matched++; break;
                }
            }

            // The balance does not change: the starting balance gives back what the rows added.
            var result = checked((opening?.AmountCents ?? 0) - added);
            if (result > Import.ImportPlanner.MaxCents || result < -Import.ImportPlanner.MaxCents) throw Unavailable(MoveTooLargeText);
            var day = startDate.AddDays(-1);
            if (opening is not null && result == 0)
            {
                db.Remove(opening);
                outcome = MovedRemoved;
            }
            else if (opening is not null)
            {
                // Re-dated even when nothing came in (amount kept), so it stays where Link would have put it for this start date.
                opening.Date = day;
                opening.AmountCents = result;
                outcome = MovedMoved;
            }
            else if (result != 0)
            {
                AccountCreation.AddStartingBalance(db, account, day, result, createdAt);
                outcome = MovedWritten;
            }

            tracked.StartDate = startDate;
            // A close landing meanwhile fails this save, and so does a Remove of the connection: the write raises its revision.
            db.Entry(account).Property(a => a.IsClosed).IsModified = true;
            read.Connection.SetState(read.Connection.State, read.Now);
            saved = tracked;
        }, ct);

        AppEvents.BankFeedStartMoved(_logger, link.Id, counts.Created, counts.AlreadyIn, counts.PreviouslyDeleted, outcome);
        return new BankLinkMoved(BankFeedLinkView.For(saved!, read.Connection, read.Setup, time.LocalTimeZone, options), counts.Created, outcome);
    }

    /// <summary>
    /// The account's one starting balance, which must be dated the day before <paramref name="start"/> and not reconciled
    /// (null when there is none). Another starting balance anywhere, or any other row before the start, is 409
    /// <c>bank_feed_start_has_history</c>, so moving never writes a second starting balance; a reconciled one is 409
    /// <c>bank_feed_start_locked</c>. <paramref name="track"/>: loaded to be changed.
    /// </summary>
    private async Task<Transaction?> StartingBalanceBeforeAsync(Guid accountId, DateOnly start, bool track, CancellationToken ct)
    {
        var query = db.Set<Transaction>().Where(t => t.AccountId == accountId && (t.Date < start || t.IsStartingBalance));
        var before = await (track ? query : query.AsNoTracking()).Take(2).ToListAsync(ct);
        if (before.Count == 0) return null;
        if (before.Count > 1 || before[0] is not { IsStartingBalance: true } opening || opening.Date != start.AddDays(-1))
            throw ApiProblem.Conflict(StartHistoryText, StartHistoryCode);
        if (opening.State == TransactionState.Reconciled) throw ApiProblem.Conflict(StartLockedText, StartLockedCode);
        return opening;
    }

    /// <summary>The link view of a stored link, read afresh (the settings for the view only: no private key is unprotected).</summary>
    private async Task<BankFeedLinkView> ViewAsync(BankLink link, CancellationToken ct)
    {
        var connection = await db.Set<BankConnection>().AsNoTracking().SingleAsync(c => c.Id == link.ConnectionId, ct);
        using var setup = await BankFeedSetup.ReadForViewAsync(db, keys, ct);
        return BankFeedLinkView.For(link, connection, setup, time.LocalTimeZone, options);
    }

    /// <summary>Stages the link, its rows and (when the account holds no transactions) its starting balance (step 2 above). Saves nothing.</summary>
    private async Task<BankLink> StageAsync(PreparedLink prepared, Account account, bool accountIsNew, CancellationToken ct)
    {
        // A starting balance only for an account that holds no transactions, judged when the link was prepared and again now:
        // an account that gained a row meanwhile gets none.
        var startingBalance = accountIsNew || (prepared.NeedsBalance && !await db.Set<Transaction>().AnyAsync(t => t.AccountId == account.Id, ct));
        var now = prepared.Now;
        var link = new BankLink
        {
            AccountId = account.Id,
            ConnectionId = prepared.Connection.Id,
            BankAccountId = prepared.Bank.Id,
            BankAccountName = Cut(prepared.Bank.Name, FieldLimits.Name) ?? "",
            MaskedNumber = Cut(prepared.Bank.MaskedNumber, BankLinkConfiguration.MaskedNumberLength),
            Institution = Cut(prepared.Bank.Institution, FieldLimits.Name),
            StartDate = prepared.StartDate,
            State = BankLinkState.Working,
            LinkedAt = now,
            LastPullAt = now,
        };
        BankFeedPuller.KeepBalance(link, prepared.Balance, now);
        db.Add(link);

        // Read once for every row: the import ids already here, the payees the rows name and their last categories.
        // A bank file's rows this link's rows are (docs/SPEC.md 4.31) are taken over, as a pull takes them over.
        var known = await ingest.LoadFedLookupsAsync(account.Id, prepared.Rows, ct, takeOverFiles: true);
        var createdAt = Timestamps.ToMicroseconds(now);
        var order = 1;
        long created = 0;
        DateOnly? newest = null;
        foreach (var row in prepared.Rows)
        {
            if (newest is null || row.Date > newest) newest = row.Date;
            switch (await ingest.AddFedAsync(account, row, createdAt.AddMicroseconds(order++), known))
            {
                case IngestStatus.Created:
                    prepared.Counts.Created++;
                    created = checked(created + row.AmountCents);
                    break;
                case IngestStatus.Duplicate: prepared.Counts.AlreadyIn++; break;
                case IngestStatus.PreviouslyDeleted: prepared.Counts.PreviouslyDeleted++; break;
                case IngestStatus.Matched: prepared.Counts.Matched++; break;
                case IngestStatus.FromFile: prepared.Counts.FromFile++; break;
            }
        }
        // The next pull starts from the newest posted date brought in, never later than today.
        var today = time.Today();
        link.NewestPostedDate = newest > today ? today : newest;

        if (startingBalance)
        {
            var opening = checked(OpeningFrom(account.Group, prepared.CurrentCents!.Value) - created);
            // Bounded like every amount from outside, because the engine's arithmetic is checked.
            if (opening > Import.ImportPlanner.MaxCents || opening < -Import.ImportPlanner.MaxCents) throw Unavailable();
            if (opening != 0) AccountCreation.AddStartingBalance(db, account, prepared.StartDate.AddDays(-1), opening, createdAt);
        }
        prepared.WroteStartingBalance = startingBalance;

        // A close landing meanwhile fails this save (IsClosed is the account's concurrency token), and so does a Remove of the
        // connection: the link write raises its revision, under the lock.
        if (!accountIsNew) db.Entry(account).Property(a => a.IsClosed).IsModified = true;
        prepared.Connection.SetState(prepared.Connection.State, now);
        prepared.Link = link;
        return link;
    }

    /// <summary>
    /// The link's one save (step 3 above), inside <see cref="CommitAsync"/>'s transaction. Within one process the lock keeps a
    /// Remove out; another process's Remove fails this save either on the connection's revision (the link raised it) or, on
    /// Postgres, which sends the whole batch, on the link's foreign key to the connection: both are 409 <c>bank_feed_busy</c>.
    /// Another link of this account or bank account saved first is 409 <c>bank_feed_already_linked</c>; anything else that
    /// changed meanwhile is the usual 409. Nothing is saved in any of them.
    /// </summary>
    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException e)
        {
            AppEvents.BankFeedSaveLost(_logger, e.GetType().Name);
            throw e.Entries.Any(x => x.Entity is BankConnection or BankLink)
                ? ApiProblem.Conflict(BankFeedConnectEndpoints.BusyText, BankFeedConnectEndpoints.BusyCode)
                : ApiProblem.Conflict("This change clashed with another change made at the same time. Nothing was saved; try again.");
        }
        catch (DbUpdateException e) when (IsLinkClash(e))
        {
            AppEvents.BankFeedSaveLost(_logger, e.GetType().Name);
            throw ApiProblem.Conflict(RacedText, AlreadyLinkedCode);
        }
        catch (DbUpdateException e) when (IsConnectionGone(e))
        {
            AppEvents.BankFeedSaveLost(_logger, e.GetType().Name);
            throw ApiProblem.Conflict(BankFeedConnectEndpoints.BusyText, BankFeedConnectEndpoints.BusyCode);
        }
    }

    /// <summary>
    /// True when Postgres refused the link's foreign key to its connection (SQLSTATE 23503, the constraint named): the connection
    /// was removed by another process. sqlite names no constraint, and sends one command at a time, so there the revision clash
    /// comes first and this never matches.
    /// </summary>
    private static bool IsConnectionGone(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            if (e is Npgsql.PostgresException { SqlState: "23503", ConstraintName: ConnectionForeignKey }) return true;
        return false;
    }

    /// <summary>The link's foreign key to its connection, as the migration names it.</summary>
    internal const string ConnectionForeignKey = "FK_BankLinks_BankConnections_ConnectionId";

    /// <summary>The link view of a saved link.</summary>
    internal BankFeedLinkView View(PreparedLink prepared) => BankFeedLinkView.For(prepared.Link!, prepared.Connection, prepared.Setup, time.LocalTimeZone, options);

    /// <summary>The institution names the grant's accounts give, one per line, sorted, as many as fit the column.</summary>
    internal static string InstitutionsOf(IEnumerable<OpenfeedAccount> accounts)
    {
        var names = accounts.Select(a => a.Institution?.Trim()).OfType<string>().Where(n => n.Length > 0 && !n.Contains(LineBreak))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ThenBy(n => n, StringComparer.Ordinal);
        var kept = "";
        foreach (var name in names)
        {
            var next = kept.Length == 0 ? name : kept + LineBreak + name;
            if (next.Length > BankConnection.MaxInstitutionsLength) break;
            kept = next;
        }
        return kept;
    }

    /// <summary>A grant revoked or credits run out on a data call stops the connection, as a pull would, and refuses the link.</summary>
    private async Task StopIfConnectionRefusedAsync(BankConnection connection, OpenfeedOutcome outcome, DateTimeOffset now, string unavailableText,
        CancellationToken ct)
    {
        if (outcome is not (OpenfeedOutcome.GrantRevoked or OpenfeedOutcome.CreditsOut)) return;
        await puller.RefusedAsync(connection, outcome, now, ct);
        throw Unavailable(unavailableText);
    }

    /// <summary>After a refusal the connection's state was set from: not working is unavailable; still working was trouble (no answer).</summary>
    private static ApiProblem RefusedOrUnreachable(BankConnection connection, string unavailableText) => connection.State != BankConnectionState.Working
        ? Unavailable(unavailableText)
        : ApiProblem.BadGateway(BankFeedConnectEndpoints.UnreachableText, BankFeedConnectEndpoints.UnreachableCode);

    private static ApiProblem Unavailable(string text = UnavailableText) => ApiProblem.Conflict(text, UnavailableCode);

    private static string? Cut(string? text, int max)
    {
        var trimmed = text?.Trim();
        return trimmed is null || trimmed.Length <= max ? trimmed : trimmed[..max];
    }

    /// <summary>
    /// True when a unique index on links refused the save (one link per account, per bank account in a connection, per bank
    /// account in a budget). Postgres names the index (SQLSTATE 23505); sqlite names the columns.
    /// </summary>
    private static bool IsLinkClash(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
        {
            if (e is Npgsql.PostgresException { SqlState: "23505" } pg && pg.ConstraintName?.StartsWith("IX_BankLinks_", StringComparison.Ordinal) == true) return true;
            if (e is Microsoft.Data.Sqlite.SqliteException { SqliteExtendedErrorCode: 2067 } sqlite && sqlite.Message.Contains("BankLinks.", StringComparison.Ordinal)) return true;
        }
        return false;
    }
}

/// <summary>
/// What <see cref="BankLinking.PrepareAsync"/> read, holding the connection's lock until disposed. The access token is not
/// used again: everything the link needs from openfeed has been read.
/// </summary>
internal sealed class PreparedLink(BankRead read, OpenfeedResult<OpenfeedBalance> balance, long? currentCents, List<FeedRow> rows, PullCounts counts,
    DateOnly startDate, bool needsBalance) : IDisposable
{
    public BankFeedSetup Setup => read.Setup;
    public BankConnection Connection => read.Connection;
    public OpenfeedAccount Bank => read.Bank;
    public OpenfeedResult<OpenfeedBalance> Balance { get; } = balance;
    public long? CurrentCents { get; } = currentCents;
    public List<FeedRow> Rows { get; } = rows;
    public PullCounts Counts { get; } = counts;
    public DateOnly StartDate { get; } = startDate;
    public DateTimeOffset Now => read.Now;
    public bool NeedsBalance { get; } = needsBalance;
    public BankLink? Link { get; set; }
    public bool WroteStartingBalance { get; set; }

    public void Dispose() => read.Dispose();
}

/// <summary>A bank account ready to be read, holding the connection's lock until disposed. A class, so nothing prints the access token.</summary>
internal sealed class OpenBank(IDisposable release, BankFeedSetup setup, BankConnection connection, OpenfeedAccount account, string accessToken,
    DateTimeOffset now) : IDisposable
{
    public BankFeedSetup Setup { get; } = setup;
    public BankConnection Connection { get; } = connection;
    public OpenfeedAccount Account { get; } = account;
    public string AccessToken { get; } = accessToken;
    public DateTimeOffset Now { get; } = now;

    public void Dispose()
    {
        Setup.Dispose();
        release.Dispose();
    }
}

/// <summary>
/// What <see cref="BankLinking"/> read from openfeed for one bank account, holding the connection's lock until disposed. The
/// access token is not used again: everything needed from openfeed has been read. <see cref="Balance"/> is null when it was not read.
/// </summary>
internal sealed class BankRead(IDisposable open, BankFeedSetup setup, BankConnection connection, OpenfeedAccount bank,
    OpenfeedResult<OpenfeedBalance>? balance, List<OpenfeedTransaction> transactions, DateTimeOffset now) : IDisposable
{
    public BankFeedSetup Setup { get; } = setup;
    public BankConnection Connection { get; } = connection;
    public OpenfeedAccount Bank { get; } = bank;
    public OpenfeedResult<OpenfeedBalance>? Balance { get; } = balance;
    public List<OpenfeedTransaction> Transactions { get; } = transactions;
    public DateTimeOffset Now { get; } = now;

    public void Dispose() => open.Dispose();
}
