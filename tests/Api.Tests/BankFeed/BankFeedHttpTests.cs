using System.Net;
using Budgeting.Api.Auth;
using Budgeting.Api.BankFeed;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// The handler every openfeed request uses (docs/SPEC.md 4.18): it connects only to public addresses, so a discovery document
/// that names another endpoint cannot send the client assertion or a refresh token into the server's own network, and one
/// client is kept for every request. Each refused address is a literal, refused before any connection is tried, so nothing
/// leaves this machine.
/// </summary>
public class BankFeedHttpTests
{
    [Theory]
    [InlineData("https://169.254.169.254/")]
    [InlineData("https://127.0.0.1/")]
    [InlineData("https://10.0.0.5/")]
    [InlineData("https://172.16.4.2/")]
    [InlineData("https://192.168.1.20/")]
    [InlineData("https://100.64.0.1/")]
    [InlineData("https://[::1]/")]
    [InlineData("https://[fd00::1]/")]
    [InlineData("https://[::ffff:192.168.1.20]/")]
    [InlineData("http://203.0.113.10/")]
    public async Task The_openfeed_handler_refuses_to_connect_to_an_address_that_is_not_public(string url)
    {
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => new BankFeedHttpHandlerFactory().Client.GetAsync(url));
        Assert.True(OutboundHttp.IsRefusal(ex));
    }

    [Theory]
    [InlineData("203.0.113.10", true)]
    [InlineData("8.8.8.8", true)]
    [InlineData("2001:db8::1", true)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.31.255.255", false)]
    [InlineData("172.32.0.1", true)]
    [InlineData("192.168.0.1", false)]
    [InlineData("100.127.255.255", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("fc00::1", false)]
    [InlineData("::1", false)]
    [InlineData("64:ff9b::a00:1", false)] // NAT64 of 10.0.0.1
    public void Only_a_public_address_is_one_openfeed_may_be_reached_at(string address, bool allowed) =>
        Assert.Equal(allowed, OutboundHttp.IsPublicAddress(IPAddress.Parse(address)));

    [Fact]
    public async Task Every_openfeed_call_goes_through_one_kept_handler()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();

        await app.WithClientAsync(c => c.AccountsAsync(keys, StubOpenfeed.AccessToken, CancellationToken.None));
        await app.WithClientAsync(c => c.AccountsAsync(keys, StubOpenfeed.AccessToken, CancellationToken.None));
        await app.WithClientAsync(c => c.BalanceAsync(keys, StubOpenfeed.AccessToken, "acct-1", CancellationToken.None));

        Assert.Equal(3, app.Openfeed.Requests.Count);
        Assert.Equal(1, app.Handlers.Created);
    }
}
