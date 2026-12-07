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
/// row: the bank's current balance less the rows created, dated the day before the start date. It raises the connection's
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
    IngestService ingest, TimeProvider time, ILoggerFactory loggers, BankFeedOptions options)
{
    public const string KindCode = "bank_feed_account_kind";
    public const string KindText = "Only cash accounts and cards can take a bank feed for now.";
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

    public const string UnavailableCode = "bank_feed_account_unavailable";
    public const string UnavailableText = "That bank account cannot be linked now. Choose it again from the list, or connect the bank again.";

    public const string ForbiddenText = "Only an admin can manage bank feeds.";
    public const string OpeningText = "A new account with a bank feed takes its starting balance from the bank: leave openingCents out.";

    private const char LineBreak = (char)10;
    private readonly ILogger _logger = loggers.CreateLogger(AppEvents.BankFeedCategory);

    /// <summary>The kinds of account that may take a bank feed in this step: cash accounts and cards.</summary>
    public static bool TakesFeed(AccountGroup group) => group is AccountGroup.Cash or AccountGroup.Credit;

    /// <summary>An existing account may be linked: a cash account or a card, open, and not linked already.</summary>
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

        if (!locks.TryEnter(connectionId, out var release))
            throw ApiProblem.Conflict(BankFeedConnectEndpoints.BusyText, BankFeedConnectEndpoints.BusyCode);
        BankFeedSetup? setup = null;
        try
        {
            // Read under the lock, through the budget filter: another budget's connection is not found.
            var connection = await db.Set<BankConnection>().SingleOrDefaultAsync(c => c.Id == connectionId, ct) ?? throw Unavailable();
            setup = await BankFeedSetup.ReadAsync(db, keys, ct);
            if (connection.State != BankConnectionState.Working || !setup.Made(connection)) throw Unavailable();
            if (await db.Set<BankLink>().AnyAsync(l => l.BankAccountId == bankAccountId, ct)) throw ApiProblem.Conflict(BankLinkedText, AlreadyLinkedCode);

            var now = Timestamps.ToMicroseconds(time.GetUtcNow());
            var renewal = await puller.RenewAsync(connection, setup, now, ct);
            if (renewal.Lost) throw ApiProblem.Conflict(BankFeedConnectEndpoints.BusyText, BankFeedConnectEndpoints.BusyCode);
            if (renewal.AccessToken is not { } accessToken) throw RefusedOrUnreachable(connection);

            var listed = await client.AccountsAsync(setup.Signing!, accessToken, ct);
            if (listed.Value is not { } accounts)
            {
                await puller.RefusedAsync(connection, listed.Outcome, now, ct);
                throw RefusedOrUnreachable(connection);
            }
            connection.Institutions = InstitutionsOf(accounts);
            var bank = accounts.FirstOrDefault(a => string.Equals(a.Id, bankAccountId, StringComparison.Ordinal)) ?? throw Unavailable();

            var balance = await client.BalanceAsync(setup.Signing!, accessToken, bank.Id, ct);
            await StopIfConnectionRefusedAsync(connection, balance.Outcome, now, ct);
            var read = await client.TransactionsAsync(setup.Signing!, accessToken, bank.Id, startDate, ct);
            await StopIfConnectionRefusedAsync(connection, read.Outcome, now, ct);
            if (read.Value is not { } transactions)
                throw read.Outcome == OpenfeedOutcome.NotShared ? Unavailable()
                    : ApiProblem.BadGateway(BankFeedConnectEndpoints.UnreachableText, BankFeedConnectEndpoints.UnreachableCode);

            long? current = balance.Value is { } b && (b.Currency is null || string.Equals(b.Currency, "AUD", StringComparison.Ordinal))
                && FeedAmounts.TryParseCents(b.Current, out var cents) ? cents : null;
            if (needsBalance && current is null) throw ApiProblem.Conflict(newAccount ? NoBalanceText : NoBalanceExistingText, NoBalanceCode);

            var counts = new PullCounts();
            var rows = new List<FeedRow>();
            foreach (var t in transactions)
            {
                var (row, skip) = FeedRows.Map(t, bank.Id, startDate, time.LocalTimeZone);
                if (row is null) BankFeedPuller.Count(counts, skip!.Value);
                else rows.Add(row);
            }
            return new PreparedLink(release, setup, connection, bank, balance, current, rows, counts, startDate, now, needsBalance);
        }
        catch
        {
            setup?.Dispose();
            release.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Steps 2 and 3 in one serialisable transaction: an existing account's kind and state are read again inside it first
    /// (a kind change or close that landed while the bank was read refuses the link as the first check would have), then the
    /// link is staged and saved, and the log written only once it is committed. A serialisation clash with a concurrent write
    /// (a kind-change PATCH is serialisable too) is 409 <c>bank_feed_busy</c>, with nothing saved.
    /// </summary>
    internal async Task CommitAsync(PreparedLink prepared, Account account, bool accountIsNew, CancellationToken ct)
    {
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (!accountIsNew)
            {
                var fresh = await db.Set<Account>().AsNoTracking().Where(a => a.Id == account.Id).Select(a => new { a.Group, a.IsClosed }).SingleOrDefaultAsync(ct)
                    ?? throw ApiProblem.NotFound($"There is no account with id {account.Id}.");
                if (!TakesFeed(fresh.Group)) throw ApiProblem.BadInput(KindText, KindCode);
                if (fresh.IsClosed) throw ApiProblem.BadInput(ClosedText, KindCode);
            }
            await StageAsync(prepared, account, accountIsNew, ct);
            await SaveAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (Exception e) when (Budget.BudgetService.IsSerialisationClash(e))
        {
            AppEvents.BankFeedSaveLost(_logger, e.GetType().Name);
            throw ApiProblem.Conflict(BankFeedConnectEndpoints.BusyText, BankFeedConnectEndpoints.BusyCode);
        }
        var link = prepared.Link!;
        var counts = prepared.Counts;
        AppEvents.BankFeedLinked(_logger, link.Id, link.ConnectionId, link.AccountId, prepared.WroteStartingBalance);
        AppEvents.BankFeedLinkPulled(_logger, link.Id, counts.Created, counts.AlreadyIn, counts.PreviouslyDeleted, counts.Pending, counts.BeforeStart,
            counts.NoDate, counts.BadAmount, counts.NotAud, counts.NoId);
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
        var known = await ingest.LoadFedLookupsAsync(account.Id, prepared.Rows.Select(r => r.PayeeName), ct);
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
            }
        }
        // The next pull starts from the newest posted date brought in, never later than today.
        var today = time.Today();
        link.NewestPostedDate = newest > today ? today : newest;

        if (startingBalance)
        {
            var opening = checked(prepared.CurrentCents!.Value - created);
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
    private async Task StopIfConnectionRefusedAsync(BankConnection connection, OpenfeedOutcome outcome, DateTimeOffset now, CancellationToken ct)
    {
        if (outcome is not (OpenfeedOutcome.GrantRevoked or OpenfeedOutcome.CreditsOut)) return;
        await puller.RefusedAsync(connection, outcome, now, ct);
        throw Unavailable();
    }

    /// <summary>After a refusal the connection's state was set from: not working is unavailable; still working was trouble (no answer).</summary>
    private static ApiProblem RefusedOrUnreachable(BankConnection connection) => connection.State != BankConnectionState.Working
        ? Unavailable()
        : ApiProblem.BadGateway(BankFeedConnectEndpoints.UnreachableText, BankFeedConnectEndpoints.UnreachableCode);

    private static ApiProblem Unavailable() => ApiProblem.Conflict(UnavailableText, UnavailableCode);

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
/// kept: everything the link needs from openfeed has been read.
/// </summary>
internal sealed class PreparedLink(IDisposable release, BankFeedSetup setup, BankConnection connection, OpenfeedAccount bank,
    OpenfeedResult<OpenfeedBalance> balance, long? currentCents, List<FeedRow> rows, PullCounts counts, DateOnly startDate, DateTimeOffset now,
    bool needsBalance) : IDisposable
{
    public BankFeedSetup Setup { get; } = setup;
    public BankConnection Connection { get; } = connection;
    public OpenfeedAccount Bank { get; } = bank;
    public OpenfeedResult<OpenfeedBalance> Balance { get; } = balance;
    public long? CurrentCents { get; } = currentCents;
    public List<FeedRow> Rows { get; } = rows;
    public PullCounts Counts { get; } = counts;
    public DateOnly StartDate { get; } = startDate;
    public DateTimeOffset Now { get; } = now;
    public bool NeedsBalance { get; } = needsBalance;
    public BankLink? Link { get; set; }
    public bool WroteStartingBalance { get; set; }

    public void Dispose()
    {
        Setup.Dispose();
        release.Dispose();
    }
}
