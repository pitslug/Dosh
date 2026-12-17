using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Ingest;
using Budgeting.Api.Logging;
using Budgeting.Api.Scheduled;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.BankFeed;

/// <summary>What one link's pull came to, for the log event only: the counts are never stored.</summary>
public sealed class PullCounts
{
    public int Created { get; set; }

    /// <summary>Bank rows matched with a typed row (docs/SPEC.md 4.19): nothing was added for them.</summary>
    public int Matched { get; set; }

    /// <summary>Bank rows that took over a bank file's row (docs/SPEC.md 4.31, "An account with a bank feed"): nothing was added for them.</summary>
    public int FromFile { get; set; }
    public int AlreadyIn { get; set; }
    public int PreviouslyDeleted { get; set; }
    public int Pending { get; set; }
    public int BeforeStart { get; set; }
    public int NoDate { get; set; }
    public int BadAmount { get; set; }
    public int NotAud { get; set; }
    public int NoId { get; set; }
}

/// <summary>One connection's pull: busy when another pull of it held the lock; the counts of each link that saved.</summary>
public sealed record PullSummary(Guid ConnectionId, bool Busy, IReadOnlyDictionary<Guid, PullCounts> Links);

/// <summary>Sync now's answer: busy, or the link's view after the pull (null when the link is gone).</summary>
public sealed record PullNowResult(bool Busy, BankFeedLinkView? View);

/// <summary>
/// Pulls one connection's posted transactions (docs/SPEC.md 4.18 "Pulling" and "When openfeed refuses"). Scoped, and used
/// only with the current budget set (a request, or the schedule's own scope). Pulls of one connection never overlap
/// (<see cref="BankFeedLocks"/>), and every write of the connection carries the <see cref="BankConnection.Revision"/> it
/// read: a clash ends the pull, and the next run reads afresh.
/// <para>
/// A named exception to one save per operation: a rotated refresh token is saved at once, before any data call; then each
/// link is pulled in a scope of its own and saves its rows and its pull record in one save, so one link's failure never
/// undoes another's rows; last, the connection's state and trouble are saved. Rows go in only through
/// <see cref="IngestService.AddFedAsync"/>, and no undo step is recorded. Nothing runs inside an open database transaction.
/// </para>
/// <para>
/// The refresh and the token save ignore the caller's cancellation (the client has its own time limit): once openfeed
/// has answered a refresh it may have replaced the refresh token, and the new one must be kept whatever the caller does.
/// Cancellation is honoured from the moment the token is saved.
/// </para>
/// <para>
/// A connection waiting for consent over an hour is removed; one that needs a reconnect, or whose sharing stopped, is not
/// called until it is reconnected; one made with other keys or another client ID than the current ones is not called and
/// shows as needing a reconnect without a write (<see cref="BankFeedConnections.Shown"/>). A connection whose credits ran
/// out is tried again, so a top-up resumes it; it shows working again only once a data call succeeds. A refusal that
/// leaves the state as it was writes nothing.
/// </para>
/// <para>
/// A link shows as not updating when trouble (no answer, rows ingest refused, or a save that failed) finds it more than
/// <see cref="NotUpdatingAfter"/> past its own last successful pull (or, before one, when it was linked); its words name
/// that time. The connection's trouble time records only that trouble began.
/// </para>
/// </summary>
public sealed class BankFeedPuller(AppDbContext db, CurrentBudget current, IServiceScopeFactory scopes, BankFeedKeys keys, BankFeedTokens tokens,
    OpenfeedClient client, BankFeedLocks locks, TimeProvider time, ILoggerFactory loggers, BankFeedOptions options)
{
    /// <summary>How far back each pull reads before the newest posted date pulled, so a row the bank posts late is not missed.</summary>
    public const int OverlapDays = 14;

    /// <summary>How long a link may go without a successful pull, while trouble lasts, before it shows as not updating.</summary>
    public static readonly TimeSpan NotUpdatingAfter = TimeSpan.FromHours(24);

    private readonly ILogger _logger = loggers.CreateLogger(AppEvents.BankFeedCategory);

    public async Task<PullSummary> PullConnectionAsync(Guid connectionId, CancellationToken ct)
    {
        if (!locks.TryEnter(connectionId, out var release))
        {
            AppEvents.BankFeedPullBusy(_logger, connectionId);
            return new PullSummary(connectionId, true, new Dictionary<Guid, PullCounts>());
        }
        using (release)
        {
            var pulled = new Dictionary<Guid, PullCounts>();
            await PullLockedAsync(connectionId, pulled, ct);
            return new PullSummary(connectionId, false, pulled);
        }
    }

    /// <summary>Sync now: the whole connection of the link, then the link's view.</summary>
    public async Task<PullNowResult> PullLinkNowAsync(Guid linkId, CancellationToken ct)
    {
        var connectionId = await db.Set<BankLink>().AsNoTracking().Where(l => l.Id == linkId).Select(l => (Guid?)l.ConnectionId).SingleOrDefaultAsync(ct);
        if (connectionId is null) return new PullNowResult(false, null);
        if ((await PullConnectionAsync(connectionId.Value, ct)).Busy) return new PullNowResult(true, null);

        // Read afresh: what the pull saved, not what this context tracks.
        var link = await db.Set<BankLink>().AsNoTracking().SingleOrDefaultAsync(l => l.Id == linkId, ct);
        var connection = link is null ? null : await db.Set<BankConnection>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == link.ConnectionId, ct);
        if (link is null || connection is null) return new PullNowResult(false, null);
        using var setup = await BankFeedSetup.ReadAsync(db, keys, ct);
        return new PullNowResult(false, BankFeedLinkView.For(link, connection, setup, time.LocalTimeZone, options));
    }

    private async Task PullLockedAsync(Guid connectionId, Dictionary<Guid, PullCounts> pulled, CancellationToken ct)
    {
        var now = Now();
        var connection = await db.Set<BankConnection>().SingleOrDefaultAsync(c => c.Id == connectionId, ct);
        if (connection is null) return;
        if (connection.State == BankConnectionState.AwaitingConsent)
        {
            if (now - connection.StateSince >= BankFeedConnectEndpoints.ConsentWait)
            {
                db.Remove(connection);
                await SaveConnectionAsync(ct);
            }
            return;
        }
        if (connection.State is BankConnectionState.ReconnectNeeded or BankConnectionState.SharingStopped) return;

        using var setup = await BankFeedSetup.ReadAsync(db, keys, ct);
        if (!setup.Made(connection)) return;

        // 1. Renew the access token; a rotated refresh token is saved at once, before any data call.
        if ((await RenewAsync(connection, setup, now, ct)).AccessToken is not { } accessToken) return;

        // 2. Each link whose Dosh account is open, cash accounts first (a payment comes in on the account that pays before its other
        // side's bank row looks for it, docs/SPEC.md 4.24), then oldest link first (sorted in memory: sqlite cannot order DateTimeOffset).
        var links = (await db.Set<BankLink>().AsNoTracking().Where(l => l.ConnectionId == connectionId).ToListAsync(ct))
            .OrderBy(l => l.LinkedAt).ThenBy(l => l.Id).ToList();
        var accountIds = links.Select(l => l.AccountId).ToList();
        var open = (await db.Set<Account>().AsNoTracking().Where(a => accountIds.Contains(a.Id) && !a.IsClosed).Select(a => new { a.Id, a.Group }).ToListAsync(ct)).ToDictionary(a => a.Id, a => a.Group);
        var due = links.Where(l => open.ContainsKey(l.AccountId)).OrderBy(l => open[l.AccountId] == AccountGroup.Cash ? 0 : 1).ToList();
        var trouble = false;
        var answered = false;
        if (due.Count > 0)
        {
            // Which bank accounts the grant still lists: one no longer listed is not read.
            var listed = await client.AccountsAsync(setup.Signing!, accessToken, ct);
            if (listed.Value is not { } accounts)
            {
                await RefusedAsync(connection, listed.Outcome, now, ct);
                return;
            }
            answered = true;
            var shared = accounts.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var link in due)
            {
                OpenfeedOutcome outcome;
                try
                {
                    outcome = await PullLinkAsync(link.Id, shared.Contains(link.BankAccountId), setup.Signing!, accessToken, now, pulled, ct);
                }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    // Anything a link's pull did not expect (a database read that failed, a fault anywhere) is that link's
                    // trouble: it is recorded as any other, and the links after it are still pulled.
                    AppEvents.BankFeedLinkPullFailed(_logger, link.Id, e.GetType().Name);
                    outcome = await FailedQuietlyAsync(link.Id, now, ct);
                }
                if (outcome is OpenfeedOutcome.GrantRevoked or OpenfeedOutcome.CreditsOut)
                {
                    // Every call for the connection stops at once; rows already saved stay.
                    await RefusedAsync(connection, outcome, now, ct);
                    return;
                }
                trouble |= outcome != OpenfeedOutcome.Ok;
            }
        }

        if (trouble)
        {
            await TroubleAsync(connection, now, markLinks: false, ct);
        }
        else if (answered && (connection.TroubleSince is not null || connection.State != BankConnectionState.Working))
        {
            // A pull whose data calls succeeded clears the trouble time and puts a working state back. A refresh alone
            // proves nothing about credits, so with no data call the state stays as it is.
            connection.TroubleSince = null;
            connection.SetState(BankConnectionState.Working, now);
            if (await SaveConnectionAsync(ct)) AppEvents.BankFeedConnectionState(_logger, connection.Id, Word(nameof(BankConnectionState.Working)), false);
        }
    }

    /// <summary>
    /// Renews the access token of <paramref name="connection"/> (tracked in this puller's context, made with the current
    /// keys and client ID) with its refresh token: the pull's step 1, and the one renewal linking and the bank accounts list
    /// use too (docs/SPEC.md 4.18). The caller holds the connection's <see cref="BankFeedLocks"/> lock and has staged nothing
    /// in the context, because a rotated refresh token is saved at once, with the <see cref="BankConnection.Revision"/> read.
    /// Neither the refresh nor that save takes the caller's cancellation (openfeed may already have replaced the old token);
    /// a cancel is honoured only after the save. A refused renewal moves the connection to its refused state (a stored token
    /// that cannot be read, or a refusal of the refresh, needs a reconnect) and answers no access token; so does a token save
    /// that lost to another writer (<see cref="Renewal.Lost"/>).
    /// </summary>
    internal async Task<Renewal> RenewAsync(BankConnection connection, BankFeedSetup setup, DateTimeOffset now, CancellationToken ct)
    {
        if (tokens.Unprotect(connection.RefreshTokenProtected) is not { } stored)
        {
            await SetStateAsync(connection, BankConnectionState.ReconnectNeeded, now, ct);
            return new Renewal(null, false);
        }
        ct.ThrowIfCancellationRequested();
        var refreshed = await client.RefreshAsync(setup.Signing!, setup.ClientId, stored, CancellationToken.None);
        if (refreshed.Value is not { } token)
        {
            await RefusedAsync(connection, refreshed.Outcome == OpenfeedOutcome.Unauthorised ? null : refreshed.Outcome, now, ct);
            return new Renewal(null, false);
        }
        if (token.RefreshToken is { } rotated && !string.Equals(rotated, stored, StringComparison.Ordinal))
        {
            connection.RefreshTokenProtected = tokens.Protect(rotated);
            connection.SetState(connection.State, now);
            if (!await SaveRotatedAsync(connection)) return new Renewal(null, true);
        }
        ct.ThrowIfCancellationRequested();
        return new Renewal(token.AccessToken, false);
    }

    /// <summary>A renewal's access token (in memory only), or none; <see cref="Lost"/> when the rotated token's save lost to another writer.</summary>
    internal sealed record Renewal(string? AccessToken, bool Lost)
    {
        private bool PrintMembers(System.Text.StringBuilder builder)
        {
            builder.Append("AccessToken = ").Append(AccessToken is null ? "null" : "(redacted)").Append(", Lost = ").Append(Lost);
            return true;
        }
    }

    /// <summary>
    /// One link, in a scope of its own: the balance (non-fatal), every page of transactions from the window's start, and
    /// one save of its rows and pull record. Answers <see cref="OpenfeedOutcome.Ok"/> when the link is done (pulled, gone,
    /// closed or no longer shared), the refusal that stops the connection, or <see cref="OpenfeedOutcome.Transient"/> for
    /// trouble (no answer, rows ingest refused, or a save that failed).
    /// </summary>
    private async Task<OpenfeedOutcome> PullLinkAsync(Guid linkId, bool listed, BankFeedSigning signing, string accessToken, DateTimeOffset now,
        Dictionary<Guid, PullCounts> pulled, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(current.Required);
        var linkDb = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var link = await linkDb.Set<BankLink>().SingleOrDefaultAsync(l => l.Id == linkId, ct);
        if (link is null) return OpenfeedOutcome.Ok;
        var account = await linkDb.Set<Account>().SingleOrDefaultAsync(a => a.Id == link.AccountId, ct);
        if (account is null || account.IsClosed) return OpenfeedOutcome.Ok;
        if (!listed)
        {
            SetLinkState(link, BankLinkState.NoLongerShared);
            return await SaveLinkAsync(linkDb, link, ct) ? OpenfeedOutcome.Ok : await FailedAsync(linkId, now, ct);
        }

        var today = time.Today();
        var balance = await client.BalanceAsync(signing, accessToken, link.BankAccountId, ct);
        if (balance.Outcome is OpenfeedOutcome.GrantRevoked or OpenfeedOutcome.CreditsOut) return balance.Outcome;
        var read = await client.TransactionsAsync(signing, accessToken, link.BankAccountId, WindowStart(link, today), ct);
        if (read.Outcome is OpenfeedOutcome.GrantRevoked or OpenfeedOutcome.CreditsOut) return read.Outcome;
        KeepBalance(link, balance, now);

        if (read.Value is not { } transactions)
        {
            if (read.Outcome == OpenfeedOutcome.NotShared)
            {
                SetLinkState(link, BankLinkState.NoLongerShared);
                return await SaveLinkAsync(linkDb, link, ct) ? OpenfeedOutcome.Ok : await FailedAsync(linkId, now, ct);
            }
            if (OverdueAt(link, now)) SetLinkState(link, BankLinkState.NotUpdating);
            if (!await SaveLinkAsync(linkDb, link, ct)) await FailedAsync(linkId, now, ct);
            return OpenfeedOutcome.Transient;
        }

        var counts = new PullCounts();
        var ingest = scope.ServiceProvider.GetRequiredService<IngestService>();
        var rows = new List<FeedRow>();
        foreach (var t in transactions)
        {
            var (row, skip) = FeedRows.Map(t, link.BankAccountId, link.StartDate, time.LocalTimeZone);
            if (row is null) Count(counts, skip!.Value);
            else rows.Add(row);
        }
        // Read once for every row: the import ids already here, the payees the rows name and their last categories.
        var known = await ingest.LoadFedLookupsAsync(account.Id, rows, ct, payments: true, takeOverFiles: true);
        var createdAt = Timestamps.ToMicroseconds(now);
        var order = 0;
        var newest = link.NewestPostedDate;
        try
        {
            foreach (var row in rows)
            {
                if (newest is null || row.Date > newest) newest = row.Date;
                switch (await ingest.AddFedAsync(account, row, createdAt.AddMicroseconds(order++), known))
                {
                    case IngestStatus.Created: counts.Created++; break;
                    case IngestStatus.Duplicate: counts.AlreadyIn++; break;
                    case IngestStatus.PreviouslyDeleted: counts.PreviouslyDeleted++; break;
                    case IngestStatus.Matched: counts.Matched++; break;
                    case IngestStatus.FromFile: counts.FromFile++; break;
                }
            }
        }
        catch (ApiProblem e)
        {
            // A row ingest refuses abandons this link's unit of work; the other links go on.
            AppEvents.BankFeedLinkSaveFailed(_logger, link.Id, e.GetType().Name);
            return await FailedAsync(linkId, now, ct);
        }

        // 5. The link's new rows and its pull record, in one save. A posted date past today (outside data) never moves
        // the window into the future.
        link.NewestPostedDate = newest > today ? today : newest;
        link.LastPullAt = now;
        SetLinkState(link, BankLinkState.Working);
        if (!await SaveLinkAsync(linkDb, link, ct)) return await FailedAsync(linkId, now, ct);
        pulled[link.Id] = counts;
        AppEvents.BankFeedLinkPulled(_logger, link.Id, counts.Created, counts.Matched, counts.AlreadyIn, counts.PreviouslyDeleted, counts.Pending, counts.BeforeStart,
            counts.NoDate, counts.BadAmount, counts.NotAud, counts.NoId, counts.FromFile);
        return OpenfeedOutcome.Ok;
    }

    /// <summary>
    /// After rows ingest refused or a save that failed, the link's unit of work is abandoned: in a fresh scope, a link past
    /// <see cref="NotUpdatingAfter"/> without a successful pull is marked not updating, so the trouble shows. Trouble either way.
    /// </summary>
    private async Task<OpenfeedOutcome> FailedAsync(Guid linkId, DateTimeOffset now, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(current.Required);
        var fresh = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var link = await fresh.Set<BankLink>().SingleOrDefaultAsync(l => l.Id == linkId, ct);
        if (link is not null && link.State == BankLinkState.Working && OverdueAt(link, now))
        {
            SetLinkState(link, BankLinkState.NotUpdating);
            await SaveLinkAsync(fresh, link, ct);
        }
        return OpenfeedOutcome.Transient;
    }

    /// <summary><see cref="FailedAsync"/> after an unexpected failure: one of its own (the database still failing) is logged and is trouble too.</summary>
    private async Task<OpenfeedOutcome> FailedQuietlyAsync(Guid linkId, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            return await FailedAsync(linkId, now, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            AppEvents.BankFeedLinkPullFailed(_logger, linkId, e.GetType().Name);
            return OpenfeedOutcome.Transient;
        }
    }

    /// <summary>True when the link has gone <see cref="NotUpdatingAfter"/> without a successful pull (before one, since it was linked).</summary>
    private static bool OverdueAt(BankLink link, DateTimeOffset now) => now - (link.LastPullAt ?? link.LinkedAt) >= NotUpdatingAfter;

    /// <summary>
    /// The later of the start date and <see cref="OverlapDays"/> before the newest posted date pulled, that date taken as no
    /// later than <paramref name="today"/>, so a stored date in the future heals.
    /// </summary>
    internal static DateOnly WindowStart(BankLink link, DateOnly today)
    {
        if (link.NewestPostedDate is not { } newest) return link.StartDate;
        var from = (newest > today ? today : newest).AddDays(-OverlapDays);
        return from > link.StartDate ? from : link.StartDate;
    }

    /// <summary>
    /// The bank's figures as read, each kept only when it reads as an amount does (else null), with when they were read. The
    /// bank giving no live balance (<see cref="OpenfeedOutcome.BalanceUnavailable"/>), or one not in Australian dollars,
    /// keeps no figure and is marked unavailable. Any other failure (no answer, 5xx) keeps the last good figures and their time.
    /// </summary>
    internal static void KeepBalance(BankLink link, OpenfeedResult<OpenfeedBalance> balance, DateTimeOffset now)
    {
        if (balance.Value is { } b && (b.Currency is null || string.Equals(b.Currency, "AUD", StringComparison.Ordinal)))
        {
            link.BalanceReadAt = now;
            link.BankCurrentCents = Cents(b.Current);
            link.BankAvailableCents = Cents(b.Available);
            link.BankLimitCents = Cents(b.Limit);
            link.BalanceUnavailable = false;
        }
        else if (balance.Value is not null || balance.Outcome == OpenfeedOutcome.BalanceUnavailable)
        {
            link.BalanceReadAt = now;
            link.BankCurrentCents = null;
            link.BankAvailableCents = null;
            link.BankLimitCents = null;
            link.BalanceUnavailable = true;
        }
    }

    private static long? Cents(string? text) => FeedAmounts.TryParseCents(text, out var cents) ? cents : null;

    internal static void Count(PullCounts counts, FeedSkip skip)
    {
        switch (skip)
        {
            case FeedSkip.Pending: counts.Pending++; break;
            case FeedSkip.BeforeStart: counts.BeforeStart++; break;
            case FeedSkip.NoDate: counts.NoDate++; break;
            case FeedSkip.BadAmount: counts.BadAmount++; break;
            case FeedSkip.NotAud: counts.NotAud++; break;
            case FeedSkip.NoId: counts.NoId++; break;
        }
    }

    private void SetLinkState(BankLink link, BankLinkState state)
    {
        if (link.State == state) return;
        link.State = state;
        AppEvents.BankFeedLinkState(_logger, link.Id, Word(state.ToString()));
    }

    /// <summary>A link's save; a failure (the link removed meanwhile, a row refused by the database) is logged by type name and lets the other links go on.</summary>
    private async Task<bool> SaveLinkAsync(AppDbContext linkDb, BankLink link, CancellationToken ct)
    {
        try
        {
            await linkDb.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException e)
        {
            AppEvents.BankFeedLinkSaveFailed(_logger, link.Id, e.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// A refusal that ends the pull: 401 on the refresh (<paramref name="outcome"/> null) needs a reconnect; a revoked grant
    /// stops sharing; credits out; anything else is trouble.
    /// </summary>
    internal Task RefusedAsync(BankConnection connection, OpenfeedOutcome? outcome, DateTimeOffset now, CancellationToken ct) => outcome switch
    {
        null => SetStateAsync(connection, BankConnectionState.ReconnectNeeded, now, ct),
        OpenfeedOutcome.GrantRevoked => SetStateAsync(connection, BankConnectionState.SharingStopped, now, ct),
        OpenfeedOutcome.CreditsOut => SetStateAsync(connection, BankConnectionState.CreditsOut, now, ct),
        _ => TroubleAsync(connection, now, markLinks: true, ct),
    };

    /// <summary>
    /// Sets the trouble time if it is not set. When the trouble stopped the whole connection (<paramref name="markLinks"/>),
    /// each working link past <see cref="NotUpdatingAfter"/> without a successful pull shows as not updating, in the same
    /// save; a link whose own read failed judged itself. Nothing changed: nothing written.
    /// </summary>
    private async Task TroubleAsync(BankConnection connection, DateTimeOffset now, bool markLinks, CancellationToken ct)
    {
        var changed = connection.TroubleSince is null;
        connection.TroubleSince ??= now;
        if (markLinks)
        {
            var working = (await db.Set<BankLink>().Where(l => l.ConnectionId == connection.Id && l.State == BankLinkState.Working).ToListAsync(ct))
                .Where(l => OverdueAt(l, now)).ToList();
            foreach (var link in working) SetLinkState(link, BankLinkState.NotUpdating);
            changed |= working.Count > 0;
        }
        if (!changed) return;
        connection.SetState(connection.State, now);
        if (await SaveConnectionAsync(ct)) AppEvents.BankFeedConnectionState(_logger, connection.Id, Word(connection.State.ToString()), true);
    }

    /// <summary>Moves the connection to a refused state; already in it, nothing is written or logged.</summary>
    private async Task SetStateAsync(BankConnection connection, BankConnectionState state, DateTimeOffset now, CancellationToken ct)
    {
        if (connection.State == state) return;
        connection.SetState(state, now);
        if (await SaveConnectionAsync(ct)) AppEvents.BankFeedConnectionState(_logger, connection.Id, Word(state.ToString()), connection.TroubleSince is not null);
    }

    /// <summary>How many times a rotated refresh token's save is tried again after a failure that is not a clash.</summary>
    internal const int RotatedSaveRetries = 3;

    /// <summary>
    /// Saves a rotated refresh token, with no cancellation: openfeed has already replaced the old one, so losing this save
    /// loses the connection. A clash (another writer saved the connection first) answers false, as any save here does. Any
    /// other failure (the database briefly unreachable) is tried again up to <see cref="RotatedSaveRetries"/> times, each in
    /// a fresh scope holding the row at the <see cref="BankConnection.Revision"/> this puller read; a row that already
    /// holds exactly what is being saved (the failed save committed after all) is taken as saved. If every try fails, a
    /// fixed event names the connection and the exception's type, and the failure is thrown.
    /// </summary>
    private async Task<bool> SaveRotatedAsync(BankConnection connection)
    {
        var entry = db.Entry(connection);
        var read = (int)entry.Property(c => c.Revision).OriginalValue!;
        Exception failure;
        try
        {
            await db.SaveChangesAsync(CancellationToken.None);
            return true;
        }
        catch (DbUpdateConcurrencyException e)
        {
            AppEvents.BankFeedSaveLost(_logger, e.GetType().Name);
            return false;
        }
        catch (Exception e)
        {
            failure = e;
        }

        // The one deliberate exception to "busy is never retried" (docs/SPEC.md 4.33): losing a rotated token is worse.
        for (var attempt = 1; attempt <= RotatedSaveRetries; attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), CancellationToken.None);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(current.Required);
                var fresh = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var row = await fresh.Set<BankConnection>().SingleOrDefaultAsync(c => c.Id == connection.Id, CancellationToken.None);
                if (row is null)
                {
                    AppEvents.BankFeedSaveLost(_logger, nameof(DbUpdateConcurrencyException));
                    return false;
                }
                var ours = row.Revision == connection.Revision && row.RefreshTokenProtected == connection.RefreshTokenProtected;
                if (!ours)
                {
                    if (row.Revision != read)
                    {
                        AppEvents.BankFeedSaveLost(_logger, nameof(DbUpdateConcurrencyException));
                        return false;
                    }
                    fresh.Entry(row).Property(c => c.Revision).OriginalValue = read;
                    row.RefreshTokenProtected = connection.RefreshTokenProtected;
                    row.State = connection.State;
                    row.StateSince = connection.StateSince;
                    row.Revision = connection.Revision;
                    await fresh.SaveChangesAsync(CancellationToken.None);
                }
                // This puller's context now agrees with the stored row, so its later saves hold the new revision.
                entry.OriginalValues.SetValues(entry.CurrentValues);
                entry.State = EntityState.Unchanged;
                return true;
            }
            catch (DbUpdateConcurrencyException e)
            {
                AppEvents.BankFeedSaveLost(_logger, e.GetType().Name);
                return false;
            }
            catch (Exception e)
            {
                failure = e;
            }
        }
        AppEvents.BankFeedTokenNotSaved(_logger, connection.Id, failure.GetType().Name);
        throw failure;
    }

    /// <summary>A save of the connection with the revision read; a clash (another pull, a Remove) ends the pull and is logged by type name.</summary>
    private async Task<bool> SaveConnectionAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException e)
        {
            AppEvents.BankFeedSaveLost(_logger, e.GetType().Name);
            return false;
        }
    }

    private static string Word(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);

    /// <summary>Now, to the microsecond, as Postgres keeps it.</summary>
    private DateTimeOffset Now() => Timestamps.ToMicroseconds(time.GetUtcNow());
}
