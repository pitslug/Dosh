using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Account = Budgeting.Api.Accounts.Account;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// Linking a bank account to a Dosh account (docs/SPEC.md 4.18 "Link" and "Unlink"), on a new account through
/// <c>POST /accounts</c> and on an existing one through <c>PUT /accounts/{id}/bank-link</c>, against <see cref="StubOpenfeed"/>.
/// The stub's balance is a current balance of -120.50. All values are synthetic.
/// </summary>
public class BankFeedLinkTests
{
    private const string StartDate = "2026-11-01";

    private static JsonContent Body(Guid connection, string bank, string startDate = StartDate) =>
        JsonContent.Create(new { connectionId = connection, bankAccountId = bank, startDate });

    private static Task<HttpResponseMessage> PutLink(BankFeedApp app, HttpClient client, Guid account, Guid connection, string bank, string startDate = StartDate) =>
        app.Keep(client.PutAsync($"/api/budgets/{TestHost.DefaultBudgetId}/accounts/{account}/bank-link", Body(connection, bank, startDate)));

    private static Task<HttpResponseMessage> Unlink(BankFeedApp app, HttpClient client, Guid account) =>
        app.Keep(client.DeleteAsync($"/api/budgets/{TestHost.DefaultBudgetId}/accounts/{account}/bank-link"));

    private static Task<HttpResponseMessage> CreateLinked(BankFeedApp app, HttpClient client, string name, Guid connection, string bank, string group = "cash") =>
        app.Keep(client.PostAsJsonAsync($"/api/budgets/{TestHost.DefaultBudgetId}/accounts",
            new { name, group, bankLink = new { connectionId = connection, bankAccountId = bank, startDate = StartDate } }));

    private static async Task<List<Transaction>> AllRowsAsync(BankFeedApp app, Guid account)
    {
        List<Transaction> rows = [];
        await app.Db(async db => rows = await db.Set<Transaction>().IgnoreQueryFilters().AsNoTracking().Where(t => t.AccountId == account).ToListAsync());
        return rows;
    }

    private static async Task<List<BankLink>> LinksAsync(BankFeedApp app, Guid account)
    {
        List<BankLink> rows = [];
        await app.Db(async db => rows = await db.Set<BankLink>().IgnoreQueryFilters().AsNoTracking().Where(l => l.AccountId == account).ToListAsync());
        return rows;
    }

    private static async Task<bool> AccountNamedAsync(BankFeedApp app, string name)
    {
        var found = false;
        await app.Db(async db => found = await db.Set<Account>().IgnoreQueryFilters().AnyAsync(a => a.Name == name));
        return found;
    }

    [Fact]
    public async Task A_new_account_its_link_its_rows_and_its_starting_balance_land_in_one_save_and_its_balance_is_the_banks()
    {
        await using var app = BankFeedApp.Start();
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-new-1");
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("tx-1", "acct-new-1", "-12.34"), StubOpenfeed.Transaction("tx-2", "acct-new-1", "-5.00")]);
        (int Accounts, int Links, int Rows, int Connections)? inOneSave = null;
        app.BeforeSave.Arm(db =>
        {
            if (!db.ChangeTracker.Entries<Account>().Any(e => e.State == EntityState.Added)) return false;
            inOneSave = (db.ChangeTracker.Entries<Account>().Count(e => e.State == EntityState.Added),
                db.ChangeTracker.Entries<BankLink>().Count(e => e.State == EntityState.Added),
                db.ChangeTracker.Entries<Transaction>().Count(e => e.State == EntityState.Added),
                db.ChangeTracker.Entries<BankConnection>().Count(e => e.State == EntityState.Modified));
            return true;
        }, () => Task.CompletedTask);

        var account = await BankFeedApp.Json(await CreateLinked(app, app.Client(), BudgetKit.Name("Fed"), connection, "acct-new-1"));

        Assert.Equal((1, 1, 3, 1), inOneSave);
        var id = account["id"]!.GetValue<Guid>();
        Assert.Equal(-12050, account["balanceCents"]!.GetValue<long>());
        var rows = await AllRowsAsync(app, id);
        var start = Assert.Single(rows, r => r.IsStartingBalance);
        Assert.Equal(new DateOnly(2026, 10, 31), start.Date);
        Assert.Equal(-12050 - (-1234 - 500), start.AmountCents);
        Assert.Equal(2, rows.Count(r => r.ImportId is not null && r.NeedsApproval && r.State == TransactionState.Uncleared));
        var link = Assert.Single(await LinksAsync(app, id));
        Assert.Equal((BankLinkState.Working, new DateOnly(2026, 11, 2), -12050L), (link.State, link.NewestPostedDate, link.BankCurrentCents));
        Assert.NotNull(link.LastPullAt);
        Assert.Equal(new DateOnly(2026, 11, 1), link.StartDate);
        Assert.Equal("working", (string?)account["bankFeed"]!["state"]);
        app.AssertNoSecretsShown();
        Assert.DoesNotContain("acct-new-1", app.Logs.All);
    }

    [Fact]
    public async Task An_existing_account_with_rows_gets_no_starting_balance_and_the_answer_is_the_link_view()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-old-1");
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("tx-1", "acct-old-1")]);

        var view = await BankFeedApp.Json(await PutLink(app, app.Client(), account, connection, "acct-old-1"));

        Assert.Equal(("working", "Working.", false), ((string?)view["state"], (string?)view["words"], (bool)view["stopped"]!));
        Assert.Equal(-12050, view["bank"]!["currentCents"]!.GetValue<long>());
        var rows = await AllRowsAsync(app, account);
        Assert.Single(rows, r => r.IsStartingBalance); // the one the account was made with
        Assert.Single(rows, r => r.ImportId is not null);
    }

    [Fact]
    public async Task More_history_than_one_read_can_bring_asks_for_a_later_start_date_and_saves_nothing()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-long-1");
        for (var i = 0; i <= OpenfeedClient.MaxPages; i++) app.Openfeed.TransactionPages.Add([]);

        var response = await PutLink(app, app.Client(), account, connection, "acct-long-1");

        Assert.Equal((HttpStatusCode.Conflict, BankLinking.TooMuchHistoryCode, BankLinking.TooMuchHistoryText),
            (response.StatusCode, await BankFeedApp.Code(response), await BankFeedApp.Detail(response)));
        Assert.Empty(await LinksAsync(app, account));
    }

    [Fact]
    public async Task Unlinking_keeps_the_rows_and_linking_again_writes_no_second_starting_balance()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await api.CreateAccount(BudgetKit.Name("Empty")); // no opening figure: no rows at all
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-re-1");
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("tx-1", "acct-re-1")]);

        await BankFeedApp.Json(await PutLink(app, app.Client(), account, connection, "acct-re-1"));
        Assert.Single(await AllRowsAsync(app, account), r => r.IsStartingBalance);

        var unlinked = await Unlink(app, app.Client(), account);
        Assert.Equal(HttpStatusCode.NoContent, unlinked.StatusCode);
        Assert.Empty(await LinksAsync(app, account));
        Assert.Equal(2, (await AllRowsAsync(app, account)).Count);

        await BankFeedApp.Json(await PutLink(app, app.Client(), account, connection, "acct-re-1"));

        var rows = await AllRowsAsync(app, account);
        Assert.Single(rows, r => r.IsStartingBalance);
        Assert.Single(rows, r => r.ImportId is not null);
        Assert.Single(await LinksAsync(app, account));
        Assert.Equal(-12050, (await api.Account(account)).Cents("balanceCents"));
    }

    [Fact]
    public async Task Unlinking_and_linking_the_same_pair_again_with_an_earlier_start_date_brings_in_the_older_rows()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await api.CreateAccount(BudgetKit.Name("Relinked"));
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-re-2");
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("tx-1", "acct-re-2")]);
        await BankFeedApp.Json(await PutLink(app, app.Client(), account, connection, "acct-re-2"));
        Assert.Equal(HttpStatusCode.NoContent, (await Unlink(app, app.Client(), account)).StatusCode);
        var older = StubOpenfeed.Transaction("tx-0", "acct-re-2", "-20.00");
        older["postedDateTime"] = "2026-10-15T03:04:05Z";
        app.Openfeed.TransactionPages.Clear();
        app.Openfeed.TransactionPages.Add([older, StubOpenfeed.Transaction("tx-1", "acct-re-2")]);

        var view = await BankFeedApp.Json(await PutLink(app, app.Client(), account, connection, "acct-re-2", "2026-10-01"));

        Assert.Equal("2026-10-01", (string?)view["startDate"]);
        Assert.Contains(PullKit.DataCalls(app), r => r.Uri.PathAndQuery.Contains("/transactions?oldestDate=2026-10-01", StringComparison.Ordinal));
        var rows = await AllRowsAsync(app, account);
        Assert.Single(rows, r => r.ImportId == FeedRows.ImportIdFor("acct-re-2", "tx-0"));
        Assert.Single(rows, r => r.ImportId == FeedRows.ImportIdFor("acct-re-2", "tx-1"));
        // The account holds transactions, so Link writes no second starting balance and leaves the first where it was:
        // the older row changes the balance (SPEC 4.18 "Unlink": linking again resumes; "Move the start date earlier" keeps it).
        Assert.Single(rows, r => r.IsStartingBalance && r.Date == new DateOnly(2026, 10, 31));
        Assert.Equal(-12050 - 2000, (await api.Account(account)).Cents("balanceCents"));
    }

    [Fact]
    public async Task A_posted_date_past_today_is_stored_as_today_so_the_next_pull_window_is_not_in_the_future()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-future-1");
        var future = StubOpenfeed.Transaction("tx-future", "acct-future-1");
        future["postedDateTime"] = "2027-01-15T01:00:00Z";
        app.Openfeed.TransactionPages.Add([future]);

        await BankFeedApp.Json(await PutLink(app, app.Client(), account, connection, "acct-future-1"));

        Assert.Equal(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.Local).DateTime),
            Assert.Single(await LinksAsync(app, account)).NewestPostedDate);
    }

    [Fact]
    public async Task Unlinking_an_account_with_no_bank_feed_is_404()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        Assert.Equal(HttpStatusCode.NotFound, (await Unlink(app, app.Client(), account)).StatusCode);
    }

    [Fact]
    public async Task A_tracking_account_cannot_take_a_bank_feed()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await api.CreateAccount(BudgetKit.Name("House"), "tracking", 100000, trackingKind: "property");
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-kind-1");
        var before = app.Openfeed.Requests.Count;

        var response = await PutLink(app, app.Client(), account, connection, "acct-kind-1");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bank_feed_account_kind", await BankFeedApp.Code(response));
        Assert.Equal("Only cash accounts, cards and loans can take a bank feed.", await BankFeedApp.Detail(response));
        Assert.Equal(before, app.Openfeed.Requests.Count);
    }

    [Fact]
    public async Task A_new_loan_with_a_bank_link_is_refused_before_anything_is_sent_and_nothing_is_saved()
    {
        await using var app = BankFeedApp.Start();
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-kind-2");
        var name = BudgetKit.Name("New loan");

        var response = await CreateLinked(app, app.Client(), name, connection, "acct-kind-2", group: "loan");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bank_feed_account_kind", await BankFeedApp.Code(response));
        Assert.Equal("Add the loan first, then connect its bank account.", await BankFeedApp.Detail(response));
        Assert.Empty(app.Openfeed.Requests);
        Assert.False(await AccountNamedAsync(app, name));
    }

    [Fact]
    public async Task A_closed_account_cannot_take_a_bank_feed()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await api.CreateAccount(BudgetKit.Name("Closed"));
        await api.Ok(api.Post($"/api/accounts/{account}/close", null));
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-closed-1");

        var response = await PutLink(app, app.Client(), account, connection, "acct-closed-1");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bank_feed_account_kind", await BankFeedApp.Code(response));
        Assert.Empty(await LinksAsync(app, account));
    }

    [Fact]
    public async Task The_same_dosh_account_or_the_same_bank_account_cannot_be_linked_twice()
    {
        await using var app = BankFeedApp.Start();
        var first = await PullKit.AccountAsync(app);
        var second = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-twice-1");
        PullKit.List(app, "acct-twice-2");
        await BankFeedApp.Json(await PutLink(app, app.Client(), first, connection, "acct-twice-1"));

        var sameAccount = await PutLink(app, app.Client(), first, connection, "acct-twice-2");
        var sameBank = await PutLink(app, app.Client(), second, connection, "acct-twice-1");

        Assert.Equal(HttpStatusCode.Conflict, sameAccount.StatusCode);
        Assert.Equal("bank_feed_already_linked", await BankFeedApp.Code(sameAccount));
        Assert.Equal(HttpStatusCode.Conflict, sameBank.StatusCode);
        Assert.Equal("bank_feed_already_linked", await BankFeedApp.Code(sameBank));
        Assert.Empty(await LinksAsync(app, second));
    }

    [Theory]
    [InlineData("acct-not-listed")]
    [InlineData("bad id/../x")]
    public async Task A_bank_account_not_listed_for_the_grant_is_refused_and_never_put_in_a_request_path(string bank)
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-listed-1");

        var response = await PutLink(app, app.Client(), account, connection, bank);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bank_feed_account_unavailable", await BankFeedApp.Code(response));
        Assert.DoesNotContain(PullKit.DataCalls(app), r => r.Uri.AbsolutePath.StartsWith("/v1/banking/accounts/", StringComparison.Ordinal));
        Assert.Empty(await LinksAsync(app, account));
    }

    [Fact]
    public async Task A_connection_of_another_budget_is_refused_as_unavailable()
    {
        await using var app = BankFeedApp.Start();
        var other = await BudgetKit.CreateBudgetAsync(app.Client(), BudgetKit.Name("Other"));
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app, budgetId: other);
        PullKit.List(app, "acct-other-1");

        var response = await PutLink(app, app.Client(), account, connection, "acct-other-1");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bank_feed_account_unavailable", await BankFeedApp.Code(response));
        Assert.Empty(app.Openfeed.Requests);
    }

    [Fact]
    public async Task A_new_account_without_a_current_balance_is_refused_and_nothing_is_saved()
    {
        await using var app = BankFeedApp.Start();
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-nobal-1");
        app.Openfeed.Answer(PullKit.DataPath("acct-nobal-1", "balance"), HttpStatusCode.Forbidden, StubOpenfeed.Error("balance_unavailable"));
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("tx-1", "acct-nobal-1")]);
        var name = BudgetKit.Name("No balance");

        var response = await CreateLinked(app, app.Client(), name, connection, "acct-nobal-1");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bank_feed_no_balance", await BankFeedApp.Code(response));
        Assert.Equal("The bank did not give a current balance for this account. Try again later, or create the account without a bank feed.",
            await BankFeedApp.Detail(response));
        Assert.False(await AccountNamedAsync(app, name));
        Assert.Empty(await PullKit.RowsAsync(app, Guid.Empty));
    }

    [Theory]
    [InlineData("1899-12-31")]
    [InlineData("1900-01-01")] // its starting balance would be dated before the first date the app accepts
    [InlineData("3000-01-01")]
    public async Task A_start_date_outside_the_dates_the_app_accepts_is_400(string startDate)
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-date-1");

        var response = await PutLink(app, app.Client(), account, connection, "acct-date-1", startDate);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(app.Openfeed.Requests);
    }

    [Fact]
    public async Task While_a_pull_of_the_connection_runs_linking_is_409_busy_and_sends_nothing()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-busy-1");
        Assert.True(app.Service<BankFeedLocks>().TryEnter(connection, out var held));
        using (held)
        {
            var response = await PutLink(app, app.Client(), account, connection, "acct-busy-1");

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("bank_feed_busy", await BankFeedApp.Code(response));
            Assert.Empty(app.Openfeed.Requests);
        }
    }

    [Fact]
    public async Task A_refused_renewal_moves_the_connection_to_reconnect_needed_as_a_pull_would()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-renew-1");
        app.Openfeed.Answer(new Uri(StubOpenfeed.TokenEndpoint).AbsolutePath, HttpStatusCode.BadRequest,
            System.Text.Json.Nodes.JsonNode.Parse("{\"error\":\"invalid_grant\"}")!.ToJsonString());

        var response = await PutLink(app, app.Client(), account, connection, "acct-renew-1");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bank_feed_account_unavailable", await BankFeedApp.Code(response));
        Assert.Equal(BankConnectionState.ReconnectNeeded, (await PullKit.ConnectionAsync(app, connection))!.State);
        Assert.Empty(PullKit.DataCalls(app));
    }

    [Fact]
    public async Task A_rotated_refresh_token_is_kept_even_when_the_link_is_then_refused()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        // Nothing listed: the link is refused after the renewal.

        var response = await PutLink(app, app.Client(), account, connection, "acct-rot-1");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(StubOpenfeed.RotatedRefreshToken, app.Service<BankFeedTokens>().Unprotect((await PullKit.ConnectionAsync(app, connection))!.RefreshTokenProtected));
    }

    [Fact]
    public async Task A_remove_while_a_link_holds_the_connection_is_409_busy_and_the_link_is_saved()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-race-link-1");
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("tx-1", "acct-race-link-1")]);
        HttpResponseMessage? removed = null;
        app.BeforeSave.Arm(db => db.ChangeTracker.Entries<BankLink>().Any(e => e.State == EntityState.Added),
            async () => removed = await app.Client().DeleteAsync(BankFeedApp.FeedPath($"/connections/{connection}")));

        var response = await PutLink(app, app.Client(), account, connection, "acct-race-link-1");

        Assert.True(app.BeforeSave.Ran);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, removed!.StatusCode);
        Assert.Equal("bank_feed_busy", await BankFeedApp.Code(removed));
        Assert.NotNull(await PullKit.ConnectionAsync(app, connection));
        Assert.Single(await LinksAsync(app, account));
        Assert.Single(await PullKit.RowsAsync(app, account));
    }

    [Fact]
    public async Task A_link_while_a_remove_holds_the_connection_is_409_busy_and_the_remove_goes_through()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-race-link-2");
        HttpResponseMessage? linked = null;
        app.BeforeSave.Arm(db => db.ChangeTracker.Entries<BankConnection>().Any(e => e.State == EntityState.Deleted),
            async () => linked = await PutLink(app, app.Client(), account, connection, "acct-race-link-2"));

        var removed = await app.Client().DeleteAsync(BankFeedApp.FeedPath($"/connections/{connection}"));

        Assert.True(app.BeforeSave.Ran);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, linked!.StatusCode);
        Assert.Equal("bank_feed_busy", await BankFeedApp.Code(linked));
        Assert.Null(await PullKit.ConnectionAsync(app, connection));
        Assert.Empty(await LinksAsync(app, account));
        Assert.Empty(app.Openfeed.Requests);
    }

    [Fact]
    public async Task Unlinking_while_a_pull_holds_the_connection_is_409_busy_and_keeps_the_link()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, "acct-unlink-busy-1");
        Assert.True(app.Service<BankFeedLocks>().TryEnter(connection, out var held));
        using (held)
        {
            var response = await Unlink(app, app.Client(), account);

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("bank_feed_busy", await BankFeedApp.Code(response));
        }
        Assert.Single(await LinksAsync(app, account));
    }

    [Fact]
    public async Task A_start_date_after_today_is_400()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-tomorrow-1");
        var tomorrow = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.Local).DateTime).AddDays(1);

        var response = await PutLink(app, app.Client(), account, connection, "acct-tomorrow-1", tomorrow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bank_feed_start_invalid", await BankFeedApp.Code(response));
        Assert.Equal("The start date cannot be after today.", await BankFeedApp.Detail(response));
        Assert.Empty(app.Openfeed.Requests);
    }

    [Fact]
    public async Task A_new_card_owing_money_has_the_banks_negative_balance()
    {
        await using var app = BankFeedApp.Start();
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-card-1");
        Balance(app, "acct-card-1", "-845.20");
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("tx-1", "acct-card-1", "-45.20")]);

        var account = await BankFeedApp.Json(await CreateLinked(app, app.Client(), BudgetKit.Name("Card"), connection, "acct-card-1", group: "credit"));

        Assert.Equal("credit", (string?)account["group"]);
        Assert.Equal(-84520, account["balanceCents"]!.GetValue<long>());
        Assert.Equal(-80000, Assert.Single(await AllRowsAsync(app, account["id"]!.GetValue<Guid>()), r => r.IsStartingBalance).AmountCents);
    }

    [Fact]
    public async Task The_same_bank_account_through_two_connections_at_once_is_linked_once_and_the_other_is_409_already_linked()
    {
        await using var app = BankFeedApp.Start();
        var first = await PullKit.AccountAsync(app);
        var second = await PullKit.AccountAsync(app);
        var one = await PullKit.SeedConnectionAsync(app);
        var two = await PullKit.SeedConnectionAsync(app, grant: "7a8b9c0d-1e2f-4a3b-84c5-d6e7f8a9b0c1");
        PullKit.List(app, "acct-shared-1");
        HttpResponseMessage? inner = null;
        // Each holds its own connection's lock; only the one-link-per-bank-account index stops one of them. The other link
        // runs inside this one's rotated-token save, after this one's checks and before its own transaction opens (the test
        // host shares one sqlite connection, so it cannot run inside that transaction).
        app.BeforeSave.Arm(db => db.ChangeTracker.Entries<BankConnection>().Any(e => e.State == EntityState.Modified),
            async () => inner = await PutLink(app, app.Client(), second, two, "acct-shared-1"));

        var outer = await PutLink(app, app.Client(), first, one, "acct-shared-1");

        Assert.True(app.BeforeSave.Ran);
        Assert.True(inner!.IsSuccessStatusCode, await inner.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, outer.StatusCode);
        Assert.Equal("bank_feed_already_linked", await BankFeedApp.Code(outer));
        Assert.Empty(await LinksAsync(app, first));
    }

    [Fact]
    public async Task A_kind_change_landing_while_the_bank_is_read_refuses_the_link_and_the_link_saves_in_a_serialisable_transaction()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await api.CreateAccount(BudgetKit.Name("Changing"));
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-kind-race-1");
        // The rotated token's save happens while the bank is read, before anything of the link is staged.
        app.BeforeSave.Arm(db => db.ChangeTracker.Entries<BankConnection>().Any(e => e.State == EntityState.Modified),
            async () => await api.Ok(api.Patch($"/api/accounts/{account}", new { group = "tracking", trackingKind = "other" })));

        var response = await PutLink(app, app.Client(), account, connection, "acct-kind-race-1");

        Assert.True(app.BeforeSave.Ran);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bank_feed_account_kind", await BankFeedApp.Code(response));
        Assert.Empty(await LinksAsync(app, account));

        // A link that goes through asks for a serialisable transaction around its stage and save.
        var other = await PullKit.AccountAsync(app);
        PullKit.List(app, "acct-kind-race-2");
        app.Transactions.Clear();
        await BankFeedApp.Json(await PutLink(app, app.Client(), other, connection, "acct-kind-race-2"));
        Assert.Contains(System.Data.IsolationLevel.Serializable, app.Transactions.Seen);
    }

    [Fact]
    public async Task An_existing_account_with_no_transactions_and_no_bank_balance_is_409_without_the_create_words()
    {
        await using var app = BankFeedApp.Start();
        var account = await new TestApi(app.Client()).CreateAccount(BudgetKit.Name("Empty"));
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-empty-nobal-1");
        app.Openfeed.Answer(PullKit.DataPath("acct-empty-nobal-1", "balance"), HttpStatusCode.Forbidden, StubOpenfeed.Error("balance_unavailable"));

        var response = await PutLink(app, app.Client(), account, connection, "acct-empty-nobal-1");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bank_feed_no_balance", await BankFeedApp.Code(response));
        Assert.Equal("The bank did not give a current balance for this account. Try again later.", await BankFeedApp.Detail(response));
        Assert.Empty(await LinksAsync(app, account));
        Assert.Empty(await AllRowsAsync(app, account));
    }

    [Fact]
    public async Task A_starting_balance_of_zero_writes_no_row()
    {
        await using var app = BankFeedApp.Start();
        var account = await new TestApi(app.Client()).CreateAccount(BudgetKit.Name("Zero"));
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-zero-1");
        Balance(app, "acct-zero-1", "-12.34");
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("tx-1", "acct-zero-1", "-12.34")]);

        await BankFeedApp.Json(await PutLink(app, app.Client(), account, connection, "acct-zero-1"));

        var rows = await AllRowsAsync(app, account);
        Assert.DoesNotContain(rows, r => r.IsStartingBalance);
        Assert.Single(rows);
    }

    [Fact]
    public async Task A_new_account_with_a_bank_link_and_an_opening_figure_is_400()
    {
        await using var app = BankFeedApp.Start();
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-opening-1");
        var name = BudgetKit.Name("Opening");

        var response = await app.Keep(app.Client().PostAsJsonAsync($"/api/budgets/{TestHost.DefaultBudgetId}/accounts",
            new { name, group = "cash", openingCents = 500, bankLink = new { connectionId = connection, bankAccountId = "acct-opening-1", startDate = StartDate } }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(await AccountNamedAsync(app, name));
        Assert.Empty(app.Openfeed.Requests);
    }

    [Fact]
    public async Task An_account_that_gains_a_row_while_the_bank_is_read_gets_no_starting_balance()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await api.CreateAccount(BudgetKit.Name("Gaining"));
        var category = await api.Spending();
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-gain-1");
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("tx-1", "acct-gain-1")]);
        app.BeforeSave.Arm(db => db.ChangeTracker.Entries<BankConnection>().Any(e => e.State == EntityState.Modified),
            async () => await api.CreateTransaction(new { accountId = account, date = "2026-11-03", amountCents = -100, payeeName = "Typed Shop", categoryId = category }));

        await BankFeedApp.Json(await PutLink(app, app.Client(), account, connection, "acct-gain-1"));

        Assert.True(app.BeforeSave.Ran);
        var rows = await AllRowsAsync(app, account);
        Assert.DoesNotContain(rows, r => r.IsStartingBalance);
        Assert.Equal(2, rows.Count);
    }

    [Fact]
    public async Task A_starting_balance_beyond_the_amounts_the_app_accepts_is_refused_and_nothing_is_saved()
    {
        await using var app = BankFeedApp.Start();
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-huge-1");
        Balance(app, "acct-huge-1", "9999999999.99");
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("tx-1", "acct-huge-1", "-5.00")]);
        var name = BudgetKit.Name("Huge");

        var response = await CreateLinked(app, app.Client(), name, connection, "acct-huge-1");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bank_feed_account_unavailable", await BankFeedApp.Code(response));
        Assert.False(await AccountNamedAsync(app, name));
    }

    private static void Balance(BankFeedApp app, string bank, string current) =>
        app.Openfeed.Answer(PullKit.DataPath(bank, "balance"), HttpStatusCode.OK, new System.Text.Json.Nodes.JsonObject
        {
            ["version"] = "V1",
            ["data"] = new System.Text.Json.Nodes.JsonObject { ["accountId"] = bank, ["currentBalance"] = current, ["currency"] = "AUD" },
        }.ToJsonString());

    [Fact]
    public async Task Two_links_of_one_account_through_two_connections_at_once_save_one_and_the_other_is_409_already_linked()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var first = await PullKit.SeedConnectionAsync(app);
        var second = await PullKit.SeedConnectionAsync(app, grant: "6f7a8b9c-0d1e-4f2a-b3c4-d5e6f7a8b9c0");
        PullKit.List(app, "acct-two-1");
        PullKit.List(app, "acct-two-2");
        HttpResponseMessage? inner = null;
        // Each holds its own connection's lock, so only the database's one-link-per-account index can stop one of them. The
        // other link runs inside this one's rotated-token save, after this one's checks and before its transaction opens.
        app.BeforeSave.Arm(db => db.ChangeTracker.Entries<BankConnection>().Any(e => e.State == EntityState.Modified),
            async () => inner = await PutLink(app, app.Client(), account, second, "acct-two-2"));

        var outer = await PutLink(app, app.Client(), account, first, "acct-two-1");

        Assert.True(app.BeforeSave.Ran);
        Assert.True(inner!.IsSuccessStatusCode, await inner.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, outer.StatusCode);
        Assert.Equal("bank_feed_already_linked", await BankFeedApp.Code(outer));
        Assert.Equal(second, Assert.Single(await LinksAsync(app, account)).ConnectionId);
    }

    [Fact]
    public async Task A_member_cannot_link_or_unlink_or_create_a_linked_account()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-member-1");
        var memberId = await BudgetKit.AddUserAsync(app.Factory.Services, "link.member");
        await BudgetKit.GrantAsync(app.Factory.Services, memberId, TestHost.DefaultBudgetId);
        var member = TestHost.As(app.Client(), memberId);
        var name = BudgetKit.Name("Member made");

        Assert.Equal(HttpStatusCode.Forbidden, (await PutLink(app, member, account, connection, "acct-member-1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Unlink(app, member, account)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CreateLinked(app, member, name, connection, "acct-member-1")).StatusCode);
        Assert.False(await AccountNamedAsync(app, name));
        Assert.Empty(app.Openfeed.Requests);
    }

    [Fact]
    public async Task A_linked_accounts_kind_cannot_change()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await api.CreateAccount(BudgetKit.Name("Kind"));
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, "acct-kind-3");

        var response = await api.Patch($"/api/accounts/{account}", new { group = "credit" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bank_feed_account_kind", await BankFeedApp.Code(response));
        Assert.Equal("cash", (await api.Account(account)).Str("group"));
    }
}
