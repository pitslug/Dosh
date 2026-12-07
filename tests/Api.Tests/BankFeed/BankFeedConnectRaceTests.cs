using System.Net;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Tests.Auth;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// Races in the connect flow (docs/SPEC.md 4.18), each interleaved by hand: the other request runs inside the first one's
/// save (<see cref="OnceBeforeSave"/>), never by timing. A lost race is a redirect with its fixed code or an ordinary answer,
/// never a 500. All values are synthetic.
/// </summary>
public class BankFeedConnectRaceTests
{
    private static readonly Guid Budget = TestHost.DefaultBudgetId;
    private static readonly string TokenPath = new Uri(StubOpenfeed.TokenEndpoint).AbsolutePath;
    private static readonly string ReturnTo = $"/b/{Budget}/accounts/one";
    private static readonly string AccountsPage = $"/b/{Budget}/accounts";

    private static void AssertRedirect(HttpResponseMessage? response, string expected)
    {
        Assert.NotNull(response);
        Assert.Equal(HttpStatusCode.Redirect, response!.StatusCode);
        Assert.Equal(expected, response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Two_loads_of_one_callback_send_the_code_to_openfeed_once()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var state = await app.StartAsync(admin, ReturnTo);
        HttpResponseMessage? second = null;
        // The second load runs inside the first one's claim of the state.
        app.BeforeSave.Arm(OnceBeforeSave.DeletesAStart, async () => second = await app.CallbackAsync(admin, state));

        var first = await app.CallbackAsync(admin, state);

        Assert.True(app.BeforeSave.Ran);
        AssertRedirect(second, ReturnTo + "?bankFeed=connected");
        AssertRedirect(first, AccountsPage + "?bankFeedError=state_invalid");
        Assert.Single(app.Openfeed.To(TokenPath));
        Assert.Single(await app.AllConnectionsAsync());
        Assert.Contains("DbUpdateConcurrencyException", app.Logs.All);
        app.AssertNoSecretsShown();
    }

    [Fact]
    public async Task A_connection_removed_while_a_callback_resumes_it_is_a_redirect_with_its_code_not_an_error()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await app.CallbackAsync(admin, await app.StartAsync(admin, ReturnTo))).StatusCode);
        var connection = Assert.Single(await app.AllConnectionsAsync());
        var state = await app.StartAsync(admin, ReturnTo);
        HttpResponseMessage? removed = null;
        // Remove connection runs inside the save that would resume it with the new token.
        app.BeforeSave.Arm(db => db.ChangeTracker.Entries<BankConnection>().Any(e => e.State == EntityState.Modified),
            async () => removed = await admin.DeleteAsync(BankFeedApp.FeedPath($"/connections/{connection.Id}")));

        var response = await app.CallbackAsync(admin, state);

        Assert.True(app.BeforeSave.Ran);
        Assert.Equal(HttpStatusCode.NoContent, removed!.StatusCode);
        AssertRedirect(response, ReturnTo + "?bankFeedError=exchange_failed");
        Assert.Empty(await app.AllConnectionsAsync());
        Assert.Contains("Bank feed save lost DbUpdateConcurrencyException", app.Logs.All);
    }

    [Fact]
    public async Task Two_callbacks_that_bring_the_same_new_grant_keep_one_connection_and_the_loser_is_sent_back_exchange_failed()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var firstState = await app.StartAsync(admin, ReturnTo);
        var secondState = await app.StartAsync(admin, ReturnTo);
        HttpResponseMessage? second = null;
        // The second callback adds the same grant inside the first one's save of its new connection.
        app.BeforeSave.Arm(db => db.ChangeTracker.Entries<BankConnection>().Any(e => e.State == EntityState.Added),
            async () => second = await app.CallbackAsync(admin, secondState));

        var first = await app.CallbackAsync(admin, firstState);

        Assert.True(app.BeforeSave.Ran);
        AssertRedirect(second, ReturnTo + "?bankFeed=connected");
        AssertRedirect(first, ReturnTo + "?bankFeedError=exchange_failed");
        Assert.Single(await app.AllConnectionsAsync());
        Assert.Contains("Bank feed save lost DbUpdateException", app.Logs.All);
    }

    [Fact]
    public async Task Connect_still_starts_when_its_housekeeping_loses_a_race_for_an_expired_attempt()
    {
        var clock = new ManualClock();
        await using var app = BankFeedApp.Start(clock: clock);
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var expired = await app.StartAsync(admin, ReturnTo);
        clock.Now += BankFeedStart.Lifetime;
        HttpResponseMessage? callback = null;
        // The expired attempt's own callback removes it inside connect's save, which also removes it.
        app.BeforeSave.Arm(db => OnceBeforeSave.DeletesAStart(db) && db.ChangeTracker.Entries<BankFeedStart>().Any(e => e.State == EntityState.Added),
            async () => callback = await app.CallbackAsync(admin, expired));

        var response = await app.ConnectAsync(admin, ReturnTo);

        Assert.True(app.BeforeSave.Ran);
        AssertRedirect(callback, ReturnTo + "?bankFeedError=state_invalid");
        await BankFeedApp.Json(response);
        var start = Assert.Single(await app.AllStartsAsync());
        Assert.Equal(app.Openfeed.To(new Uri(StubOpenfeed.ParEndpoint).AbsolutePath).Last().Form["state"], start.Id);
    }
}
