using System.Net;
using System.Security.Cryptography;
using System.Text;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Tests.Budgets;
using Microsoft.AspNetCore.WebUtilities;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>Connect (docs/SPEC.md 4.18): set-up first, a return address in this budget, the PAR and the stored attempt. All values are synthetic.</summary>
public class BankFeedConnectTests
{
    private static readonly Guid Budget = TestHost.DefaultBudgetId;
    private static readonly string ParPath = new Uri(StubOpenfeed.ParEndpoint).AbsolutePath;

    [Fact]
    public async Task Connecting_before_the_bank_feed_is_set_up_is_refused_with_the_set_up_words()
    {
        await using var app = BankFeedApp.Start();
        var admin = await app.AdminAsync();

        // No keys and no IDs, then keys without IDs, then IDs without keys.
        var none = await app.ConnectAsync(admin, $"/b/{Budget}/accounts");
        await app.SeedReadyKeysAsync();
        var keysOnly = await app.ConnectAsync(admin, $"/b/{Budget}/accounts");
        await app.SetRowsAsync((BankFeedSettingKeys.ClientKey, null), (BankFeedSettingKeys.DpopKey, null));
        await app.SetAppIdsAsync(StubOpenfeed.ClientId, StubOpenfeed.AppId);
        var idsOnly = await app.ConnectAsync(admin, $"/b/{Budget}/accounts");

        foreach (var response in new[] { none, keysOnly, idsOnly })
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(BankFeedConnectEndpoints.NotSetUpCode, await BankFeedApp.Code(response));
            Assert.Equal("Set up the bank feed in Settings first.", await BankFeedApp.Detail(response));
        }
        Assert.Empty(app.Openfeed.Requests);
        Assert.Empty(await app.AllStartsAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://elsewhere.example/b/{budget}/accounts")]
    [InlineData("//elsewhere.example/b/{budget}/accounts")]
    [InlineData("/\\elsewhere.example")]
    [InlineData("/budget")]
    [InlineData("/b/{other}/accounts")]
    [InlineData("/b/{budget}x/accounts")]
    [InlineData("/b/{budget}/../../settings")]
    [InlineData("/b/{budget}/accounts//elsewhere.example")]
    [InlineData("/b/{budget}/accounts#fragment")]
    [InlineData("/b/{budget}/acc\tounts")]
    [InlineData("/b/{budget}/acc ounts")]
    public async Task A_return_address_that_is_not_a_path_in_this_budget_is_refused_before_openfeed_is_asked(string? returnTo)
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();

        var response = await app.ConnectAsync(admin, returnTo?.Replace("{budget}", Budget.ToString()).Replace("{other}", Guid.NewGuid().ToString()));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(BankFeedConnectEndpoints.ReturnInvalidCode, await BankFeedApp.Code(response));
        Assert.Empty(app.Openfeed.Requests);
        Assert.Empty(await app.AllStartsAsync());
    }

    [Fact]
    public async Task Connect_pushes_the_request_with_this_budgets_callback_and_keeps_a_one_time_attempt_holding_no_token()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var returnTo = $"/b/{Budget}/accounts/one?dialog=account";

        var body = await BankFeedApp.Json(await app.ConnectAsync(admin, returnTo));

        var par = Assert.Single(app.Openfeed.To(ParPath));
        Assert.Equal($"https://localhost/api/budgets/{Budget}/bank-feed/callback", par.Form["redirect_uri"]);
        Assert.Equal(StubOpenfeed.ClientId, par.Form["client_id"]);
        Assert.Equal("S256", par.Form["code_challenge_method"]);
        Assert.Equal(
            $"{StubOpenfeed.AuthorizeEndpoint}?client_id={Uri.EscapeDataString(StubOpenfeed.ClientId)}&request_uri={Uri.EscapeDataString(StubOpenfeed.RequestUri)}",
            (string?)body["authorizationUrl"]);

        var start = Assert.Single(await app.AllStartsAsync());
        Assert.Equal(par.Form["state"], start.Id);
        Assert.Equal(43, start.Id.Length); // 32 random bytes, base64url
        Assert.Equal((Budget, app.AdminId, returnTo), (start.BudgetId, start.UserId, start.ReturnTo));
        Assert.Equal(par.Form["nonce"], start.Nonce);
        Assert.Equal(par.Form["code_challenge"], WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(start.CodeVerifier))));
        Assert.NotEqual(start.Id, start.Nonce);
        Assert.NotEqual(start.Id, start.CodeVerifier);
        app.AssertNoSecretsShown();
    }

    [Fact]
    public async Task Openfeed_not_answering_is_the_unreachable_refusal_and_keeps_no_attempt()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        app.Openfeed.Throw = new HttpRequestException("synthetic: no route");

        var response = await app.ConnectAsync(admin, $"/b/{Budget}/accounts");

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal(BankFeedConnectEndpoints.UnreachableCode, await BankFeedApp.Code(response));
        Assert.Equal("openfeed did not answer. Try again in a few minutes.", await BankFeedApp.Detail(response));
        Assert.Empty(await app.AllStartsAsync());
    }

    [Fact]
    public async Task A_member_may_not_connect_and_a_non_member_gets_the_unknown_budget_answer()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var memberId = await BudgetKit.AddUserAsync(app.Factory.Services, "connect.member");
        await BudgetKit.GrantAsync(app.Factory.Services, memberId, Budget);
        var member = TestHost.As(app.Client(), memberId);
        var stranger = await app.MemberAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await app.ConnectAsync(member, $"/b/{Budget}/accounts")).StatusCode);
        var foreign = await app.ConnectAsync(stranger, $"/b/{Budget}/accounts");
        var unknownId = Guid.NewGuid();
        var unknown = await app.ConnectAsync(admin, $"/b/{unknownId}/accounts", unknownId);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(await BudgetKit.RefusalAsync(unknown), await BudgetKit.RefusalAsync(foreign));
        Assert.Empty(app.Openfeed.Requests);
    }

    [Fact]
    public async Task Connecting_over_plain_http_is_refused_unless_the_host_is_loopback()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        await app.AdminAsync();
        var adminId = app.AdminId;

        var plain = await app.ConnectAsync(TestHost.As(app.Client("http://budget.example.net"), adminId), $"/b/{Budget}/accounts");
        Assert.Equal(HttpStatusCode.Conflict, plain.StatusCode);
        Assert.Equal(BankFeedConnectEndpoints.NeedsHttpsCode, await BankFeedApp.Code(plain));
        Assert.Equal("Connecting a bank needs the app to be reached over https.", await BankFeedApp.Detail(plain));
        Assert.Empty(app.Openfeed.Requests);
        Assert.Empty(await app.AllStartsAsync());

        foreach (var loopback in new[] { "http://localhost", "http://127.0.0.1:8080", "http://[::1]" })
            await BankFeedApp.Json(await app.ConnectAsync(TestHost.As(app.Client(loopback), adminId), $"/b/{Budget}/accounts"));
        Assert.Equal(3, (await app.AllStartsAsync()).Count);
    }
}
