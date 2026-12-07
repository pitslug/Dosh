using System.Net;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Budgeting.Api.Undo;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// Pulling posted transactions (docs/SPEC.md 4.18 "Pulling" and "When openfeed refuses"), against <see cref="StubOpenfeed"/>
/// with a seeded working connection and link. All values are synthetic.
/// </summary>
public class BankFeedPullTests
{
    private const string Bank = "acct-pull-1";

    private static JsonObject Pending(string id) { var t = StubOpenfeed.Transaction(id); t["status"] = "PENDING"; return t; }

    private static JsonObject Dated(string id, string posted, string amount = "-12.34", string merchant = "Invented Shop")
    {
        var t = StubOpenfeed.Transaction(id, amount: amount);
        t["postedDateTime"] = posted;
        t["merchantName"] = merchant;
        return t;
    }

    [Fact]
    public async Task New_rows_arrive_uncleared_waiting_for_approval_with_the_payees_last_category_and_a_second_pull_adds_nothing()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var category = await api.Spending();
        // The payee's last category comes from a row typed by hand.
        await api.CreateTransaction(new { accountId = account, date = "2026-11-01", amountCents = -100, payeeName = "Invented Shop", categoryId = category });
        var connection = await PullKit.SeedConnectionAsync(app);
        var link = await PullKit.LinkAsync(app, connection, account, Bank);
        var before = new JsonObject[] { Dated("tx-old", "2026-10-30T01:00:00Z") };
        app.Openfeed.TransactionPages.Add([Dated("tx-1", "2026-11-02T01:00:00Z"), Dated("tx-2", "2026-11-03T01:00:00Z", "-5.00", "Invented Bakery"), Pending("tx-p"), .. before]);

        var first = await PullKit.PullAsync(app, connection);

        var rows = await PullKit.RowsAsync(app, account);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal(TransactionState.Uncleared, r.State);
            Assert.True(r.NeedsApproval);
        });
        var shop = rows.Single(r => r.AmountCents == -1234);
        Assert.Equal(category, shop.CategoryId);
        Assert.Equal("INVENTED SHOP 0001", shop.Memo);
        Assert.Equal(new DateOnly(2026, 11, 2), shop.Date);
        Assert.Null(rows.Single(r => r.AmountCents == -500).CategoryId);
        var counts = first.Links[link];
        Assert.Equal((2, 0, 1, 1), (counts.Created, counts.AlreadyIn, counts.Pending, counts.BeforeStart));
        var stored = await PullKit.LinkRowAsync(app, link);
        Assert.Equal(new DateOnly(2026, 11, 3), stored.NewestPostedDate);
        Assert.NotNull(stored.LastPullAt);

        var second = await PullKit.PullAsync(app, connection);

        Assert.Equal(2, (await PullKit.RowsAsync(app, account)).Count);
        Assert.Equal((0, 2), (second.Links[link].Created, second.Links[link].AlreadyIn));
        // Nothing private in the log: no token, amount, payee, memo or bank account id.
        foreach (var secret in new[] { StubOpenfeed.RefreshToken, StubOpenfeed.RotatedRefreshToken, StubOpenfeed.AccessToken, Bank, "Invented Shop",
                     "Invented Bakery", "INVENTED SHOP", "12.34", "5.00", StubOpenfeed.BodyMarker, StubOpenfeed.GrantId })
            Assert.DoesNotContain(secret, app.Logs.All);
        Assert.Contains(link.ToString(), app.Logs.All);
    }

    [Fact]
    public async Task A_row_the_person_deleted_stays_deleted()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        var link = await PullKit.LinkAsync(app, connection, account, Bank);
        app.Openfeed.TransactionPages.Add([Dated("tx-1", "2026-11-02T01:00:00Z")]);
        await PullKit.PullAsync(app, connection);
        var row = Assert.Single(await PullKit.RowsAsync(app, account));
        await api.Ok(api.Delete($"/api/transactions/{row.Id}"));

        var again = await PullKit.PullAsync(app, connection);

        Assert.Empty(await PullKit.RowsAsync(app, account));
        Assert.Equal((0, 1), (again.Links[link].Created, again.Links[link].PreviouslyDeleted));
    }

    [Theory]
    [InlineData(null, "2026-11-01")]
    [InlineData("2026-11-05", "2026-11-01")]
    [InlineData("2026-11-15", "2026-11-01")]
    [InlineData("2026-11-16", "2026-11-02")]
    [InlineData("2026-11-20", "2026-11-06")]
    public async Task The_window_starts_14_days_before_the_newest_posted_date_and_never_before_the_start_date(string? newest, string oldest)
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank, newest is null ? null : DateOnly.Parse(newest, System.Globalization.CultureInfo.InvariantCulture));

        await PullKit.PullAsync(app, connection);

        var call = Assert.Single(PullKit.DataCalls(app), r => r.Uri.AbsolutePath == PullKit.DataPath(Bank, "transactions"));
        Assert.Equal(oldest, QueryHelpers.ParseQuery(call.Uri.Query)["oldestDate"].ToString());
    }

    [Fact]
    public async Task A_rotated_refresh_token_is_saved_before_the_first_data_call()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        // The first data call fails in a way nothing in the pull expects, so nothing after it runs: what is stored then is
        // what was stored before it.
        var dataCalls = 0;
        app.Openfeed.Intercept = uri =>
        {
            if (uri.GetLeftPart(UriPartial.Authority) != StubOpenfeed.Api) return null;
            dataCalls++;
            throw new InvalidOperationException("Synthetic failure.");
        };

        await Assert.ThrowsAnyAsync<Exception>(() => PullKit.PullAsync(app, connection));

        Assert.Equal(1, dataCalls);
        Assert.Equal(StubOpenfeed.RotatedRefreshToken, app.Service<BankFeedTokens>().Unprotect((await PullKit.ConnectionAsync(app, connection))!.RefreshTokenProtected));
    }

    [Fact]
    public async Task One_links_failure_leaves_another_links_rows_saved()
    {
        await using var app = BankFeedApp.Start();
        var first = await PullKit.AccountAsync(app);
        var second = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, first, "acct-first", linkedAt: DateTimeOffset.UtcNow.AddDays(-2));
        await PullKit.LinkAsync(app, connection, second, "acct-second", linkedAt: DateTimeOffset.UtcNow.AddDays(-1));
        app.Openfeed.TransactionPages.Add([Dated("tx-1", "2026-11-02T01:00:00Z")]);
        // The second link's read fails in a way nothing in the pull expects: the pull stops there.
        app.Openfeed.Intercept = uri => uri.AbsolutePath == PullKit.DataPath("acct-second", "transactions")
            ? throw new InvalidOperationException("Synthetic failure.")
            : null;

        await Assert.ThrowsAnyAsync<Exception>(() => PullKit.PullAsync(app, connection));

        Assert.Single(await PullKit.RowsAsync(app, first));
        Assert.Empty(await PullKit.RowsAsync(app, second));
    }

    public static TheoryData<string, string, int, string, string> Refusals => new()
    {
        // what answers, path, status, the body's code (empty: no body), the state and words the link view then shows
        { "token", "", 401, "reconnectNeeded", "Reconnect needed." },
        { "transactions", "disclosure_grant_required", 403, "sharingStopped", "Sharing was stopped at openfeed." },
        { "balance", "disclosure_grant_required", 403, "sharingStopped", "Sharing was stopped at openfeed." },
        { "accounts", "disclosure_grant_required", 403, "sharingStopped", "Sharing was stopped at openfeed." },
        { "token", "disclosure_grant_required", 403, "sharingStopped", "Sharing was stopped at openfeed." },
        { "transactions", "credit_exhausted", 402, "creditsOut", "openfeed credits ran out. Top up at openfeed." },
        { "token", "credit_exhausted", 402, "creditsOut", "openfeed credits ran out. Top up at openfeed." },
        { "transactions", "account_not_shared", 403, "noLongerShared", "This account is no longer shared." },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task Each_refusal_sets_its_state_and_words(string where, string code, int status, string state, string words)
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        var path = where switch
        {
            "token" => new Uri(StubOpenfeed.TokenEndpoint).AbsolutePath,
            "accounts" => "/v1/banking/accounts",
            _ => PullKit.DataPath(Bank, where),
        };
        app.Openfeed.Answer(path, (HttpStatusCode)status, code.Length == 0 ? StubOpenfeed.Error("invalid_token") : StubOpenfeed.Error(code));

        var view = await BankFeedApp.Json(await PullKit.SyncAsync(app, app.Client(), account));

        Assert.Equal((state, words, true), ((string?)view["state"], (string?)view["words"], (bool)view["stopped"]!));
        app.AssertNoSecretsShown();
    }

    [Fact]
    public async Task An_account_no_longer_listed_for_the_grant_is_no_longer_shared_and_is_not_read()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        var link = await PullKit.LinkAsync(app, connection, account, Bank, listed: false);
        PullKit.List(app, "acct-someone-else");

        await PullKit.PullAsync(app, connection);

        Assert.Equal(BankLinkState.NoLongerShared, (await PullKit.LinkRowAsync(app, link)).State);
        Assert.DoesNotContain(PullKit.DataCalls(app), r => r.Uri.AbsolutePath.StartsWith(PullKit.DataPath(Bank, ""), StringComparison.Ordinal));
        Assert.Equal(BankConnectionState.Working, (await PullKit.ConnectionAsync(app, connection))!.State);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "")]
    [InlineData(HttpStatusCode.TooManyRequests, "{}")]
    [InlineData(HttpStatusCode.BadGateway, "{}")]
    public async Task Temporary_trouble_sets_the_trouble_time_and_leaves_the_link_working(HttpStatusCode status, string body)
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        var link = await PullKit.LinkAsync(app, connection, account, Bank);
        app.Openfeed.Answer(PullKit.DataPath(Bank, "transactions"), status, body);

        var view = await BankFeedApp.Json(await PullKit.SyncAsync(app, app.Client(), account));

        var stored = (await PullKit.ConnectionAsync(app, connection))!;
        Assert.NotNull(stored.TroubleSince);
        Assert.Equal(BankConnectionState.Working, stored.State);
        Assert.Equal(BankLinkState.Working, (await PullKit.LinkRowAsync(app, link)).State);
        Assert.Equal(("working", false), ((string?)view["state"], (bool)view["stopped"]!));
    }

    [Fact]
    public async Task No_answer_at_all_is_temporary_trouble()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        app.Openfeed.Throw = new HttpRequestException("Synthetic connection failure.");

        await PullKit.PullAsync(app, connection);

        var stored = (await PullKit.ConnectionAsync(app, connection))!;
        Assert.NotNull(stored.TroubleSince);
        Assert.Equal(BankConnectionState.Working, stored.State);
    }

    [Fact]
    public async Task Trouble_for_24_hours_shows_not_updating_since_it_began()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var began = DateTimeOffset.UtcNow.AddHours(-25);
        began = began.AddTicks(-(began.Ticks % TimeSpan.TicksPerSecond));
        var connection = await PullKit.SeedConnectionAsync(app, troubleSince: began);
        var link = await PullKit.LinkAsync(app, connection, account, Bank);
        app.Openfeed.Answer(PullKit.DataPath(Bank, "transactions"), HttpStatusCode.ServiceUnavailable, "{}");

        var view = await BankFeedApp.Json(await PullKit.SyncAsync(app, app.Client(), account));

        Assert.Equal(BankLinkState.NotUpdating, (await PullKit.LinkRowAsync(app, link)).State);
        Assert.Equal(began, (await PullKit.ConnectionAsync(app, connection))!.TroubleSince);
        Assert.Equal("notUpdating", (string?)view["state"]);
        Assert.Equal(BankFeedConnections.Words(BankLinkState.NotUpdating, began, TimeProvider.System.LocalTimeZone), (string?)view["words"]);
        Assert.StartsWith("Not updating since ", (string?)view["words"]);
        Assert.True((bool)view["stopped"]!);
    }

    [Fact]
    public async Task Trouble_on_the_refresh_for_24_hours_shows_every_link_not_updating()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app, troubleSince: DateTimeOffset.UtcNow.AddHours(-30));
        var link = await PullKit.LinkAsync(app, connection, account, Bank);
        app.Openfeed.Answer(new Uri(StubOpenfeed.TokenEndpoint).AbsolutePath, HttpStatusCode.InternalServerError, "{}");

        await PullKit.PullAsync(app, connection);

        Assert.Equal(BankLinkState.NotUpdating, (await PullKit.LinkRowAsync(app, link)).State);
        Assert.Empty(PullKit.DataCalls(app));
    }

    [Fact]
    public async Task A_successful_pull_clears_the_trouble_and_puts_working_back()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app, BankConnectionState.CreditsOut, troubleSince: DateTimeOffset.UtcNow.AddHours(-30));
        var link = await PullKit.LinkAsync(app, connection, account, Bank, state: BankLinkState.NotUpdating);

        var view = await BankFeedApp.Json(await PullKit.SyncAsync(app, app.Client(), account));

        var stored = (await PullKit.ConnectionAsync(app, connection))!;
        Assert.Equal((BankConnectionState.Working, (DateTimeOffset?)null), (stored.State, stored.TroubleSince));
        Assert.Equal(BankLinkState.Working, (await PullKit.LinkRowAsync(app, link)).State);
        Assert.Equal(("working", "Working.", false), ((string?)view["state"], (string?)view["words"], (bool)view["stopped"]!));
        Assert.NotNull(view["lastSyncAt"]);
    }

    [Fact]
    public async Task A_revoked_grant_stops_every_remaining_call_and_keeps_the_rows()
    {
        await using var app = BankFeedApp.Start();
        var first = await PullKit.AccountAsync(app);
        var second = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, first, "acct-first", linkedAt: DateTimeOffset.UtcNow.AddDays(-2));
        await PullKit.LinkAsync(app, connection, second, "acct-second", linkedAt: DateTimeOffset.UtcNow.AddDays(-1));
        app.Openfeed.TransactionPages.Add([Dated("tx-1", "2026-11-02T01:00:00Z")]);
        await PullKit.PullAsync(app, connection);
        Assert.Single(await PullKit.RowsAsync(app, first));
        while (app.Openfeed.Requests.TryDequeue(out _)) { }
        app.Openfeed.Answer(PullKit.DataPath("acct-first", "balance"), HttpStatusCode.Forbidden, StubOpenfeed.Error("disclosure_grant_required"));

        await PullKit.PullAsync(app, connection);

        Assert.Equal(BankConnectionState.SharingStopped, (await PullKit.ConnectionAsync(app, connection))!.State);
        var last = PullKit.DataCalls(app).Last();
        Assert.Equal(PullKit.DataPath("acct-first", "balance"), last.Uri.AbsolutePath);
        Assert.Single(await PullKit.RowsAsync(app, first));
        Assert.Single(await PullKit.RowsAsync(app, second));

        // A stopped connection is not called again until it is reconnected.
        while (app.Openfeed.Requests.TryDequeue(out _)) { }
        await PullKit.PullAsync(app, connection);
        Assert.Empty(app.Openfeed.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_connection_made_with_another_client_id_or_dpop_key_needs_a_reconnect_without_a_request(bool otherClient)
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = otherClient
            ? await PullKit.SeedConnectionAsync(app, clientId: "app-00000000-1111-4222-8333-444444444444")
            : await PullKit.SeedConnectionAsync(app, thumbprint: "another-thumbprint");
        await PullKit.LinkAsync(app, connection, account, Bank);

        var view = await BankFeedApp.Json(await PullKit.SyncAsync(app, app.Client(), account));

        Assert.Empty(app.Openfeed.Requests);
        Assert.Equal(("reconnectNeeded", "Reconnect needed.", true), ((string?)view["state"], (string?)view["words"], (bool)view["stopped"]!));
    }

    [Fact]
    public async Task A_closed_dosh_account_is_not_pulled()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await new TestApi(app.Client()).CreateAccount(BudgetKit.Name("Closing"));
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        await api.Ok(api.Post($"/api/accounts/{account}/close", null));
        app.Openfeed.TransactionPages.Add([Dated("tx-1", "2026-11-02T01:00:00Z")]);

        await PullKit.PullAsync(app, connection);

        Assert.Empty(await PullKit.RowsAsync(app, account));
        Assert.DoesNotContain(PullKit.DataCalls(app), r => r.Uri.AbsolutePath.StartsWith(PullKit.DataPath(Bank, ""), StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_connection_waiting_for_consent_over_an_hour_is_removed_by_the_pull_and_a_newer_one_is_left()
    {
        await using var app = BankFeedApp.Start();
        var stale = await PullKit.SeedConnectionAsync(app, BankConnectionState.AwaitingConsent, stateSince: DateTimeOffset.UtcNow.AddMinutes(-61));
        var fresh = await PullKit.SeedConnectionAsync(app, BankConnectionState.AwaitingConsent, stateSince: DateTimeOffset.UtcNow.AddMinutes(-5));

        await PullKit.PullAsync(app, stale);
        await PullKit.PullAsync(app, fresh);

        Assert.Null(await PullKit.ConnectionAsync(app, stale));
        Assert.NotNull(await PullKit.ConnectionAsync(app, fresh));
        Assert.Empty(app.Openfeed.Requests);
    }

    [Fact]
    public async Task The_balance_read_is_kept_and_a_failed_one_is_unavailable_while_the_rows_still_land()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        var link = await PullKit.LinkAsync(app, connection, account, Bank);
        app.Openfeed.TransactionPages.Add([Dated("tx-1", "2026-11-02T01:00:00Z")]);

        var view = await BankFeedApp.Json(await PullKit.SyncAsync(app, app.Client(), account));

        var stored = await PullKit.LinkRowAsync(app, link);
        Assert.Equal((-12050L, 487950L, 500000L, false), (stored.BankCurrentCents, stored.BankAvailableCents, stored.BankLimitCents, stored.BalanceUnavailable));
        Assert.NotNull(stored.BalanceReadAt);
        Assert.Equal(-12050, (long)view["bank"]!["currentCents"]!);
        Assert.Equal(487950, (long)view["bank"]!["availableCents"]!);
        Assert.Equal(500000, (long)view["bank"]!["limitCents"]!);
        Assert.False((bool)view["bank"]!["unavailable"]!);

        app.Openfeed.TransactionPages[0].Add(Dated("tx-2", "2026-11-04T01:00:00Z"));
        app.Openfeed.Answer(PullKit.DataPath(Bank, "balance"), HttpStatusCode.Forbidden, StubOpenfeed.Error("balance_unavailable"));
        view = await BankFeedApp.Json(await PullKit.SyncAsync(app, app.Client(), account));

        stored = await PullKit.LinkRowAsync(app, link);
        Assert.True(stored.BalanceUnavailable);
        Assert.Equal(((long?)null, (long?)null, (long?)null), (stored.BankCurrentCents, stored.BankAvailableCents, stored.BankLimitCents));
        Assert.True((bool)view["bank"]!["unavailable"]!);
        Assert.Equal(2, (await PullKit.RowsAsync(app, account)).Count);
        Assert.Equal(BankConnectionState.Working, (await PullKit.ConnectionAsync(app, connection))!.State);
        Assert.Null((await PullKit.ConnectionAsync(app, connection))!.TroubleSince);
    }

    [Fact]
    public async Task A_balance_figure_that_cannot_be_read_is_not_kept()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        var link = await PullKit.LinkAsync(app, connection, account, Bank);
        app.Openfeed.Answer(PullKit.DataPath(Bank, "balance"), HttpStatusCode.OK, new JsonObject
        {
            ["data"] = new JsonObject { ["currentBalance"] = "1e3", ["availableBalance"] = "20.10", ["creditLimit"] = "99999999999999", ["currency"] = "AUD" },
        }.ToJsonString());

        await PullKit.PullAsync(app, connection);

        var stored = await PullKit.LinkRowAsync(app, link);
        Assert.Equal(((long?)null, (long?)2010, (long?)null, false), (stored.BankCurrentCents, stored.BankAvailableCents, stored.BankLimitCents, stored.BalanceUnavailable));
    }

    [Fact]
    public async Task A_pull_records_no_undo_step()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        app.Openfeed.TransactionPages.Add([Dated("tx-1", "2026-11-02T01:00:00Z")]);
        var steps = 0;
        await app.Db(async db => steps = await db.Set<UndoStep>().IgnoreQueryFilters().CountAsync());

        await PullKit.PullAsync(app, connection);

        Assert.Single(await PullKit.RowsAsync(app, account));
        await app.Db(async db => Assert.Equal(steps, await db.Set<UndoStep>().IgnoreQueryFilters().CountAsync()));
    }

    [Fact]
    public async Task Sync_now_is_busy_while_a_pull_of_the_connection_runs()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        Assert.True(app.Service<BankFeedLocks>().TryEnter(connection, out var held));

        HttpResponseMessage response;
        using (held) response = await PullKit.SyncAsync(app, app.Client(), account);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bank_feed_busy", await BankFeedApp.Code(response));
        Assert.Equal("This bank feed is already being updated.", await BankFeedApp.Detail(response));
        Assert.Empty(app.Openfeed.Requests);
        // Once it is let go, Sync now runs.
        Assert.Equal(HttpStatusCode.OK, (await PullKit.SyncAsync(app, app.Client(), account)).StatusCode);
    }

    [Fact]
    public async Task Sync_now_answers_404_for_an_account_with_no_feed_and_403_for_a_member()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var unlinked = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        var member = await app.MemberAsync();
        // The member can see the budget.
        await BudgetKit.GrantAsync(app.Factory.Services, Guid.Parse(member.DefaultRequestHeaders.GetValues(TestHost.UserHeader).Single()), TestHost.DefaultBudgetId);

        var none = await PullKit.SyncAsync(app, app.Client(), unlinked);
        var unknown = await PullKit.SyncAsync(app, app.Client(), Guid.NewGuid());
        var refused = await PullKit.SyncAsync(app, member, account);

        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        Assert.Equal(await BudgetKit.RefusalAsync(none), await BudgetKit.RefusalAsync(unknown));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Empty(app.Openfeed.Requests);
    }
}
