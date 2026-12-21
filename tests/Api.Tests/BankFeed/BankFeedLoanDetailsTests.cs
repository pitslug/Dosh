using System.Net;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Tests.Budgets;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// Fill in from bank (docs/SPEC.md 4.25): <c>POST /accounts/{id}/bank-link/loan</c> against <see cref="StubOpenfeed"/>. All names
/// and figures are invented.
/// </summary>
public class BankFeedLoanDetailsTests
{
    private const string Bank = "acct-details-1";
    private const string DetailPath = "/v1/banking/accounts/" + Bank;
    private const string AccountNumber = "998877665";
    private const string Bsb = "901234";

    private static Task<HttpResponseMessage> Get(BankFeedApp app, Guid account, HttpClient? client = null) =>
        app.Keep((client ?? app.Client()).PostAsync($"/api/budgets/{TestHost.DefaultBudgetId}/accounts/{account}/bank-link/loan", null));

    private static async Task<(Guid Loan, Guid Connection)> LinkedLoanAsync(BankFeedApp app)
    {
        var loan = await new TestApi(app.Client()).CreateAccount(BudgetKit.Name("Invented Loan"), "loan", -500000,
            loan: new { rateBasisPoints = 600, repaymentCents = 80000, frequency = "monthly", nextDue = "2026-12-21" });
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, loan, Bank);
        return (loan, connection);
    }

    /// <summary>The bank's account detail, the full account number included, once.</summary>
    private static void Detail(BankFeedApp app, JsonObject? loan, params (string Rate, string? Type)[] rates)
    {
        var data = new JsonObject
        {
            ["accountId"] = Bank, ["displayName"] = "Invented Home Loan", ["maskedNumber"] = "xxxx7665", ["bsb"] = Bsb, ["accountNumber"] = AccountNumber,
            ["productName"] = "Invented Product",
        };
        if (loan is not null) data["loan"] = loan;
        if (rates.Length > 0)
        {
            data["lendingRates"] = new JsonArray(rates.Select(r =>
            {
                var rate = new JsonObject { ["rate"] = r.Rate };
                if (r.Type is not null) rate["rateType"] = r.Type;
                return (JsonNode)rate;
            }).ToArray());
        }
        app.Openfeed.Answer(DetailPath, HttpStatusCode.OK, new JsonObject { ["version"] = "V1", ["data"] = data }.ToJsonString());
    }

    private static JsonObject Loan(string? amount = "2980.00", string? currency = null, string? frequency = "P1M", string? next = "2026-12-21")
    {
        var loan = new JsonObject();
        if (amount is not null) loan["minInstalmentAmount"] = amount;
        if (currency is not null) loan["minInstalmentCurrency"] = currency;
        if (frequency is not null) loan["repaymentFrequency"] = frequency;
        if (next is not null) loan["nextInstalmentDate"] = next;
        return loan;
    }

    private static (int Rate, string? Kind)[] Rates(JsonObject answer) =>
        answer["rates"]!.AsArray().Select(r => (r!["rateBasisPoints"]!.GetValue<int>(), (string?)r["kind"])).ToArray();

    [Fact]
    public async Task Every_figure_the_bank_gives_comes_back_and_nothing_else_of_its_answer()
    {
        await using var app = BankFeedApp.Start();
        var (loan, connection) = await LinkedLoanAsync(app);
        Detail(app, Loan(), ("5.24", "VARIABLE"), ("0.0450", "FIXED"));

        var answer = await BankFeedApp.Json(await Get(app, loan));

        Assert.Equal(["rates", "minRepaymentCents", "frequency", "nextRepayment"], answer.Select(p => p.Key));
        Assert.Equal([(524, "variable"), (450, "fixed")], Rates(answer));
        Assert.Equal((298000L, "monthly", "2026-12-21"), (answer["minRepaymentCents"]!.GetValue<long>(), (string?)answer["frequency"], (string?)answer["nextRepayment"]));
        foreach (var secret in new[] { AccountNumber, Bsb, "xxxx7665", "Invented Product" })
        {
            Assert.DoesNotContain(app.Answers, a => a.Contains(secret, StringComparison.Ordinal));
            Assert.DoesNotContain(secret, app.Logs.All);
        }
        Assert.DoesNotContain(Bank, app.Logs.All);
        app.AssertNoSecretsShown();
        // Nothing but the token is stored: the rotated one is kept.
        var stored = await PullKit.ConnectionAsync(app, connection);
        Assert.Equal(StubOpenfeed.RotatedRefreshToken, app.Service<BankFeedTokens>().Unprotect(stored!.RefreshTokenProtected));
        Assert.Equal(600, (await new TestApi(app.Client()).Account(loan)).GetProperty("loan").GetProperty("rateBasisPoints").GetInt32());
        // The list, then the one account: no transactions and no balance.
        Assert.Equal(["/v1/banking/accounts", DetailPath], PullKit.DataCalls(app).Select(r => r.Uri.AbsolutePath));
    }

    [Fact]
    public async Task A_bank_that_gives_nothing_answers_every_figure_missing()
    {
        await using var app = BankFeedApp.Start();
        var (loan, _) = await LinkedLoanAsync(app);
        Detail(app, null);

        var answer = await BankFeedApp.Json(await Get(app, loan));

        Assert.Empty(Rates(answer));
        Assert.Null(answer["minRepaymentCents"]);
        Assert.Null(answer["frequency"]);
        Assert.Null(answer["nextRepayment"]);
    }

    [Fact]
    public async Task A_rate_is_read_as_a_percentage_or_below_one_half_as_a_fraction_rounded_half_up()
    {
        await using var app = BankFeedApp.Start();
        var (loan, _) = await LinkedLoanAsync(app);
        foreach (var (text, basisPoints) in new (string, int?)[]
        {
            ("5.24", 524), ("5", 500), ("5.2", 520), ("5.245", 525), ("5.2449", 524), ("5.995", 600), ("0.5", 50), ("100", 10000),
            ("0.0450", 450), ("0.045", 450), ("0.04505", 451), ("0.045049", 450), ("0.4999", 4999), ("0", 0), ("005.24", 524), ("0.99999", 100),
            ("100.01", null), ("100.004", 10000), ("100.005", null), ("99999999999999999999", null), ("-5", null), ("5%", null), ("", null), ("5.", null), (".05", null), ("5e0", null), ("5,24", null), (" 5", null),
        })
        {
            Detail(app, null, (text, "VARIABLE"));
            var rates = Rates(await BankFeedApp.Json(await Get(app, loan)));
            Assert.True(rates.SequenceEqual(basisPoints is { } bp ? [(bp, "variable")] : Array.Empty<(int, string?)>()), $"{text}: {string.Join(", ", rates)}");
        }
    }

    [Fact]
    public async Task At_most_four_rates_come_back_duplicates_dropped_in_the_order_given()
    {
        await using var app = BankFeedApp.Start();
        var (loan, _) = await LinkedLoanAsync(app);
        Detail(app, null, ("5.24", "VARIABLE"), ("nonsense", "FIXED"), ("0.0524", "variable"), ("5.24", "FIXED"), ("4.10", "FLOATING"), ("3.90", null), ("6.00", "FIXED"));

        Assert.Equal([(524, "variable"), (524, "fixed"), (410, null), (390, null)], Rates(await BankFeedApp.Json(await Get(app, loan))));
    }

    [Fact]
    public async Task What_cannot_be_read_is_left_out_on_its_own()
    {
        await using var app = BankFeedApp.Start();
        var (loan, _) = await LinkedLoanAsync(app);
        async Task<(long?, string?, string?)> Read(JsonObject details)
        {
            Detail(app, details);
            var a = await BankFeedApp.Json(await Get(app, loan));
            return (a["minRepaymentCents"]?.GetValue<long>(), (string?)a["frequency"], (string?)a["nextRepayment"]);
        }

        Assert.Equal((null, "weekly", "2026-12-21"), await Read(Loan(currency: "USD", frequency: "P7D")));
        Assert.Equal((298000L, "weekly", null), await Read(Loan(currency: "AUD", frequency: "P1W", next: "21/12/2026")));
        Assert.Equal((null, "fortnightly", null), await Read(Loan(amount: "2980.005", frequency: "P14D", next: "3000-01-01")));
        Assert.Equal((null, "fortnightly", null), await Read(Loan(amount: null, frequency: "P2W", next: "2026-02-30")));
        Assert.Equal((null, null, "2026-12-21"), await Read(Loan(amount: "0.00", frequency: "P3M")));
        Assert.Equal((298000L, null, null), await Read(Loan(frequency: null, next: null)));
    }

    [Fact]
    public async Task Only_a_linked_loan_is_read_and_only_for_an_admin()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (loan, connection) = await LinkedLoanAsync(app);
        var bare = await api.CreateAccount(BudgetKit.Name("Bare Loan"), "loan", -1000,
            loan: new { rateBasisPoints = 600, repaymentCents = 80000, frequency = "monthly", nextDue = "2026-12-21" });
        var cash = await api.CreateAccount(BudgetKit.Name("Cash"));
        await PullKit.LinkAsync(app, connection, cash, "acct-details-cash");

        var unlinked = await Get(app, bare);
        Assert.Equal((HttpStatusCode.NotFound, "That account has no bank feed."), (unlinked.StatusCode, await BankFeedApp.Detail(unlinked)));
        var notLoan = await Get(app, cash);
        Assert.Equal((HttpStatusCode.BadRequest, "Only a loan account has loan details."), (notLoan.StatusCode, await BankFeedApp.Detail(notLoan)));
        var member = await app.MemberAsync();
        await BudgetKit.GrantAsync(app.Factory.Services, Guid.Parse(member.DefaultRequestHeaders.GetValues(TestHost.UserHeader).Single()), TestHost.DefaultBudgetId);
        var refused = await Get(app, loan, member);
        Assert.Equal((HttpStatusCode.Forbidden, "Only an administrator can manage bank feeds."), (refused.StatusCode, await BankFeedApp.Detail(refused)));
        Assert.Empty(app.Openfeed.Requests);
    }

    [Fact]
    public async Task While_the_connection_is_being_used_it_is_busy_and_nothing_is_sent()
    {
        await using var app = BankFeedApp.Start();
        var (loan, connection) = await LinkedLoanAsync(app);
        Assert.True(app.Service<BankFeedLocks>().TryEnter(connection, out var held));
        using (held)
        {
            var response = await Get(app, loan);
            Assert.Equal((HttpStatusCode.Conflict, "bank_feed_busy"), (response.StatusCode, await BankFeedApp.Code(response)));
        }
        Assert.Empty(app.Openfeed.Requests);
        // And let go again afterwards.
        Detail(app, null);
        await BankFeedApp.Json(await Get(app, loan));
        Detail(app, null);
        await BankFeedApp.Json(await Get(app, loan));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "disclosure_grant_required", BankConnectionState.SharingStopped)]
    [InlineData(HttpStatusCode.PaymentRequired, "credit_exhausted", BankConnectionState.CreditsOut)]
    [InlineData(HttpStatusCode.Forbidden, "something_else", BankConnectionState.Working)]
    public async Task A_refused_read_is_unavailable_in_Moves_words_and_sets_the_connections_state(HttpStatusCode status, string code, BankConnectionState state)
    {
        await using var app = BankFeedApp.Start();
        var (loan, connection) = await LinkedLoanAsync(app);
        app.Openfeed.Answer(DetailPath, status, StubOpenfeed.Error(code));

        var response = await Get(app, loan);

        Assert.Equal((HttpStatusCode.Conflict, "bank_feed_account_unavailable", BankLinking.MoveUnavailableText),
            (response.StatusCode, await BankFeedApp.Code(response), await BankFeedApp.Detail(response)));
        Assert.Equal(state, (await PullKit.ConnectionAsync(app, connection))!.State);
        Assert.DoesNotContain(StubOpenfeed.BodyMarker, app.Logs.All);
    }

    [Fact]
    public async Task A_renewal_refused_needs_a_reconnect()
    {
        await using var app = BankFeedApp.Start();
        var (loan, connection) = await LinkedLoanAsync(app);
        app.Openfeed.Answer(new Uri(StubOpenfeed.TokenEndpoint).AbsolutePath, HttpStatusCode.BadRequest, new JsonObject { ["error"] = "invalid_grant" }.ToJsonString());

        var response = await Get(app, loan);

        Assert.Equal((HttpStatusCode.Conflict, "bank_feed_account_unavailable"), (response.StatusCode, await BankFeedApp.Code(response)));
        Assert.Equal(BankConnectionState.ReconnectNeeded, (await PullKit.ConnectionAsync(app, connection))!.State);
    }

    [Fact]
    public async Task No_answer_is_unreachable_and_the_token_already_renewed_is_kept()
    {
        await using var app = BankFeedApp.Start();
        var (loan, connection) = await LinkedLoanAsync(app);
        app.Openfeed.Answer(DetailPath, HttpStatusCode.ServiceUnavailable);

        var response = await Get(app, loan);

        Assert.Equal((HttpStatusCode.BadGateway, "bank_feed_unreachable"), (response.StatusCode, await BankFeedApp.Code(response)));
        var stored = (await PullKit.ConnectionAsync(app, connection))!;
        Assert.Equal(BankConnectionState.Working, stored.State);
        Assert.Equal(StubOpenfeed.RotatedRefreshToken, app.Service<BankFeedTokens>().Unprotect(stored.RefreshTokenProtected));
    }
}
