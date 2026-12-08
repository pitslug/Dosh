using System.Text.Json;

namespace Budgeting.Api.BankFeed;

/// <summary>The bank's own figures for a linked account, for display only: no balance, budget figure or engine input reads them.</summary>
public sealed record BankFeedFigures(long? CurrentCents, long? AvailableCents, long? LimitCents, bool Unavailable);

/// <summary>
/// The link view (docs/SPEC.md 4.18, after the endpoints table): Sync now's answer, and each account's <c>bankFeed</c> on
/// the account list for admins. <see cref="State"/> is the connection's shown state when it is not working, otherwise the
/// link's; <see cref="Words"/> that state's words; <see cref="Stopped"/> true when either is not working;
/// <see cref="LastSyncAt"/> the last successful pull (null before one); <see cref="StartDate"/> the link's start date. <see cref="Institution"/>, <see cref="Name"/> and
/// <see cref="MaskedNumber"/> name the bank account as the stored link holds it, so the account dialog can show it;
/// <see cref="TopUpUrl"/> is where to top up openfeed credits (<see cref="BankFeedOptions.TopUpText"/>), only while the
/// state is <c>creditsOut</c>. It never carries a bank account id, a grant id or a token.
/// </summary>
public sealed record BankFeedLinkView(string State, string Words, bool Stopped, DateTimeOffset? LastSyncAt, DateOnly StartDate, string? Institution, string Name,
    string? MaskedNumber, string? TopUpUrl, BankFeedFigures Bank)
{
    /// <summary>
    /// The view of <paramref name="link"/> on <paramref name="connection"/>. A connection made with other keys or another
    /// client ID than the current ones shows as needing a reconnect (<see cref="BankFeedConnections.Shown"/>); the time in
    /// "Not updating since" is the link's own last successful pull (before one, when it was linked), shown in
    /// <paramref name="zone"/>.
    /// </summary>
    internal static BankFeedLinkView For(BankLink link, BankConnection connection, BankFeedSetup setup, TimeZoneInfo zone, BankFeedOptions options)
    {
        var shown = BankFeedConnections.Shown(connection, setup);
        var stopped = shown != BankConnectionState.Working || link.State != BankLinkState.Working;
        var (state, words) = shown != BankConnectionState.Working
            ? (Word(shown.ToString()), BankFeedConnections.Words(shown))
            : (Word(link.State.ToString()), BankFeedConnections.Words(link.State, link.LastPullAt ?? link.LinkedAt, zone));
        return new BankFeedLinkView(state, words, stopped, link.LastPullAt, link.StartDate, link.Institution, link.BankAccountName, link.MaskedNumber,
            shown == BankConnectionState.CreditsOut ? options.TopUpText : null,
            new BankFeedFigures(link.BankCurrentCents, link.BankAvailableCents, link.BankLimitCents, link.BalanceUnavailable));
    }

    private static string Word(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);
}
