using System.Net;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// The bank accounts list (docs/SPEC.md 4.18 "Bank accounts"): each working connection's accounts not yet linked in this
/// budget, read live, each live balance read on its own. All values are synthetic.
/// </summary>
public class BankFeedBankAccountsTests
{
    private static Task<HttpResponseMessage> ListAsync(BankFeedApp app, HttpClient client) =>
        app.Keep(client.PostAsync(BankFeedApp.FeedPath("/bank-accounts"), null));

    private static async Task<JsonArray> ListedAsync(BankFeedApp app)
    {
        var response = await ListAsync(app, app.Client());
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!.AsArray();
    }

    private static void Bank(BankFeedApp app, string id, string name, string institution, string? status = null)
    {
        var account = new JsonObject { ["accountId"] = id, ["displayName"] = name, ["maskedNumber"] = "xxxx" + id[^4..], ["providerName"] = institution };
        if (status is not null) account["status"] = status;
        app.Openfeed.Accounts.Add(account);
    }

    [Fact]
    public async Task A_GET_of_the_list_is_not_answered_and_sends_nothing_to_openfeed()
    {
        await using var app = BankFeedApp.Start();
        await PullKit.SeedConnectionAsync(app);
        Bank(app, "acct-open-0002", "Invented Everyday", "Example Bank");

        // A read that renews a token and spends openfeed's credits is never a GET, so a cross-site link cannot start one.
        var response = await app.Keep(app.Client().GetAsync(BankFeedApp.FeedPath("/bank-accounts")));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode); // the /api fallback: no GET is mapped
        Assert.Empty(app.Openfeed.Requests);
    }

    [Fact]
    public async Task Linked_accounts_are_left_out_and_one_failed_balance_shows_as_unavailable_without_failing_the_list()
    {
        await using var app = BankFeedApp.Start();
        var connection = await PullKit.SeedConnectionAsync(app);
        var dosh = await PullKit.AccountAsync(app);
        await PullKit.LinkAsync(app, connection, dosh, "acct-linked-0001", listed: false);
        Bank(app, "acct-linked-0001", "Invented Linked", "Example Bank");
        Bank(app, "acct-open-0002", "Invented Everyday", "Example Bank");
        Bank(app, "acct-fail-0003", "Invented Saver", "Other Example Bank", status: "CLOSED");
        app.Openfeed.Answer(PullKit.DataPath("acct-fail-0003", "balance"), HttpStatusCode.InternalServerError, StubOpenfeed.Error("server_error"));

        var listed = await ListedAsync(app);

        Assert.Equal(2, listed.Count);
        Assert.DoesNotContain(listed, a => (string?)a!["bankAccountId"] == "acct-linked-0001");
        var open = listed.Single(a => (string?)a!["bankAccountId"] == "acct-open-0002")!;
        Assert.Equal(connection, open["connectionId"]!.GetValue<Guid>());
        Assert.Equal(("Invented Everyday", "xxxx0002", "Example Bank", false), ((string?)open["name"], (string?)open["maskedNumber"], (string?)open["institution"], (bool)open["closed"]!));
        Assert.Equal((-12050L, 487950L, 500000L, false), (open["currentCents"]!.GetValue<long>(), open["availableCents"]!.GetValue<long>(),
            open["limitCents"]!.GetValue<long>(), (bool)open["balanceUnavailable"]!));
        Assert.NotNull(open["balanceReadAt"]);
        var failed = listed.Single(a => (string?)a!["bankAccountId"] == "acct-fail-0003")!;
        Assert.True((bool)failed["balanceUnavailable"]!);
        Assert.True((bool)failed["closed"]!);
        Assert.Null(failed["currentCents"]);
        // The balance of a linked account is not read for the list.
        Assert.DoesNotContain(PullKit.DataCalls(app), r => r.Uri.AbsolutePath == PullKit.DataPath("acct-linked-0001", "balance"));
        // The connection now names its banks, for the connections list.
        Assert.Equal(["Example Bank", "Other Example Bank"], (await PullKit.ConnectionAsync(app, connection))!.InstitutionList());
        app.AssertNoSecretsShown();
    }

    [Fact]
    public async Task A_connection_not_working_or_made_with_other_keys_is_left_out_with_no_request()
    {
        await using var app = BankFeedApp.Start();
        await PullKit.SeedConnectionAsync(app, BankConnectionState.ReconnectNeeded);
        await PullKit.SeedConnectionAsync(app, clientId: "app-00000000-1111-4222-8333-444444444444", grant: "11111111-2222-4333-8444-555555555555");
        Bank(app, "acct-none-0001", "Invented Everyday", "Example Bank");

        var listed = await ListedAsync(app);

        Assert.Empty(listed);
        Assert.Empty(app.Openfeed.Requests);
    }

    [Fact]
    public async Task A_connection_whose_list_is_refused_is_left_out_and_its_state_set()
    {
        await using var app = BankFeedApp.Start();
        var connection = await PullKit.SeedConnectionAsync(app);
        Bank(app, "acct-gone-0001", "Invented Everyday", "Example Bank");
        app.Openfeed.Answer("/v1/banking/accounts", HttpStatusCode.Forbidden, StubOpenfeed.Error("disclosure_grant_required"));

        var listed = await ListedAsync(app);

        Assert.Empty(listed);
        Assert.Equal(BankConnectionState.SharingStopped, (await PullKit.ConnectionAsync(app, connection))!.State);
    }

    [Fact]
    public async Task While_a_pull_holds_any_working_connection_the_list_is_409_busy_and_sends_nothing()
    {
        await using var app = BankFeedApp.Start();
        await PullKit.SeedConnectionAsync(app);
        var busy = await PullKit.SeedConnectionAsync(app, grant: "8b9c0d1e-2f3a-4b4c-95d6-e7f8a9b0c1d2");
        Bank(app, "acct-busy-0001", "Invented Everyday", "Example Bank");
        Assert.True(app.Service<BankFeedLocks>().TryEnter(busy, out var held));
        using (held)
        {
            var response = await ListAsync(app, app.Client());

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("bank_feed_busy", await BankFeedApp.Code(response));
            Assert.Equal("This bank feed is already being updated.", await BankFeedApp.Detail(response));
            Assert.Empty(app.Openfeed.Requests);
        }
        Assert.Equal(2, (await ListedAsync(app)).Count); // the stub lists the account for both grants
    }

    [Fact]
    public async Task A_rotated_refresh_token_is_saved_by_the_list()
    {
        await using var app = BankFeedApp.Start();
        var connection = await PullKit.SeedConnectionAsync(app);
        Bank(app, "acct-rot-0001", "Invented Everyday", "Example Bank");

        await ListedAsync(app);

        Assert.Equal(StubOpenfeed.RotatedRefreshToken, app.Service<BankFeedTokens>().Unprotect((await PullKit.ConnectionAsync(app, connection))!.RefreshTokenProtected));
    }

    [Fact]
    public async Task A_member_may_not_list_bank_accounts()
    {
        await using var app = BankFeedApp.Start();
        await PullKit.SeedConnectionAsync(app);
        var memberId = await Budgets.BudgetKit.AddUserAsync(app.Factory.Services, "bankaccounts.member");
        await Budgets.BudgetKit.GrantAsync(app.Factory.Services, memberId, TestHost.DefaultBudgetId);

        Assert.Equal(HttpStatusCode.Forbidden, (await ListAsync(app, TestHost.As(app.Client(), memberId))).StatusCode);
        Assert.Empty(app.Openfeed.Requests);
    }
}
