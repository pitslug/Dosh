using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Ingest;
using Budgeting.Api.Logging;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.BankFeed;

/// <summary>What one link's pull came to, for the log event only: the counts are never stored.</summary>
public sealed class PullCounts
{
    public int Created { get; set; }
    public int AlreadyIn { get; set; }
    public int PreviouslyDeleted { get; set; }
    public int Pending { get; set; }
    public int BeforeStart { get; set; }
    public int NoDate { get; set; }
    public int BadAmount { get; set; }
    public int NotAud { get; set; }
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
/// A connection waiting for consent over an hour is removed; one that needs a reconnect, or whose sharing stopped, is not
/// called until it is reconnected; one made with other keys or another client ID than the current ones is not called and
/// shows as needing a reconnect without a write (<see cref="BankFeedConnections.Shown"/>). A connection whose credits ran
/// out is tried again, so a top-up resumes it.
/// </para>
/// </summary>
public sealed class BankFeedPuller(AppDbContext db, CurrentBudget current, IServiceScopeFactory scopes, BankFeedKeys keys, BankFeedTokens tokens,
    OpenfeedClient client, BankFeedLocks locks, TimeProvider time, ILoggerFactory loggers)
{
    /// <summary>How far back each pull reads before the newest posted date pulled, so a row the bank posts late is not missed.</summary>
    public const int OverlapDays = 14;

    /// <summary>How long trouble lasts before the links show as not updating.</summary>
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
        return new PullNowResult(false, BankFeedLinkView.For(link, connection, setup, time.LocalTimeZone));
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
        if (tokens.Unprotect(connection.RefreshTokenProtected) is not { } stored)
        {
            await SetStateAsync(connection, BankConnectionState.ReconnectNeeded, now, ct);
            return;
        }

        // 1. Renew the access token; a rotated refresh token is saved at once, before any data call.
        var refreshed = await client.RefreshAsync(setup.Signing!, setup.ClientId, stored, ct);
        if (refreshed.Value is not { } token)
        {
            await RefusedAsync(connection, refreshed.Outcome == OpenfeedOutcome.Unauthorised ? null : refreshed.Outcome, now, ct);
            return;
        }
        if (token.RefreshToken is { } rotated && !string.Equals(rotated, stored, StringComparison.Ordinal))
        {
            connection.RefreshTokenProtected = tokens.Protect(rotated);
            connection.SetState(connection.State, now);
            if (!await SaveConnectionAsync(ct)) return;
        }

        // 2. Each link whose Dosh account is open, oldest link first (sorted in memory: sqlite cannot order DateTimeOffset).
        var links = (await db.Set<BankLink>().AsNoTracking().Where(l => l.ConnectionId == connectionId).ToListAsync(ct))
            .OrderBy(l => l.LinkedAt).ThenBy(l => l.Id).ToList();
        var accountIds = links.Select(l => l.AccountId).ToList();
        var open = (await db.Set<Account>().AsNoTracking().Where(a => accountIds.Contains(a.Id) && !a.IsClosed).Select(a => a.Id).ToListAsync(ct)).ToHashSet();
        var due = links.Where(l => open.Contains(l.AccountId)).ToList();
        var trouble = false;
        if (due.Count > 0)
        {
            // Which bank accounts the grant still lists: one no longer listed is not read.
            var listed = await client.AccountsAsync(setup.Signing!, token.AccessToken, ct);
            if (listed.Value is not { } accounts)
            {
                await RefusedAsync(connection, listed.Outcome, now, ct);
                return;
            }
            var shared = accounts.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var link in due)
            {
                var outcome = await PullLinkAsync(link.Id, shared.Contains(link.BankAccountId), setup.Signing!, token.AccessToken, connection.TroubleSince, now,
                    pulled, ct);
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
        else if (connection.TroubleSince is not null || connection.State != BankConnectionState.Working)
        {
            // Any successful pull clears the trouble time and puts a working state back.
            connection.TroubleSince = null;
            await SetStateAsync(connection, BankConnectionState.Working, now, ct);
        }
    }

    /// <summary>
    /// One link, in a scope of its own: the balance (non-fatal), every page of transactions from the window's start, and
    /// one save of its rows and pull record. Answers <see cref="OpenfeedOutcome.Ok"/> when the link is done (pulled, gone,
    /// closed or no longer shared), the refusal that stops the connection, or <see cref="OpenfeedOutcome.Transient"/> for
    /// trouble (no answer, or rows that could not be saved).
    /// </summary>
    private async Task<OpenfeedOutcome> PullLinkAsync(Guid linkId, bool listed, BankFeedSigning signing, string accessToken, DateTimeOffset? troubleSince,
        DateTimeOffset now, Dictionary<Guid, PullCounts> pulled, CancellationToken ct)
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
            return await SaveLinkAsync(linkDb, link, ct) ? OpenfeedOutcome.Ok : OpenfeedOutcome.Transient;
        }

        var balance = await client.BalanceAsync(signing, accessToken, link.BankAccountId, ct);
        if (balance.Outcome is OpenfeedOutcome.GrantRevoked or OpenfeedOutcome.CreditsOut) return balance.Outcome;
        var read = await client.TransactionsAsync(signing, accessToken, link.BankAccountId, WindowStart(link), ct);
        if (read.Outcome is OpenfeedOutcome.GrantRevoked or OpenfeedOutcome.CreditsOut) return read.Outcome;
        KeepBalance(link, balance, now);

        if (read.Value is not { } transactions)
        {
            if (read.Outcome == OpenfeedOutcome.NotShared)
            {
                SetLinkState(link, BankLinkState.NoLongerShared);
                return await SaveLinkAsync(linkDb, link, ct) ? OpenfeedOutcome.Ok : OpenfeedOutcome.Transient;
            }
            if (now - (troubleSince ?? now) >= NotUpdatingAfter) SetLinkState(link, BankLinkState.NotUpdating);
            await SaveLinkAsync(linkDb, link, ct);
            return OpenfeedOutcome.Transient;
        }

        var counts = new PullCounts();
        var ingest = scope.ServiceProvider.GetRequiredService<IngestService>();
        var createdAt = Timestamps.ToMicroseconds(now);
        var order = 0;
        var newest = link.NewestPostedDate;
        try
        {
            foreach (var t in transactions)
            {
                var (row, skip) = FeedRows.Map(t, link.BankAccountId, link.StartDate, time.LocalTimeZone);
                if (row is null)
                {
                    Count(counts, skip!.Value);
                    continue;
                }
                if (newest is null || row.Date > newest) newest = row.Date;
                switch (await ingest.AddFedAsync(account, row, createdAt.AddMicroseconds(order++)))
                {
                    case IngestStatus.Created: counts.Created++; break;
                    case IngestStatus.Duplicate: counts.AlreadyIn++; break;
                    case IngestStatus.PreviouslyDeleted: counts.PreviouslyDeleted++; break;
                }
            }
        }
        catch (ApiProblem e)
        {
            // A row ingest refuses abandons this link's unit of work; the other links go on.
            AppEvents.BankFeedLinkSaveFailed(_logger, link.Id, e.GetType().Name);
            return OpenfeedOutcome.Transient;
        }

        // 5. The link's new rows and its pull record, in one save.
        link.NewestPostedDate = newest;
        link.LastPullAt = now;
        SetLinkState(link, BankLinkState.Working);
        if (!await SaveLinkAsync(linkDb, link, ct)) return OpenfeedOutcome.Transient;
        pulled[link.Id] = counts;
        AppEvents.BankFeedLinkPulled(_logger, link.Id, counts.Created, counts.AlreadyIn, counts.PreviouslyDeleted, counts.Pending, counts.BeforeStart,
            counts.NoDate, counts.BadAmount, counts.NotAud);
        return OpenfeedOutcome.Ok;
    }

    /// <summary>The later of the start date and <see cref="OverlapDays"/> before the newest posted date pulled.</summary>
    internal static DateOnly WindowStart(BankLink link) =>
        link.NewestPostedDate is { } newest && newest.AddDays(-OverlapDays) > link.StartDate ? newest.AddDays(-OverlapDays) : link.StartDate;

    /// <summary>
    /// The bank's figures as read, each kept only when it reads as an amount does (else null); a balance that could not be
    /// read, or is not in Australian dollars, keeps no figure and is marked unavailable. Either way it is when it was read.
    /// </summary>
    private static void KeepBalance(BankLink link, OpenfeedResult<OpenfeedBalance> balance, DateTimeOffset now)
    {
        link.BalanceReadAt = now;
        if (balance.Value is { } b && (b.Currency is null || string.Equals(b.Currency, "AUD", StringComparison.Ordinal)))
        {
            link.BankCurrentCents = Cents(b.Current);
            link.BankAvailableCents = Cents(b.Available);
            link.BankLimitCents = Cents(b.Limit);
            link.BalanceUnavailable = false;
        }
        else
        {
            link.BankCurrentCents = null;
            link.BankAvailableCents = null;
            link.BankLimitCents = null;
            link.BalanceUnavailable = true;
        }
    }

    private static long? Cents(string? text) => FeedAmounts.TryParseCents(text, out var cents) ? cents : null;

    private static void Count(PullCounts counts, FeedSkip skip)
    {
        switch (skip)
        {
            case FeedSkip.Pending: counts.Pending++; break;
            case FeedSkip.BeforeStart: counts.BeforeStart++; break;
            case FeedSkip.NoDate: counts.NoDate++; break;
            case FeedSkip.BadAmount: counts.BadAmount++; break;
            case FeedSkip.NotAud: counts.NotAud++; break;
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
    private Task RefusedAsync(BankConnection connection, OpenfeedOutcome? outcome, DateTimeOffset now, CancellationToken ct) => outcome switch
    {
        null => SetStateAsync(connection, BankConnectionState.ReconnectNeeded, now, ct),
        OpenfeedOutcome.GrantRevoked => SetStateAsync(connection, BankConnectionState.SharingStopped, now, ct),
        OpenfeedOutcome.CreditsOut => SetStateAsync(connection, BankConnectionState.CreditsOut, now, ct),
        _ => TroubleAsync(connection, now, markLinks: true, ct),
    };

    /// <summary>
    /// Sets the trouble time if it is not set. After <see cref="NotUpdatingAfter"/> of trouble that stopped the whole
    /// connection (<paramref name="markLinks"/>), its working links show as not updating, in the same save; a link whose own
    /// read failed marked itself.
    /// </summary>
    private async Task TroubleAsync(BankConnection connection, DateTimeOffset now, bool markLinks, CancellationToken ct)
    {
        var began = connection.TroubleSince ?? now;
        var changed = connection.TroubleSince is null;
        connection.TroubleSince = began;
        if (markLinks && now - began >= NotUpdatingAfter)
        {
            var working = await db.Set<BankLink>().Where(l => l.ConnectionId == connection.Id && l.State == BankLinkState.Working).ToListAsync(ct);
            foreach (var link in working) SetLinkState(link, BankLinkState.NotUpdating);
            changed |= working.Count > 0;
        }
        if (!changed) return;
        connection.SetState(connection.State, now);
        if (await SaveConnectionAsync(ct)) AppEvents.BankFeedConnectionState(_logger, connection.Id, Word(connection.State.ToString()), true);
    }

    private async Task SetStateAsync(BankConnection connection, BankConnectionState state, DateTimeOffset now, CancellationToken ct)
    {
        connection.SetState(state, now);
        if (await SaveConnectionAsync(ct)) AppEvents.BankFeedConnectionState(_logger, connection.Id, Word(state.ToString()), connection.TroubleSince is not null);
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
