using System.Net;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Tests.Auth;
using Budgeting.Api.Tests.Budgets;
using Microsoft.AspNetCore.WebUtilities;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// The callback (docs/SPEC.md 4.18): the state is used once, unexpired, by the same person in the same budget; <c>iss</c> is
/// the issuer; the code is exchanged; every refusal is a redirect with a fixed code, never a throw. All values are synthetic.
/// </summary>
public class BankFeedCallbackTests
{
    private static readonly Guid Budget = TestHost.DefaultBudgetId;
    private static readonly string TokenPath = new Uri(StubOpenfeed.TokenEndpoint).AbsolutePath;
    private static readonly string ReturnTo = $"/b/{Budget}/accounts/one";
    private static readonly string AccountsPage = $"/b/{Budget}/accounts";

    private static void AssertRedirect(HttpResponseMessage response, string expected)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(expected, response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task An_unknown_state_redirects_to_the_accounts_page_with_state_invalid_and_saves_nothing()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();

        AssertRedirect(await app.CallbackAsync(admin, "no-such-state-handle"), AccountsPage + "?bankFeedError=state_invalid");
        AssertRedirect(await app.CallbackAsync(admin, state: null), AccountsPage + "?bankFeedError=state_invalid");

        Assert.Empty(app.Openfeed.To(TokenPath));
        Assert.Empty(await app.AllConnectionsAsync());
    }

    [Fact]
    public async Task A_request_cancelled_while_the_code_is_exchanged_still_saves_the_refresh_token_openfeed_gave()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var state = await app.StartAsync(admin, ReturnTo);
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Openfeed.ExchangeHold = hold;
        using var cancel = new CancellationTokenSource();

        var calling = admin.GetAsync(BankFeedApp.FeedPath("/callback?code=" + BankFeedApp.AuthCode + "&state=" + Uri.EscapeDataString(state)
            + "&iss=" + Uri.EscapeDataString(StubOpenfeed.Issuer)), cancel.Token);
        try
        {
            await app.Openfeed.ExchangeReached.Task.WaitAsync(TimeSpan.FromSeconds(30));
            cancel.Cancel();
            // The server sees the request aborted while openfeed is still answering.
            await app.RequestAborted.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally
        {
            hold.TrySetResult();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => calling);

        var saved = await app.ConnectionSavedAsync(c => c.State == BankConnectionState.Working);
        Assert.Equal(StubOpenfeed.RefreshToken, app.Service<BankFeedTokens>().Unprotect(saved.RefreshTokenProtected));
    }

    [Fact]
    public async Task A_state_is_used_once()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var state = await app.StartAsync(admin, ReturnTo);

        AssertRedirect(await app.CallbackAsync(admin, state), ReturnTo + "?bankFeed=connected");
        AssertRedirect(await app.CallbackAsync(admin, state), AccountsPage + "?bankFeedError=state_invalid");

        Assert.Single(app.Openfeed.To(TokenPath));
        Assert.Single(await app.AllConnectionsAsync());
        Assert.Empty(await app.AllStartsAsync());
    }

    [Fact]
    public async Task A_state_older_than_ten_minutes_is_refused_and_removed()
    {
        var clock = new ManualClock();
        await using var app = BankFeedApp.Start(clock: clock);
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var state = await app.StartAsync(admin, ReturnTo);

        clock.Now += BankFeedStart.Lifetime;
        AssertRedirect(await app.CallbackAsync(admin, state), ReturnTo + "?bankFeedError=state_invalid");

        Assert.Empty(app.Openfeed.To(TokenPath));
        Assert.Empty(await app.AllConnectionsAsync());
        Assert.Empty(await app.AllStartsAsync());
    }

    [Fact]
    public async Task A_state_another_admin_started_is_refused_and_left_for_them()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var other = TestHost.As(app.Client(), await BudgetKit.AddUserAsync(app.Factory.Services, "other.admin", isAdmin: true));
        var state = await app.StartAsync(admin, ReturnTo);

        AssertRedirect(await app.CallbackAsync(other, state), AccountsPage + "?bankFeedError=state_invalid");

        Assert.Empty(app.Openfeed.To(TokenPath));
        Assert.Empty(await app.AllConnectionsAsync());
        Assert.Single(await app.AllStartsAsync());
        // Still good for the admin who started it.
        AssertRedirect(await app.CallbackAsync(admin, state), ReturnTo + "?bankFeed=connected");
    }

    [Fact]
    public async Task A_state_from_another_budget_is_refused()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var other = await BudgetKit.CreateBudgetAsync(admin, BudgetKit.Name("Other"));
        var state = await app.StartAsync(admin, $"/b/{other}/accounts", other);

        AssertRedirect(await app.CallbackAsync(admin, state, budgetId: Budget), AccountsPage + "?bankFeedError=state_invalid");

        Assert.Empty(app.Openfeed.To(TokenPath));
        Assert.Empty(await app.AllConnectionsAsync());
    }

    [Theory]
    [InlineData("https://auth.elsewhere.example")]
    [InlineData("")]
    [InlineData(null)]
    public async Task An_iss_other_than_the_issuer_is_issuer_mismatch_and_uses_the_state(string? iss)
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var state = await app.StartAsync(admin, ReturnTo);

        AssertRedirect(await app.CallbackAsync(admin, state, iss: iss), ReturnTo + "?bankFeedError=issuer_mismatch");

        Assert.Empty(app.Openfeed.To(TokenPath));
        Assert.Empty(await app.AllConnectionsAsync());
        Assert.Empty(await app.AllStartsAsync());
    }

    [Fact]
    public async Task The_issuer_with_a_trailing_slash_is_the_issuer()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var state = await app.StartAsync(admin, ReturnTo);

        AssertRedirect(await app.CallbackAsync(admin, state, iss: StubOpenfeed.Issuer + "/"), ReturnTo + "?bankFeed=connected");
    }

    [Fact]
    public async Task An_exchange_openfeed_refuses_is_exchange_failed_and_saves_no_connection()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var state = await app.StartAsync(admin, ReturnTo);
        app.Openfeed.Answer(TokenPath, HttpStatusCode.BadRequest, new JsonObject { ["error"] = "invalid_grant", ["error_description"] = StubOpenfeed.BodyMarker }.ToJsonString());

        AssertRedirect(await app.CallbackAsync(admin, state), ReturnTo + "?bankFeedError=exchange_failed");

        Assert.Empty(await app.AllConnectionsAsync());
        Assert.Empty(await app.AllStartsAsync());
        Assert.DoesNotContain(StubOpenfeed.BodyMarker, app.Logs.All);
    }

    [Fact]
    public async Task A_person_who_declined_at_openfeed_comes_back_declined()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var state = await app.StartAsync(admin, ReturnTo);

        AssertRedirect(await app.CallbackAsync(admin, state, code: null, error: "access_denied"), ReturnTo + "?bankFeedError=declined");

        Assert.Empty(app.Openfeed.To(TokenPath));
        Assert.Empty(await app.AllConnectionsAsync());
    }

    [Fact]
    public async Task An_answer_with_a_grant_saves_one_working_connection_with_the_refresh_token_protected()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var state = await app.StartAsync(admin, ReturnTo + "?dialog=account");
        var start = Assert.Single(await app.AllStartsAsync());

        AssertRedirect(await app.CallbackAsync(admin, state), ReturnTo + "?dialog=account&bankFeed=connected");

        var exchange = Assert.Single(app.Openfeed.To(TokenPath));
        Assert.Equal(("authorization_code", BankFeedApp.AuthCode, start.CodeVerifier), (exchange.Form["grant_type"], exchange.Form["code"], exchange.Form["code_verifier"]));
        Assert.Equal($"https://localhost/api/budgets/{Budget}/bank-feed/callback", exchange.Form["redirect_uri"]);

        var connection = Assert.Single(await app.AllConnectionsAsync());
        using var signing = await app.SigningAsync();
        Assert.Equal((Budget, BankConnectionState.Working, StubOpenfeed.GrantId, StubOpenfeed.ClientId, signing.DpopThumbprint, app.AdminId),
            (connection.BudgetId, connection.State, connection.GrantId, connection.ClientId, connection.DpopThumbprint, connection.CreatedByUserId));
        Assert.DoesNotContain(StubOpenfeed.RefreshToken, connection.RefreshTokenProtected);
        Assert.Equal(StubOpenfeed.RefreshToken, app.Service<BankFeedTokens>().Unprotect(connection.RefreshTokenProtected));
        Assert.Null(connection.ConsentHandle);
        Assert.Empty(await app.AllStartsAsync());
        app.AssertNoSecretsShown();
    }

    [Theory]
    [InlineData("not-a-grant-id")]
    [InlineData("5e6f7a8b-9c0d-4e1f-a2b3-c4d5e6f7a8b9/../x")]
    public async Task A_grant_id_of_the_wrong_shape_is_exchange_failed_and_never_stored(string grant)
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var state = await app.StartAsync(admin, ReturnTo);
        app.Openfeed.Answer(TokenPath, HttpStatusCode.OK, new JsonObject
        {
            ["access_token"] = StubOpenfeed.AccessToken, ["token_type"] = "DPoP", ["refresh_token"] = StubOpenfeed.RefreshToken, ["expires_in"] = 3600,
            ["authorization_details"] = new JsonArray(new JsonObject { ["type"] = "openfeed", ["grant_id"] = grant }),
        }.ToJsonString());

        AssertRedirect(await app.CallbackAsync(admin, state), ReturnTo + "?bankFeedError=exchange_failed");

        Assert.Empty(await app.AllConnectionsAsync());
    }

    [Fact]
    public async Task An_answer_without_a_refresh_token_is_exchange_failed()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var state = await app.StartAsync(admin, ReturnTo);
        app.Openfeed.Answer(TokenPath, HttpStatusCode.OK, new JsonObject
        {
            ["access_token"] = StubOpenfeed.AccessToken, ["token_type"] = "DPoP", ["expires_in"] = 3600,
            ["authorization_details"] = new JsonArray(new JsonObject { ["type"] = "openfeed", ["grant_id"] = StubOpenfeed.GrantId }),
        }.ToJsonString());

        AssertRedirect(await app.CallbackAsync(admin, state), ReturnTo + "?bankFeedError=exchange_failed");

        Assert.Empty(await app.AllConnectionsAsync());
    }

    [Fact]
    public async Task An_answer_without_a_grant_waits_for_consent_and_sends_the_person_to_openfeeds_consent_address()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var state = await app.StartAsync(admin, ReturnTo);
        app.Openfeed.TokenHasGrant = false;

        var response = await app.CallbackAsync(admin, state);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!;
        Assert.Equal(StubOpenfeed.Consent, location.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(location.Query);
        Assert.Equal(StubOpenfeed.AppId, query["appId"].ToString());
        var connection = Assert.Single(await app.AllConnectionsAsync());
        Assert.Equal(BankConnectionState.AwaitingConsent, connection.State);
        Assert.Null(connection.GrantId);
        Assert.NotNull(connection.ConsentHandle);
        Assert.Equal(43, connection.ConsentHandle!.Length);
        Assert.NotEqual(state, connection.ConsentHandle);
        Assert.Equal($"https://localhost/api/budgets/{Budget}/bank-feed/consent-return/{connection.ConsentHandle}", query["redirectUri"].ToString());
        Assert.Equal(StubOpenfeed.RefreshToken, app.Service<BankFeedTokens>().Unprotect(connection.RefreshTokenProtected));
        Assert.Empty(await app.AllStartsAsync());
        app.AssertNoSecretsShown();
    }

    [Fact]
    public async Task Connecting_again_with_the_same_grant_resumes_the_connection_rather_than_adding_one()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        AssertRedirect(await app.CallbackAsync(admin, await app.StartAsync(admin, ReturnTo)), ReturnTo + "?bankFeed=connected");
        var first = Assert.Single(await app.AllConnectionsAsync());
        await app.DbIn(async db =>
        {
            var row = await db.FindAsync<BankConnection>(first.Id);
            row!.SetState(BankConnectionState.ReconnectNeeded, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
        });

        AssertRedirect(await app.CallbackAsync(admin, await app.StartAsync(admin, ReturnTo)), ReturnTo + "?bankFeed=connected");

        var again = Assert.Single(await app.AllConnectionsAsync());
        Assert.Equal((first.Id, BankConnectionState.Working), (again.Id, again.State));
        Assert.True(again.Revision > first.Revision);
    }

    [Fact]
    public async Task A_member_who_is_not_an_admin_is_sent_back_with_not_admin_and_a_non_member_gets_the_unknown_budget_answer()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var state = await app.StartAsync(admin, ReturnTo);
        var memberId = await BudgetKit.AddUserAsync(app.Factory.Services, "callback.member");
        await BudgetKit.GrantAsync(app.Factory.Services, memberId, Budget);
        var member = TestHost.As(app.Client(), memberId);
        var stranger = await app.MemberAsync();

        AssertRedirect(await app.CallbackAsync(member, state), AccountsPage + "?bankFeedError=not_admin");
        var foreign = await app.CallbackAsync(stranger, state);
        var unknown = await app.CallbackAsync(admin, state, budgetId: Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(await BudgetKit.RefusalAsync(unknown), await BudgetKit.RefusalAsync(foreign));

        Assert.Empty(app.Openfeed.To(TokenPath));
        Assert.Empty(await app.AllConnectionsAsync());
    }
}
