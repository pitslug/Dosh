using System.Globalization;
using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Budgeting.Api.Logging;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// The connections list, Remove connection and the words for every state (docs/SPEC.md 4.18). The words are the server's:
/// the client keeps no copy. The list never carries a grant id, a token or a consent handle.
/// </summary>
public static class BankFeedConnections
{
    public const string AwaitingConsentWords = "Waiting for sharing to be agreed at openfeed.";
    public const string WorkingWords = "Working.";
    public const string ReconnectNeededWords = "Reconnect needed.";
    public const string SharingStoppedWords = "Sharing was stopped at openfeed.";
    public const string CreditsOutWords = "openfeed credits ran out. Top up at openfeed.";
    public const string NoLongerSharedWords = "This account is no longer shared.";
    public const string NotFoundText = "There is no bank connection with that id.";

    public sealed record LinkView(Guid AccountId, string AccountName);

    public sealed record ConnectionView(Guid Id, string State, string StateWords, DateTimeOffset Since, IReadOnlyList<string> Institutions,
        IReadOnlyList<LinkView> Links);

    /// <summary>A connection state's words, as SPEC 4.18's refusal table gives them.</summary>
    public static string Words(BankConnectionState state) => state switch
    {
        BankConnectionState.AwaitingConsent => AwaitingConsentWords,
        BankConnectionState.Working => WorkingWords,
        BankConnectionState.ReconnectNeeded => ReconnectNeededWords,
        BankConnectionState.SharingStopped => SharingStoppedWords,
        BankConnectionState.CreditsOut => CreditsOutWords,
        _ => ReconnectNeededWords,
    };

    /// <summary>A link state's words; <paramref name="since"/> is when trouble began, shown in the server's time zone.</summary>
    public static string Words(BankLinkState state, DateTimeOffset? since) => Words(state, since, TimeZoneInfo.Local);

    /// <summary>A link state's words, with <paramref name="since"/> shown in <paramref name="zone"/>.</summary>
    public static string Words(BankLinkState state, DateTimeOffset? since, TimeZoneInfo zone) => state switch
    {
        BankLinkState.Working => WorkingWords,
        BankLinkState.NoLongerShared => NoLongerSharedWords,
        BankLinkState.NotUpdating => since is { } at ? $"Not updating since {When(TimeZoneInfo.ConvertTime(at, zone))}." : "Not updating.",
        _ => NoLongerSharedWords,
    };

    /// <summary>A moment as words, such as "7 December 2026, 2:04 pm", from the local time given.</summary>
    public static string When(DateTimeOffset local)
    {
        var hour = local.Hour % 12 == 0 ? 12 : local.Hour % 12;
        return local.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)
            + ", " + hour.ToString(CultureInfo.InvariantCulture) + ":" + local.Minute.ToString("00", CultureInfo.InvariantCulture)
            + (local.Hour < 12 ? " am" : " pm");
    }

    /// <summary>
    /// The state a connection shows: its stored state, except that one made with other keys or another client ID than the
    /// current ones needs a reconnect (nothing is written: replacing keys or the client ID needs no write across budgets).
    /// </summary>
    internal static BankConnectionState Shown(BankConnection connection, BankFeedSetup setup) =>
        connection.State != BankConnectionState.AwaitingConsent && !setup.Made(connection) ? BankConnectionState.ReconnectNeeded : connection.State;

    internal static async Task<IResult> ListAsync(AppDbContext db, BankFeedKeys keys, CancellationToken ct)
    {
        // Only which keys and client ID connections were made with: no private key is unprotected for a list.
        using var setup = await BankFeedSetup.ReadForViewAsync(db, keys, ct);
        var connections = await db.Set<BankConnection>().AsNoTracking().ToListAsync(ct);
        var links = await (from l in db.Set<BankLink>()
                           join a in db.Set<Account>() on l.AccountId equals a.Id
                           select new { l.ConnectionId, l.AccountId, a.Name }).AsNoTracking().ToListAsync(ct);
        var views = connections
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id)
            .Select(c =>
            {
                var state = Shown(c, setup);
                return new ConnectionView(c.Id, JsonNamingPolicy.CamelCase.ConvertName(state.ToString()), Words(state), c.StateSince, c.InstitutionList(),
                    links.Where(l => l.ConnectionId == c.Id)
                        .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.AccountId)
                        .Select(l => new LinkView(l.AccountId, l.Name)).ToList());
            })
            .ToList();
        return Results.Ok(views);
    }

    /// <summary>
    /// Deletes the connection (its refresh token with it) and its links in one save; every imported row stays. A token or
    /// state written meanwhile (a pull) clashes on <see cref="BankConnection.Revision"/>: 409 <c>bank_feed_busy</c>. It holds the
    /// connection's lock, as every writer of a connection or its links does, so a pull or a link running now makes it 409
    /// <c>bank_feed_busy</c> before anything is read, and nothing can link to the connection while it is removed.
    /// </summary>
    internal static async Task<IResult> RemoveAsync(Guid id, HttpContext http, AppDbContext db, BankFeedLocks locks, CancellationToken ct)
    {
        if (!locks.TryEnter(id, out var release))
            return BankFeedConnectEndpoints.Problem(StatusCodes.Status409Conflict, BankFeedConnectEndpoints.BusyText, BankFeedConnectEndpoints.BusyCode);
        using var _ = release;
        var connection = await db.Set<BankConnection>().SingleOrDefaultAsync(c => c.Id == id, ct);
        if (connection is null)
            return Results.Problem(title: "Not found", detail: NotFoundText, statusCode: StatusCodes.Status404NotFound);
        var links = await db.Set<BankLink>().Where(l => l.ConnectionId == id).ToListAsync(ct);
        db.RemoveRange(links);
        db.Remove(connection);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return BankFeedConnectEndpoints.Problem(StatusCodes.Status409Conflict, BankFeedConnectEndpoints.BusyText, BankFeedConnectEndpoints.BusyCode);
        }
        AppEvents.BankFeedConnectionRemoved(AppEvents.Logger(http, AppEvents.BankFeedCategory), id, links.Count, AuthPrincipal.UserId(http.User));
        return Results.NoContent();
    }
}
