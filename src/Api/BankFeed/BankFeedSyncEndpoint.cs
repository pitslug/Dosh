using Microsoft.EntityFrameworkCore;
using Budgeting.Api.Data;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// Sync now (docs/SPEC.md 4.18): <c>POST /accounts/{id}/bank-link/sync</c> runs the pull for the account's link's whole
/// connection and answers the link view. Admin only, judged in a filter after the budget's access filter, so a non-member
/// gets that filter's 404. An account that is not in this budget and one with no bank feed answer the same 404. While a
/// pull of the connection runs, 409 <c>bank_feed_busy</c>.
/// </summary>
public static class BankFeedSyncEndpoint
{
    public const string NoLinkText = "That account has no bank feed.";

    public static void Map(RouteGroupBuilder budget) =>
        budget.MapPost("/accounts/{id:guid}/bank-link/sync", SyncAsync).AddEndpointFilter(BankFeedConnectEndpoints.AdminOnly);

    private static async Task<IResult> SyncAsync(Guid id, AppDbContext db, BankFeedPuller puller, CancellationToken ct)
    {
        var linkId = await db.Set<BankLink>().AsNoTracking().Where(l => l.AccountId == id).Select(l => (Guid?)l.Id).SingleOrDefaultAsync(ct);
        if (linkId is null) return NotFound();
        var result = await puller.PullLinkNowAsync(linkId.Value, ct);
        if (result.Busy)
            return BankFeedConnectEndpoints.Problem(StatusCodes.Status409Conflict, BankFeedConnectEndpoints.BusyText, BankFeedConnectEndpoints.BusyCode);
        return result.View is { } view ? Results.Ok(view) : NotFound();
    }

    private static IResult NotFound() => Results.Problem(title: "Not found", detail: NoLinkText, statusCode: StatusCodes.Status404NotFound);
}
