using System.Net;
using System.Text.Json;
using Budgeting.Api.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Accounts;

public class AccountsTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private static readonly object SampleLoan = new { rateBasisPoints = 615, repaymentCents = 245000, frequency = "fortnightly", nextDue = "2099-12-11" };

    [Fact]
    public async Task Account_list_has_the_contract_fields()
    {
        var id = await _api.CreateAccount("Wattle Everyday", openingCents: 50000);
        var account = await _api.Account(id);

        Assert.Equal("Wattle Everyday", account.Str("name"));
        Assert.Equal("cash", account.Str("group"));
        Assert.Equal(50000, account.Cents("balanceCents"));
        Assert.Equal(50000, account.Cents("clearedBalanceCents"));
        Assert.False(account.GetProperty("isClosed").GetBoolean());
        Assert.True(account.GetProperty("hasTransactions").GetBoolean());
        foreach (var field in new[] { "trackingKind", "paymentCategoryId", "lastReconciledAt", "loan" })
            Assert.True(account.TryGetProperty(field, out _), field);
    }

    [Fact]
    public async Task Opening_figure_of_a_cash_account_is_a_cleared_starting_transaction()
    {
        var id = await _api.CreateAccount("Banksia Savings", openingCents: 123456, asAt: "2026-10-15");
        var row = (await _api.Transactions(id)).EnumerateArray().Single();

        Assert.Equal(123456, row.Cents("amountCents"));
        Assert.Equal("2026-10-15", row.Str("date"));
        Assert.Equal("cleared", row.Str("state"));
        Assert.True(row.GetProperty("isStartingBalance").GetBoolean());
    }

    [Fact]
    public async Task Balance_is_summed_from_transactions_not_stored()
    {
        var id = await _api.CreateAccount("Gum Tree Cheque", openingCents: 10000);
        await _api.CreateTransaction(new { accountId = id, date = "2026-11-03", amountCents = -2500, categoryId = await _api.Spending() });
        await _api.CreateTransaction(new { accountId = id, date = "2026-11-04", amountCents = -1500, cleared = true, categoryId = await _api.Spending() });

        var account = await _api.Account(id);
        Assert.Equal(6000, account.Cents("balanceCents"));
        Assert.Equal(8500, account.Cents("clearedBalanceCents"));

        // Changing the rows changes the balance: there is no stored figure to fall out of step.
        await host.WithDbAsync(async db =>
        {
            var row = await db.Set<Budgeting.Api.Transactions.Transaction>().FirstAsync(t => t.AccountId == id && t.AmountCents == -2500);
            row.AmountCents = -4500;
            await db.SaveChangesAsync();
        });
        Assert.Equal(4000, (await _api.Account(id)).Cents("balanceCents"));
    }

    [Fact]
    public async Task Tracking_account_reports_its_latest_valuation_and_creates_no_transaction()
    {
        var id = await _api.CreateAccount("Hillside Unit", group: "tracking", trackingKind: "property", openingCents: 65000000);
        await host.WithDbAsync(async db =>
        {
            db.Add(new Valuation { AccountId = id, Date = new DateOnly(2026, 11, 20), AmountCents = 67000000 });
            db.Add(new Valuation { AccountId = id, Date = new DateOnly(2026, 6, 1), AmountCents = 60000000 });
            await db.SaveChangesAsync();
        });

        var account = await _api.Account(id);
        Assert.Equal(67000000, account.Cents("balanceCents"));
        Assert.Equal("property", account.Str("trackingKind"));
        Assert.False(account.GetProperty("hasTransactions").GetBoolean());
    }

    [Fact]
    public async Task Tracking_account_needs_a_tracking_kind()
    {
        var response = await _api.Post("/api/accounts", new { name = "Super fund", group = "tracking", openingCents = 0, asAt = "2026-11-01" });
        await TestApi.Problem(response, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Card_is_created_with_its_payment_category()
    {
        var id = await _api.CreateAccount("Coral Card", group: "credit", openingCents: -32000);
        var account = await _api.Account(id);
        var paymentId = account.GetProperty("paymentCategoryId").GetGuid();

        var categories = await _api.Get("/api/categories");
        var payment = categories.EnumerateArray().SelectMany(g => g.GetProperty("categories").EnumerateArray()).Single(c => c.Id() == paymentId);
        Assert.Equal("cardPayment", payment.Str("kind"));
        Assert.Equal("Coral Card", payment.Str("name"));
    }

    [Fact]
    public async Task Loan_is_created_with_payment_category_terms_and_first_rate()
    {
        var id = await _api.CreateAccount("Home loan", group: "loan", openingCents: -45000000, loan: SampleLoan);
        var account = await _api.Account(id);

        Assert.NotEqual(JsonValueKind.Null, account.GetProperty("paymentCategoryId").ValueKind);
        var loan = account.GetProperty("loan");
        Assert.Equal(615, loan.GetProperty("rateBasisPoints").GetInt32());
        Assert.Equal(245000, loan.Cents("repaymentCents"));
        Assert.Equal("fortnightly", loan.Str("frequency"));
        Assert.Equal("2099-12-11", loan.Str("nextDue"));
    }

    [Fact]
    public async Task Loan_rate_change_adds_to_the_history_and_keeps_earlier_rates()
    {
        var id = await _api.CreateAccount("Car loan", group: "loan", openingCents: -1800000, asAt: "2026-01-01", loan: SampleLoan);
        await _api.Ok(_api.Patch($"/api/accounts/{id}", new
        {
            loan = new { rateBasisPoints = 590, repaymentCents = 245000, frequency = "fortnightly", nextDue = "2099-12-11" },
            rateFrom = "2026-09-01",
        }));

        await host.WithDbAsync(async db =>
        {
            var rates = await db.Set<LoanRate>().Where(r => r.AccountId == id).OrderBy(r => r.FromDate).ToListAsync();
            Assert.Equal(new[] { 615, 590 }, rates.Select(r => r.RateBasisPoints));
            Assert.Equal(new DateOnly(2026, 9, 1), rates[1].FromDate);
        });
        Assert.Equal(590, (await _api.Account(id)).GetProperty("loan").GetProperty("rateBasisPoints").GetInt32());
    }

    [Fact]
    public async Task Group_cannot_change_once_the_account_has_transactions()
    {
        var id = await _api.CreateAccount("Spare Cash", openingCents: 100);
        var response = await _api.Patch($"/api/accounts/{id}", new { group = "credit" });
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        Assert.Equal("cash", (await _api.Account(id)).Str("group"));
    }

    [Fact]
    public async Task Group_can_change_while_there_are_no_transactions_and_the_payment_category_follows()
    {
        var id = await _api.CreateAccount("New Card", openingCents: 0);
        var changed = await _api.Ok(_api.Patch($"/api/accounts/{id}", new { group = "credit" }));
        Assert.Equal("credit", changed.Str("group"));
        Assert.NotEqual(JsonValueKind.Null, changed.GetProperty("paymentCategoryId").ValueKind);

        var back = await _api.Ok(_api.Patch($"/api/accounts/{id}", new { group = "cash" }));
        Assert.Equal(JsonValueKind.Null, back.GetProperty("paymentCategoryId").ValueKind);
    }

    [Theory]
    [InlineData("cash", null)]
    [InlineData("credit", null)]
    [InlineData("loan", "loan")]
    public async Task A_tracking_account_cannot_change_kind_and_keeps_its_valuations(string group, string? withLoan)
    {
        // Owner, 21 December 2026: close it and add a new account instead. It has no transactions, so only this refuses.
        var id = await _api.CreateAccount($"Gumtree Super {group}", group: "tracking", trackingKind: "super", openingCents: 1_250_000);

        var response = await _api.Patch($"/api/accounts/{id}", withLoan is null ? new { group } : new { group, loan = SampleLoan });

        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal("tracking_kind_fixed", body.Str("code"));
        Assert.Equal("A tracking account cannot change kind. Close it and add a new account.", body.Str("detail"));
        var account = await _api.Account(id);
        Assert.Equal("tracking", account.Str("group"));
        Assert.Equal("super", account.Str("trackingKind"));
        Assert.Equal(1_250_000, account.Cents("balanceCents"));
    }

    [Fact]
    public async Task A_tracking_account_still_takes_its_own_kind_sent_back_and_a_new_tracking_kind()
    {
        var id = await _api.CreateAccount("Gumtree Unit", group: "tracking", trackingKind: "property", openingCents: 40_000_000);

        var same = await _api.Ok(_api.Patch($"/api/accounts/{id}", new { group = "tracking", trackingKind = "investment" }));

        Assert.Equal("tracking", same.Str("group"));
        Assert.Equal("investment", same.Str("trackingKind"));
    }

    [Fact]
    public async Task Account_can_close_only_at_a_zero_balance()
    {
        var id = await _api.CreateAccount("Old Savings", openingCents: 2000);
        var refused = await _api.Post($"/api/accounts/{id}/close", null);
        var detail = await TestApi.Problem(refused, HttpStatusCode.Conflict);
        Assert.Contains("$20.00", detail);

        await _api.CreateTransaction(new { accountId = id, date = "2026-11-10", amountCents = -2000, categoryId = await _api.Spending() });
        var closed = await _api.Ok(_api.Post($"/api/accounts/{id}/close", null));
        Assert.True(closed.GetProperty("isClosed").GetBoolean());

        var reopened = await _api.Ok(_api.Post($"/api/accounts/{id}/reopen", null));
        Assert.False(reopened.GetProperty("isClosed").GetBoolean());
    }

    [Fact]
    public async Task Nothing_deletes_an_account()
    {
        var id = await _api.CreateAccount("Keep Me", openingCents: 100);
        var response = await _api.Delete($"/api/accounts/{id}");
        Assert.False(response.IsSuccessStatusCode);
        Assert.Equal("Keep Me", (await _api.Account(id)).Str("name"));
    }

    [Fact]
    public async Task Missing_account_is_not_found()
    {
        var response = await _api.Post($"/api/accounts/{Guid.NewGuid()}/close", null);
        await TestApi.Problem(response, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Renaming_a_card_renames_its_payment_category()
    {
        var id = await _api.CreateAccount("Reef Card", group: "credit");
        await _api.Ok(_api.Patch($"/api/accounts/{id}", new { name = "Lagoon Card" }));
        var paymentId = (await _api.Account(id)).GetProperty("paymentCategoryId").GetGuid();

        await host.WithDbAsync(async db =>
            Assert.Equal("Lagoon Card", (await db.Set<Budgeting.Api.Categories.Category>().FindAsync(paymentId))!.Name));
    }
}
