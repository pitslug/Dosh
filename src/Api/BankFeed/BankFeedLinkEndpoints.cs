using Budgeting.Api.Accounts;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Logging;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// The bank accounts list, Link and Unlink (docs/SPEC.md 4.18). Admin only, judged in a filter after the budget's access
/// filter, so a non-member gets that filter's 404. An account that is not in this budget answers as one that does not exist.
/// </summary>
public static class BankFeedLinkEndpoints
{
    public sealed record BankAccountView(Guid ConnectionId, string BankAccountId, string Name, string? MaskedNumber, string? Institution, bool Closed,
        long? CurrentCents, long? AvailableCents, long? LimitCents, DateTimeOffset? BalanceReadAt, bool BalanceUnavailable);

    /// <summary>
    /// The two reads here (the bank accounts list and a loan's figures at its bank) are POSTs, though they change nothing a
    /// person sees: each takes a connection's lock, renews its token (rotating the refresh token) and spends openfeed's
    /// credits, and a GET could be started by another site with a link or an image. A read that calls openfeed is never a GET.
    /// </summary>
    public static void Map(RouteGroupBuilder budget)
    {
        budget.MapGroup("/bank-feed").AddEndpointFilter(BankFeedConnectEndpoints.AdminOnly).MapPost("/bank-accounts", BankAccountsAsync);
        var account = budget.MapGroup("/accounts/{id:guid}/bank-link").AddEndpointFilter(BankFeedConnectEndpoints.AdminOnly).AddEndpointFilter<ApiErrorFilter>();
        account.MapPut("", LinkAsync);
        account.MapPatch("", MoveStartAsync);
        account.MapDelete("", UnlinkAsync);
        account.MapPost("/loan", LoanAsync);
    }

    /// <summary>
    /// For each working connection made with the current keys and client ID, its bank accounts not yet linked in this budget,
    /// read live, each balance read on its own so one failure shows only as unavailable. Every working connection's lock is
    /// taken first: while a pull (or a link) holds any of them the list is 409 <c>bank_feed_busy</c> and nothing is sent, so a
    /// bank never silently drops off the list. A connection whose renewal or list is refused is left out and its state set, as
    /// a pull would. Listing fills the
    /// connection's institution names. The renewal is the pull's own (<see cref="BankFeedPuller.RenewAsync"/>), under the lock.
    /// </summary>
    private static async Task<IResult> BankAccountsAsync(AppDbContext db, BankFeedKeys keys, BankFeedPuller puller, OpenfeedClient client,
        BankFeedLocks locks, TimeProvider time, HttpContext http, CancellationToken ct)
    {
        var logger = AppEvents.Logger(http, AppEvents.BankFeedCategory);
        using var setup = await BankFeedSetup.ReadAsync(db, keys, ct);
        var views = new List<BankAccountView>();
        if (!setup.Ready) return Results.Ok(views);
        var linked = (await db.Set<BankLink>().AsNoTracking().Select(l => l.BankAccountId).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        // Oldest connection first, sorted in memory (sqlite cannot order DateTimeOffset).
        var working = (await db.Set<BankConnection>().AsNoTracking().Where(c => c.State == BankConnectionState.Working).Select(c => new { c.Id, c.CreatedAt }).ToListAsync(ct))
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).Select(c => c.Id).ToList();
        var held = new List<IDisposable>();
        try
        {
            foreach (var connectionId in working)
            {
                if (!locks.TryEnter(connectionId, out var release))
                    return BankFeedConnectEndpoints.Problem(StatusCodes.Status409Conflict, BankFeedConnectEndpoints.BusyText, BankFeedConnectEndpoints.BusyCode);
                held.Add(release);
            }
            foreach (var connectionId in working)
            {
                // Each connection's writes stand alone: nothing an earlier one left tracked rides on its saves.
                db.ChangeTracker.Clear();
                var connection = await db.Set<BankConnection>().SingleOrDefaultAsync(c => c.Id == connectionId, ct);
                if (connection is null || connection.State != BankConnectionState.Working || !setup.Made(connection)) continue;
                var now = Timestamps.ToMicroseconds(time.GetUtcNow());
                if ((await puller.RenewAsync(connection, setup, now, ct)).AccessToken is not { } accessToken) continue;
                var listed = await client.AccountsAsync(setup.Signing!, accessToken, ct);
                if (listed.Value is not { } accounts)
                {
                    await puller.RefusedAsync(connection, listed.Outcome, now, ct);
                    continue;
                }
                var institutions = BankLinking.InstitutionsOf(accounts);
                if (!string.Equals(institutions, connection.Institutions, StringComparison.Ordinal))
                {
                    connection.Institutions = institutions;
                    try
                    {
                        await db.SaveChangesAsync(ct);
                    }
                    catch (DbUpdateConcurrencyException e)
                    {
                        AppEvents.BankFeedSaveLost(logger, e.GetType().Name);
                    }
                }

                var found = new List<BankAccountView>();
                var stopped = false;
                foreach (var bank in accounts.Where(a => BankFeedIds.IsBankAccountId(a.Id) && !linked.Contains(a.Id)))
                {
                    var balance = await client.BalanceAsync(setup.Signing!, accessToken, bank.Id, ct);
                    if (balance.Outcome is OpenfeedOutcome.GrantRevoked or OpenfeedOutcome.CreditsOut)
                    {
                        await puller.RefusedAsync(connection, balance.Outcome, now, ct);
                        stopped = true;
                        break;
                    }
                    // The bank's figures as a pull keeps them: unavailable unless read in Australian dollars.
                    var figures = new BankLink();
                    if (balance.Value is null) figures.BalanceUnavailable = true;
                    else BankFeedPuller.KeepBalance(figures, balance, now);
                    found.Add(new BankAccountView(connection.Id, bank.Id, bank.Name, bank.MaskedNumber, bank.Institution,
                        string.Equals(bank.Status, "CLOSED", StringComparison.OrdinalIgnoreCase),
                        figures.BankCurrentCents, figures.BankAvailableCents, figures.BankLimitCents, figures.BalanceUnavailable ? null : figures.BalanceReadAt,
                        figures.BalanceUnavailable));
                }
                if (stopped) continue;
                views.AddRange(found
                    .OrderBy(v => v.Institution ?? "", StringComparer.OrdinalIgnoreCase).ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(v => v.BankAccountId, StringComparer.Ordinal));
            }
        }
        finally
        {
            foreach (var release in held) release.Dispose();
        }
        return Results.Ok(views);
    }

    /// <summary>PUT: links a bank account to an existing account (docs/SPEC.md 4.18 "Link") and answers the link view.</summary>
    private static async Task<IResult> LinkAsync(Guid id, BankLinkInput body, AppDbContext db, BankLinking linking, CancellationToken ct)
    {
        var account = await db.Set<Account>().FindAsync([id], ct) ?? throw ApiProblem.NotFound($"There is no account with id {id}.");
        await linking.RequireLinkableAsync(account, ct);
        var needsBalance = !await db.Set<Transaction>().AnyAsync(t => t.AccountId == id, ct);
        using var prepared = await linking.PrepareAsync(body, needsBalance, newAccount: false, ct);
        await linking.CommitAsync(prepared, account, accountIsNew: false, ct);
        return Results.Ok(linking.View(prepared));
    }

    /// <summary>PATCH: moves the link's start date earlier (docs/SPEC.md 4.18 "Move the start date earlier") and answers <c>{ link, added, startingBalance }</c>.</summary>
    private static async Task<IResult> MoveStartAsync(Guid id, BankLinkStartInput? body, AppDbContext db, BankLinking linking, CancellationToken ct)
    {
        var account = await db.Set<Account>().FindAsync([id], ct) ?? throw ApiProblem.NotFound($"There is no account with id {id}.");
        return Results.Ok(await linking.MoveStartAsync(account, body?.StartDate, ct));
    }

    /// <summary>GET loan: the loan's figures at its bank (docs/SPEC.md 4.25 "Fill in from bank").</summary>
    private static async Task<IResult> LoanAsync(Guid id, AppDbContext db, BankLinking linking, CancellationToken ct)
    {
        var account = await db.Set<Account>().FindAsync([id], ct) ?? throw ApiProblem.NotFound($"There is no account with id {id}.");
        return Results.Ok(await linking.ReadLoanAsync(account, ct));
    }

    /// <summary>
    /// DELETE: stops the account's feed (docs/SPEC.md 4.18 "Unlink"): the link goes, every imported row stays. It holds the
    /// connection's lock, as every writer of a link does: while a pull or link holds it, 409 <c>bank_feed_busy</c>.
    /// </summary>
    private static async Task<IResult> UnlinkAsync(Guid id, AppDbContext db, BankFeedLocks locks, HttpContext http, CancellationToken ct)
    {
        var account = await db.Set<Account>().FindAsync([id], ct) ?? throw ApiProblem.NotFound($"There is no account with id {id}.");
        var connectionId = await db.Set<BankLink>().AsNoTracking().Where(l => l.AccountId == account.Id).Select(l => (Guid?)l.ConnectionId).SingleOrDefaultAsync(ct)
            ?? throw ApiProblem.NotFound(BankFeedSyncEndpoint.NoLinkText);
        if (!locks.TryEnter(connectionId, out var release))
            throw ApiProblem.Conflict(BankFeedConnectEndpoints.BusyText, BankFeedConnectEndpoints.BusyCode);
        using var _ = release;
        // Read again under the lock: what a pull saved before it let go.
        var link = await db.Set<BankLink>().SingleOrDefaultAsync(l => l.AccountId == account.Id, ct)
            ?? throw ApiProblem.NotFound(BankFeedSyncEndpoint.NoLinkText);
        db.Remove(link);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException e)
        {
            // Removed meanwhile (a Remove of its connection): the end is the same.
            AppEvents.BankFeedSaveLost(AppEvents.Logger(http, AppEvents.BankFeedCategory), e.GetType().Name);
        }
        AppEvents.BankFeedUnlinked(AppEvents.Logger(http, AppEvents.BankFeedCategory), link.Id, account.Id, AuthPrincipal.UserId(http.User));
        return Results.NoContent();
    }
}
