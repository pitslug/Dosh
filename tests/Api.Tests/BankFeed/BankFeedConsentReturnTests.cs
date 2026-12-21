using System.Net;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Tests.Auth;
using Budgeting.Api.Tests.Budgets;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// The consent return (docs/SPEC.md 4.18): <c>consented=true</c> with a <c>grantId</c> refreshes once and saves the
/// connection working only when the refreshed answer carries that grant; anything else is <c>declined</c>. All values are synthetic.
/// </summary>
public class BankFeedConsentReturnTests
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

    /// <summary>Connects through to the consent address and returns the handle; the stub then answers with a grant again.</summary>
    private static async Task<string> AwaitConsentAsync(BankFeedApp app, HttpClient admin)
    {
        var state = await app.StartAsync(admin, ReturnTo);
        app.Openfeed.TokenHasGrant = false;
        var response = await app.CallbackAsync(admin, state);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        app.Openfeed.TokenHasGrant = true;
        return BankFeedApp.HandleIn(response.Headers.Location!);
    }

    [Fact]
    public async Task Consent_with_the_grant_the_refresh_confirms_makes_the_connection_working()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var handle = await AwaitConsentAsync(app, admin);
        var waiting = Assert.Single(await app.AllConnectionsAsync());

        AssertRedirect(await app.ConsentReturnAsync(admin, handle, $"grantId={StubOpenfeed.GrantId}&consented=true"), ReturnTo + "?bankFeed=connected");

        var refresh = app.Openfeed.To(TokenPath).Last();
        Assert.Equal(("refresh_token", StubOpenfeed.RefreshToken), (refresh.Form["grant_type"], refresh.Form["refresh_token"]));
        var connection = Assert.Single(await app.AllConnectionsAsync());
        Assert.Equal((waiting.Id, BankConnectionState.Working, StubOpenfeed.GrantId), (connection.Id, connection.State, connection.GrantId));
        Assert.Null(connection.ConsentHandle);
        Assert.Null(connection.ConsentReturnTo);
        Assert.True(connection.Revision > waiting.Revision);
        // The refresh rotated the token: the new one is kept, the old one is gone.
        Assert.Equal(StubOpenfeed.RotatedRefreshToken, app.Service<BankFeedTokens>().Unprotect(connection.RefreshTokenProtected));
        // The handle is spent: a reload goes back to the page with no refusal code.
        AssertRedirect(await app.ConsentReturnAsync(admin, handle, $"grantId={StubOpenfeed.GrantId}&consented=true"), AccountsPage);
        app.AssertNoSecretsShown();
    }

    [Fact]
    public async Task A_request_cancelled_while_the_refresh_runs_still_saves_the_rotated_refresh_token()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var handle = await AwaitConsentAsync(app, admin);
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Openfeed.RefreshHold = hold;
        using var cancel = new CancellationTokenSource();

        var returning = admin.GetAsync(BankFeedApp.FeedPath("/consent-return/" + handle + "?grantId=" + StubOpenfeed.GrantId + "&consented=true"), cancel.Token);
        try
        {
            await app.Openfeed.RefreshReached.Task.WaitAsync(TimeSpan.FromSeconds(30));
            cancel.Cancel();
            // The server sees the request aborted while openfeed is still answering.
            await app.RequestAborted.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally
        {
            hold.TrySetResult();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => returning);

        var saved = await app.ConnectionSavedAsync(c => c.State == BankConnectionState.Working);
        Assert.Equal(StubOpenfeed.RotatedRefreshToken, app.Service<BankFeedTokens>().Unprotect(saved.RefreshTokenProtected));
    }

    [Fact]
    public async Task Two_loads_of_one_consent_return_refresh_once_and_the_loser_removes_nothing()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var handle = await AwaitConsentAsync(app, admin);
        var refreshes = app.Openfeed.To(TokenPath).Count();
        HttpResponseMessage? second = null;
        // The second load runs inside the first one's claim, after both have read the waiting connection.
        app.BeforeSave.Arm(db => db.ChangeTracker.Entries<BankConnection>().Any(e => e.State == Microsoft.EntityFrameworkCore.EntityState.Modified),
            async () => second = await app.ConsentReturnAsync(admin, handle, $"grantId={StubOpenfeed.GrantId}&consented=true"));

        var first = await app.ConsentReturnAsync(admin, handle, $"grantId={StubOpenfeed.GrantId}&consented=true");

        Assert.True(app.BeforeSave.Ran);
        AssertRedirect(second!, ReturnTo + "?bankFeed=connected");
        // The loser sends nothing and removes nothing: it goes back to the page, where the winner's connection shows.
        AssertRedirect(first, ReturnTo);
        Assert.Equal(refreshes + 1, app.Openfeed.To(TokenPath).Count());
        var connection = Assert.Single(await app.AllConnectionsAsync());
        Assert.Equal(BankConnectionState.Working, connection.State);
        Assert.Contains("Bank feed save lost DbUpdateConcurrencyException", app.Logs.All);
    }

    [Fact]
    public async Task A_second_load_while_the_first_is_refreshing_sends_nothing_and_removes_nothing()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var handle = await AwaitConsentAsync(app, admin);
        var refreshes = app.Openfeed.To(TokenPath).Count();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Openfeed.RefreshHold = hold;

        var firstTask = app.ConsentReturnAsync(admin, handle, $"grantId={StubOpenfeed.GrantId}&consented=true");
        HttpResponseMessage second;
        try
        {
            await app.Openfeed.RefreshReached.Task.WaitAsync(TimeSpan.FromSeconds(30));
            // Only the first refresh is held: a second one, if sent, would answer at once.
            app.Openfeed.RefreshHold = null;
            second = await app.ConsentReturnAsync(admin, handle, $"grantId={StubOpenfeed.GrantId}&consented=true");
        }
        finally
        {
            hold.TrySetResult();
        }
        var first = await firstTask;

        // The claim was made before the refresh: the second load finds no waiting connection, touches nothing, and says
        // nothing false: no refusal code, since the first load is still connecting.
        AssertRedirect(second, AccountsPage);
        AssertRedirect(first, ReturnTo + "?bankFeed=connected");
        Assert.Equal(refreshes + 1, app.Openfeed.To(TokenPath).Count());
        Assert.Equal(BankConnectionState.Working, Assert.Single(await app.AllConnectionsAsync()).State);
    }

    [Fact]
    public async Task A_refresh_openfeed_does_not_answer_leaves_the_connection_waiting_with_the_same_handle_so_it_can_be_tried_again()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var handle = await AwaitConsentAsync(app, admin);
        var waiting = Assert.Single(await app.AllConnectionsAsync());
        app.Openfeed.Answer(TokenPath, HttpStatusCode.ServiceUnavailable);

        AssertRedirect(await app.ConsentReturnAsync(admin, handle, $"grantId={StubOpenfeed.GrantId}&consented=true"), ReturnTo + "?bankFeedError=exchange_failed");

        var kept = Assert.Single(await app.AllConnectionsAsync());
        Assert.Equal((waiting.Id, BankConnectionState.AwaitingConsent, handle, waiting.StateSince, waiting.RefreshTokenProtected),
            (kept.Id, kept.State, kept.ConsentHandle, kept.StateSince, kept.RefreshTokenProtected));

        // The same address, loaded again, finishes it.
        AssertRedirect(await app.ConsentReturnAsync(admin, handle, $"grantId={StubOpenfeed.GrantId}&consented=true"), ReturnTo + "?bankFeed=connected");
        Assert.Equal(BankConnectionState.Working, Assert.Single(await app.AllConnectionsAsync()).State);
    }

    [Fact]
    public async Task A_refresh_token_openfeed_no_longer_accepts_asks_to_connect_again_rather_than_saying_declined()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var handle = await AwaitConsentAsync(app, admin);
        // As after a refresh whose answer was lost while openfeed rotated the token.
        app.Openfeed.Answer(TokenPath, HttpStatusCode.BadRequest, "{\"error\":\"invalid_grant\"}");

        AssertRedirect(await app.ConsentReturnAsync(admin, handle, $"grantId={StubOpenfeed.GrantId}&consented=true"),
            ReturnTo + "?bankFeedError=reconnect_needed");
        Assert.Empty(await app.AllConnectionsAsync());
    }

    [Fact]
    public async Task A_refresh_that_does_not_carry_the_grant_named_is_declined()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var handle = await AwaitConsentAsync(app, admin);

        // The refresh answers with another grant.
        AssertRedirect(await app.ConsentReturnAsync(admin, handle, "grantId=0a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d&consented=true"),
            ReturnTo + "?bankFeedError=declined");
        Assert.DoesNotContain((await app.AllConnectionsAsync()), c => c.State == BankConnectionState.Working);

        // The refresh answers with none.
        var second = await AwaitConsentAsync(app, admin);
        app.Openfeed.TokenHasGrant = false;
        AssertRedirect(await app.ConsentReturnAsync(admin, second, $"grantId={StubOpenfeed.GrantId}&consented=true"), ReturnTo + "?bankFeedError=declined");
        Assert.DoesNotContain((await app.AllConnectionsAsync()), c => c.State == BankConnectionState.Working);
    }

    [Theory]
    [InlineData("consented=false&reason=user_cancelled")]
    [InlineData("consented=true")]
    [InlineData("grantId=not-a-grant&consented=true")]
    [InlineData("grantId=5e6f7a8b-9c0d-4e1f-a2b3-c4d5e6f7a8b9")]
    public async Task Consent_not_given_or_without_a_good_grant_is_declined_without_asking_openfeed(string query)
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var handle = await AwaitConsentAsync(app, admin);
        var asked = app.Openfeed.To(TokenPath).Count();

        AssertRedirect(await app.ConsentReturnAsync(admin, handle, query), ReturnTo + "?bankFeedError=declined");

        Assert.Equal(asked, app.Openfeed.To(TokenPath).Count());
        Assert.Empty(await app.AllConnectionsAsync());
    }

    [Fact]
    public async Task An_unknown_handle_goes_to_the_accounts_page_with_no_refusal_and_sends_nothing()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();

        AssertRedirect(await app.ConsentReturnAsync(admin, "no-such-handle", $"grantId={StubOpenfeed.GrantId}&consented=true"), AccountsPage);
        Assert.Empty(app.Openfeed.Requests);
    }

    [Fact]
    public async Task Another_admin_cannot_finish_someone_elses_consent()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var handle = await AwaitConsentAsync(app, admin);
        var other = TestHost.As(app.Client(), await BudgetKit.AddUserAsync(app.Factory.Services, "consent.other", isAdmin: true));

        AssertRedirect(await app.ConsentReturnAsync(other, handle, $"grantId={StubOpenfeed.GrantId}&consented=true"), AccountsPage + "?bankFeedError=declined");
        Assert.Equal(BankConnectionState.AwaitingConsent, Assert.Single(await app.AllConnectionsAsync()).State);
    }

    [Fact]
    public async Task A_member_who_is_not_an_admin_gets_not_admin()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var handle = await AwaitConsentAsync(app, admin);
        var memberId = await BudgetKit.AddUserAsync(app.Factory.Services, "consent.member");
        await BudgetKit.GrantAsync(app.Factory.Services, memberId, Budget);

        AssertRedirect(await app.ConsentReturnAsync(TestHost.As(app.Client(), memberId), handle, $"grantId={StubOpenfeed.GrantId}&consented=true"),
            AccountsPage + "?bankFeedError=not_admin");
        Assert.Equal(BankConnectionState.AwaitingConsent, Assert.Single(await app.AllConnectionsAsync()).State);
    }

    [Fact]
    public async Task A_connection_left_waiting_for_consent_for_an_hour_is_removed_by_the_next_connect_in_that_budget()
    {
        var clock = new ManualClock();
        await using var app = BankFeedApp.Start(clock: clock);
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var other = await BudgetKit.CreateBudgetAsync(admin, BudgetKit.Name("Other"));
        var stale = await AwaitConsentAsync(app, admin);
        // One waiting in another budget, which this budget's connect must not touch.
        var otherState = await app.StartAsync(admin, $"/b/{other}/accounts", other);
        app.Openfeed.TokenHasGrant = false;
        Assert.Equal(HttpStatusCode.Redirect, (await app.CallbackAsync(admin, otherState, budgetId: other)).StatusCode);
        app.Openfeed.TokenHasGrant = true;

        clock.Now += TimeSpan.FromMinutes(59);
        await app.StartAsync(admin, ReturnTo);
        Assert.Equal(2, (await app.AllConnectionsAsync()).Count);

        clock.Now += TimeSpan.FromMinutes(1);
        await app.StartAsync(admin, ReturnTo);
        var left = Assert.Single(await app.AllConnectionsAsync());
        Assert.Equal(other, left.BudgetId);
        AssertRedirect(await app.ConsentReturnAsync(admin, stale, $"grantId={StubOpenfeed.GrantId}&consented=true"), AccountsPage);
    }

    [Fact]
    public async Task Consent_returning_after_an_hour_is_declined_and_the_waiting_connection_removed_without_a_connect_first()
    {
        var clock = new ManualClock();
        await using var app = BankFeedApp.Start(clock: clock);
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var handle = await AwaitConsentAsync(app, admin);
        var asked = app.Openfeed.To(TokenPath).Count();

        clock.Now += BankFeedConnectEndpoints.ConsentWait;
        AssertRedirect(await app.ConsentReturnAsync(admin, handle, $"grantId={StubOpenfeed.GrantId}&consented=true"), ReturnTo + "?bankFeedError=declined");

        Assert.Empty(await app.AllConnectionsAsync());
        Assert.Equal(asked, app.Openfeed.To(TokenPath).Count());
    }

    [Fact]
    public async Task No_log_line_at_any_level_carries_a_consent_handle()
    {
        await using var app = BankFeedApp.Start(settings: ("LOG_LEVEL", "trace"));
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var handle = await AwaitConsentAsync(app, admin);
        var stored = Assert.Single(await app.AllConnectionsAsync()).ConsentHandle!;
        Assert.Equal(stored, handle);

        AssertRedirect(await app.ConsentReturnAsync(admin, handle, "consented=false&reason=user_cancelled"), ReturnTo + "?bankFeedError=declined");
        AssertRedirect(await app.ConsentReturnAsync(admin, handle, "consented=false"), AccountsPage);

        Assert.Contains("/bank-feed/consent-return/***", app.Logs.All);
        Assert.DoesNotContain(handle, app.Logs.All);
        app.AssertNoSecretsShown();
    }
}
