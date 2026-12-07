using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// The feed view on the account list (docs/SPEC.md 4.18, after the endpoints table): each linked account's
/// <see cref="BankFeedLinkView"/>, the same view Sync now and the link answer (<see cref="BankFeedLinkView.For"/>). The account
/// list gives it to admins as <c>bankFeed</c> and to everyone as <c>bankFeedStopped</c> (its <see cref="BankFeedLinkView.Stopped"/>),
/// for the side panel's dot. Reads the links once, their connections once and, only when there are links, the bank feed settings.
/// </summary>
internal static class BankFeedAccountView
{
    /// <summary>The view of every linked account in the current budget, by Dosh account id.</summary>
    public static async Task<Dictionary<Guid, BankFeedLinkView>> ForAccountsAsync(AppDbContext db, BankFeedKeys keys, TimeZoneInfo zone, BankFeedOptions options)
    {
        var links = await db.Set<BankLink>().AsNoTracking().ToListAsync();
        if (links.Count == 0) return [];
        var connectionIds = links.Select(l => l.ConnectionId).Distinct().ToList();
        var connections = await db.Set<BankConnection>().AsNoTracking().Where(c => connectionIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id);
        // Which keys connections were made with, from the memoised thumbprint: no private key is unprotected here.
        using var setup = await BankFeedSetup.ReadForViewAsync(db, keys, CancellationToken.None);
        return links
            .Where(l => connections.ContainsKey(l.ConnectionId))
            .ToDictionary(l => l.AccountId, l => BankFeedLinkView.For(l, connections[l.ConnectionId], setup, zone, options));
    }
}
