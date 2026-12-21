using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>The connections list and Remove connection (docs/SPEC.md 4.18), and the words for each state. All values are synthetic.</summary>
public class BankFeedConnectionsTests
{
    private static readonly Guid Budget = TestHost.DefaultBudgetId;

    [Theory]
    [InlineData(BankConnectionState.AwaitingConsent, "Waiting for sharing to be agreed at openfeed.")]
    [InlineData(BankConnectionState.Working, "Working.")]
    [InlineData(BankConnectionState.ReconnectNeeded, "Reconnect needed.")]
    [InlineData(BankConnectionState.SharingStopped, "Sharing was stopped at openfeed.")]
    [InlineData(BankConnectionState.CreditsOut, "openfeed credits ran out. Top up at openfeed.")]
    public void Each_connection_state_has_the_words_of_the_refusal_table(BankConnectionState state, string words) =>
        Assert.Equal(words, BankFeedConnections.Words(state));

    [Fact]
    public void Each_link_state_has_the_words_of_the_refusal_table()
    {
        Assert.Equal("Working.", BankFeedConnections.Words(BankLinkState.Working, null));
        Assert.Equal("This account is no longer shared.", BankFeedConnections.Words(BankLinkState.NoLongerShared, null));
        var plusTen = TimeZoneInfo.CreateCustomTimeZone("Invented +10", TimeSpan.FromHours(10), "Invented +10", "Invented +10");
        Assert.Equal("Not updating since 7 December 2026, 2:04 pm.",
            BankFeedConnections.Words(BankLinkState.NotUpdating, new DateTimeOffset(2026, 12, 7, 4, 4, 0, TimeSpan.Zero), plusTen));
        Assert.Equal("Not updating since 8 December 2026, 9:30 am.",
            BankFeedConnections.Words(BankLinkState.NotUpdating, new DateTimeOffset(2026, 12, 7, 23, 30, 0, TimeSpan.Zero), plusTen));
        Assert.Equal("Not updating since 7 December 2026, 12:05 am.",
            BankFeedConnections.Words(BankLinkState.NotUpdating, new DateTimeOffset(2026, 12, 6, 14, 5, 0, TimeSpan.Zero), plusTen));
    }

    private static async Task<(Guid Connection, Guid Account)> SeedLinkedAsync(BankFeedApp app, HttpClient admin, BankConnectionState state, string grant)
    {
        var api = new TestApi(admin);
        var account = await api.CreateAccount(BudgetKit.Name("Everyday"), openingCents: 10000);
        var connectionId = Guid.Empty;
        using var signing = await app.SigningAsync();
        await app.DbIn(async db =>
        {
            var connection = new BankConnection
            {
                BudgetId = Budget, GrantId = grant, ClientId = StubOpenfeed.ClientId, DpopThumbprint = signing.DpopThumbprint, RefreshTokenProtected = "protected",
                State = state, StateSince = DateTimeOffset.UtcNow, Institutions = "Example Bank\nInvented Credit Union", CreatedAt = DateTimeOffset.UtcNow,
            };
            db.Add(connection);
            db.Add(new BankLink
            {
                BudgetId = Budget, AccountId = account, ConnectionId = connection.Id, BankAccountId = "acct-" + Guid.NewGuid().ToString("N")[..8],
                BankAccountName = "Invented Everyday", MaskedNumber = "••1234", Institution = "Example Bank", StartDate = new DateOnly(2026, 11, 1),
                LinkedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
            connectionId = connection.Id;
        });
        return (connectionId, account);
    }

    [Fact]
    public async Task The_list_gives_each_connection_its_state_words_institutions_and_linked_accounts()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var (stopped, account) = await SeedLinkedAsync(app, admin, BankConnectionState.SharingStopped, "11111111-2222-4333-8444-555555555555");
        // One connected through the flow, and one waiting for consent.
        Assert.Equal(HttpStatusCode.Redirect, (await app.CallbackAsync(admin, await app.StartAsync(admin))).StatusCode);
        app.Openfeed.TokenHasGrant = false;
        Assert.Equal(HttpStatusCode.Redirect, (await app.CallbackAsync(admin, await app.StartAsync(admin))).StatusCode);

        var response = await app.Keep(admin.GetAsync(BankFeedApp.FeedPath("/connections")));
        var list = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsArray();

        Assert.Equal(3, list.Count);
        var first = list.Single(c => (Guid)c!["id"]! == stopped)!;
        Assert.Equal(("sharingStopped", "Sharing was stopped at openfeed."), ((string?)first["state"], (string?)first["stateWords"]));
        Assert.Equal(["Example Bank", "Invented Credit Union"], first["institutions"]!.AsArray().Select(i => (string)i!));
        var link = Assert.Single(first["links"]!.AsArray())!;
        Assert.Equal(account, (Guid)link["accountId"]!);
        Assert.StartsWith("Everyday ", (string?)link["accountName"]);
        Assert.NotNull(first["since"]);
        Assert.Contains(list, c => (string?)c!["state"] == "working" && (string?)c["stateWords"] == "Working.");
        Assert.Contains(list, c => (string?)c!["state"] == "awaitingConsent" && (string?)c["stateWords"] == "Waiting for sharing to be agreed at openfeed.");
        // Nothing private: no grant id, token or handle.
        var text = list.ToJsonString();
        Assert.DoesNotContain(StubOpenfeed.GrantId, text);
        Assert.DoesNotContain("protected", text, StringComparison.OrdinalIgnoreCase);
        foreach (var c in await app.AllConnectionsAsync())
            if (c.ConsentHandle is not null) Assert.DoesNotContain(c.ConsentHandle, text);
        app.AssertNoSecretsShown();
    }

    [Fact]
    public async Task A_working_connection_made_with_other_keys_or_another_client_id_lists_as_reconnect_needed()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await app.CallbackAsync(admin, await app.StartAsync(admin))).StatusCode);

        await app.SetAppIdsAsync("app-00000000-1111-4222-8333-444444444444", StubOpenfeed.AppId);
        var list = JsonNode.Parse(await admin.GetStringAsync(BankFeedApp.FeedPath("/connections")))!.AsArray();

        Assert.Equal(("reconnectNeeded", "Reconnect needed."), ((string?)list[0]!["state"], (string?)list[0]!["stateWords"]));
        Assert.Equal(BankConnectionState.Working, Assert.Single(await app.AllConnectionsAsync()).State); // read only: nothing written
    }

    [Fact]
    public async Task A_list_read_after_the_first_unprotects_no_private_key()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await app.CallbackAsync(admin, await app.StartAsync(admin))).StatusCode);
        await admin.GetStringAsync(BankFeedApp.FeedPath("/connections"));
        app.Unprotects.Reset();

        var list = JsonNode.Parse(await admin.GetStringAsync(BankFeedApp.FeedPath("/connections")))!.AsArray();

        Assert.Equal("working", (string?)Assert.Single(list)!["state"]);
        Assert.Equal(0, app.Unprotects.Count);
    }

    [Fact]
    public async Task Removing_a_connection_deletes_it_and_its_links_and_keeps_every_transaction()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var (doomed, account) = await SeedLinkedAsync(app, admin, BankConnectionState.Working, "11111111-2222-4333-8444-555555555555");
        var (kept, _) = await SeedLinkedAsync(app, admin, BankConnectionState.Working, "66666666-7777-4888-8999-aaaaaaaaaaaa");
        int before = 0;
        await app.Db(async db => before = await db.Set<Transaction>().IgnoreQueryFilters().CountAsync(t => t.AccountId == account));

        var response = await app.Keep(admin.DeleteAsync(BankFeedApp.FeedPath($"/connections/{doomed}")));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal([kept], (await app.AllConnectionsAsync()).Select(c => c.Id));
        await app.Db(async db =>
        {
            Assert.False(await db.Set<BankLink>().IgnoreQueryFilters().AnyAsync(l => l.ConnectionId == doomed));
            Assert.True(await db.Set<BankLink>().IgnoreQueryFilters().AnyAsync(l => l.ConnectionId == kept));
            Assert.Equal(before, await db.Set<Transaction>().IgnoreQueryFilters().CountAsync(t => t.AccountId == account));
        });
        Assert.True(before > 0);

        var again = await admin.DeleteAsync(BankFeedApp.FeedPath($"/connections/{doomed}"));
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task A_member_may_not_list_or_remove_connections()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var (connection, _) = await SeedLinkedAsync(app, admin, BankConnectionState.Working, "11111111-2222-4333-8444-555555555555");
        var memberId = await BudgetKit.AddUserAsync(app.Factory.Services, "connections.member");
        await BudgetKit.GrantAsync(app.Factory.Services, memberId, Budget);
        var member = TestHost.As(app.Client(), memberId);

        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(BankFeedApp.FeedPath("/connections"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync(BankFeedApp.FeedPath($"/connections/{connection}"))).StatusCode);
        Assert.Single(await app.AllConnectionsAsync());
    }

    [Fact]
    public async Task No_token_or_code_appears_in_any_answer_address_or_log_line_through_a_whole_round_trip()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();

        // With a grant at once.
        await app.CallbackAsync(admin, await app.StartAsync(admin));
        // Through consent; the confirming refresh answers a rotated refresh token (StubOpenfeed.RotateOnRefresh), which is searched for too.
        app.Openfeed.TokenHasGrant = false;
        var waiting = await app.CallbackAsync(admin, await app.StartAsync(admin));
        app.Openfeed.TokenHasGrant = true;
        var handle = BankFeedApp.HandleIn(waiting.Headers.Location!);
        await app.ConsentReturnAsync(admin, handle, $"grantId={StubOpenfeed.GrantId}&consented=true");
        // Refusals too.
        await app.CallbackAsync(admin, await app.StartAsync(admin), iss: "https://auth.elsewhere.example");
        await app.CallbackAsync(admin, "unknown");
        await app.Keep(admin.GetAsync(BankFeedApp.FeedPath("/connections")));
        await app.Keep(admin.GetAsync("/api/bank-feed"));

        Assert.NotEmpty(app.Answers);
        app.AssertNoSecretsShown();
        foreach (var c in await app.AllConnectionsAsync())
        {
            Assert.DoesNotContain(StubOpenfeed.RefreshToken, c.RefreshTokenProtected);
            Assert.DoesNotContain(StubOpenfeed.AccessToken, c.RefreshTokenProtected);
        }
    }

    [Fact]
    public async Task Deleting_the_budget_removes_its_connections_links_and_attempts()
    {
        await using var app = BankFeedApp.Start();
        await app.SetUpConnectAsync();
        var admin = await app.AdminAsync();
        var doomed = await BudgetKit.CreateBudgetAsync(admin, "Doomed feed");
        await app.StartAsync(admin, $"/b/{doomed}/accounts", doomed);
        var account = await new TestApi(admin, doomed).CreateAccount("Doomed cash", openingCents: 100);
        await app.DbIn(async db =>
        {
            var connection = new BankConnection
            {
                BudgetId = doomed, GrantId = StubOpenfeed.GrantId, ClientId = StubOpenfeed.ClientId, DpopThumbprint = "thumb", RefreshTokenProtected = "protected",
                State = BankConnectionState.Working, StateSince = DateTimeOffset.UtcNow, CreatedAt = DateTimeOffset.UtcNow,
            };
            db.Add(connection);
            db.Add(new BankLink
            {
                BudgetId = doomed, AccountId = account, ConnectionId = connection.Id, BankAccountId = "acct-doomed", BankAccountName = "Invented",
                StartDate = new DateOnly(2026, 11, 1), LinkedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }, doomed);

        var response = await admin.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/budgets/{doomed}")
        {
            Content = JsonContent.Create(new { confirmName = "Doomed feed", currentPassword = BankFeedApp.AdminPassword }),
        });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await app.Db(async db =>
        {
            Assert.False(await db.Set<BankConnection>().IgnoreQueryFilters().AnyAsync(c => c.BudgetId == doomed));
            Assert.False(await db.Set<BankLink>().IgnoreQueryFilters().AnyAsync(l => l.BudgetId == doomed));
            Assert.False(await db.Set<BankFeedStart>().IgnoreQueryFilters().AnyAsync(s => s.BudgetId == doomed));
        });
    }
}
