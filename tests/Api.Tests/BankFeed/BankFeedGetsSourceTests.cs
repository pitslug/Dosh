using System.Text.RegularExpressions;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// A read that calls openfeed or renews a token is never a GET (AGENTS.md): a GET is reachable by a cross-site link or an
/// image, so one that spends openfeed's credits, takes a connection's lock or rotates a refresh token could be started by
/// another site. The only GETs the bank feed maps are the connections list and the settings read (database only), the two
/// addresses openfeed itself sends the browser to (each claims a one-time value before it sends anything) and the public key set.
/// </summary>
public class BankFeedGetsSourceTests
{
    private static readonly string[] Allowed =
    [
        "BankFeedConnectEndpoints.cs MapGet(\"/connections\"",
        "BankFeedConnectEndpoints.cs MapGet(\"/callback\"",
        "BankFeedConnectEndpoints.cs MapGet(\"/consent-return/{handle}\"",
        "BankFeedEndpoints.cs MapGet(\"\"",
        "BankFeedPublicEndpoints.cs MapMethods(JwksPath",
    ];

    [Fact]
    public void The_bank_feed_maps_no_GET_but_the_ones_that_call_nothing_at_openfeed_and_the_browser_returns()
    {
        var folder = Path.Combine(BankFeedApp.RepoRoot(), "src", "Api", "BankFeed");
        var found = Directory.GetFiles(folder, "*.cs")
            .SelectMany(file => Regex.Matches(File.ReadAllText(file), @"Map(Get|Methods)\((""[^""]*""|[A-Za-z]+)")
                .Select(m => $"{Path.GetFileName(file)} {m.Value}"))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(Allowed.Order(StringComparer.Ordinal), found);
    }
}
