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

    public static void Map(RouteGroupBuilder budget)
    {
        budget.MapGroup("/bank-feed").AddEndpointFilter<BankFeedAdminFilter>().MapGet("/bank-accounts", BankAccountsAsync);
        var account = budget.MapGroup("/accounts/{id:guid}/bank-link").AddEndpointFilter<BankFeedAdminFilter>().AddEndpointFilter<ApiErrorFilter>();
        account.MapPut("", LinkAsync);
        account.MapDelete("", UnlinkAsync);
    }

    /// <summary>
    /// For each working connection made with the current keys and client ID, its bank accounts not yet linked in this budget,
    /// read live, each balance read on its own so one failure shows only as unavailable. A connection a pull holds now is left
    /// out for now; one whose renewal or list is refused is left out and its state set, as a pull would. Listing fills the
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
        foreach (var connectionId in working)
        {
            if (!locks.TryEnter(connectionId, out var release)) continue;
            using (release)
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
        return Results.Ok(views);
    }

    /// <summary>PUT: links a bank account to an existing account (docs/SPEC.md 4.18 "Link") and answers the link view.</summary>
    private static async Task<IResult> LinkAsync(Guid id, BankLinkInput body, AppDbContext db, BankLinking linking, CancellationToken ct)
    {
        var account = await db.Set<Account>().FindAsync([id], ct) ?? throw ApiProblem.NotFound($"There is no account with id {id}.");
        await linking.RequireLinkableAsync(account, ct);
        var needsBalance = !await db.Set<Transaction>().AnyAsync(t => t.AccountId == id, ct);
        using var prepared = await linking.PrepareAsync(body, needsBalance, ct);
        await linking.StageAsync(prepared, account, accountIsNew: false, ct);
        await linking.SaveAsync(prepared, ct);
        return Results.Ok(linking.View(prepared));
    }

    /// <summary>DELETE: stops the account's feed (docs/SPEC.md 4.18 "Unlink"): the link goes, every imported row stays.</summary>
    private static async Task<IResult> UnlinkAsync(Guid id, AppDbContext db, HttpContext http, CancellationToken ct)
    {
        var account = await db.Set<Account>().FindAsync([id], ct) ?? throw ApiProblem.NotFound($"There is no account with id {id}.");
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
