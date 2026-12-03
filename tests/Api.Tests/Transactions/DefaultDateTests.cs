using System.Net;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// The engine throws on a ledger entry dated 0001-01-01 (an unset date), so every path that stores a dated row
/// refuses one with a 400 before saving: the throw must never be reachable from a request.
/// </summary>
public class DefaultDateTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    [Fact]
    public async Task A_transaction_dated_0001_01_01_is_refused()
    {
        var account = await _api.CreateAccount("Unset Date Cash");
        var response = await _api.Post("/api/transactions",
            new { accountId = account, date = "0001-01-01", amountCents = -100, categoryId = await _api.Spending() });

        Assert.Contains("date", await TestApi.Problem(response, HttpStatusCode.BadRequest));
        Assert.Equal(0, (await _api.Transactions(account)).GetArrayLength());
    }

    [Fact]
    public async Task A_transaction_with_no_date_is_refused()
    {
        var account = await _api.CreateAccount("No Date Cash");
        var response = await _api.Post("/api/transactions",
            new { accountId = account, amountCents = -100, categoryId = await _api.Spending() });

        await TestApi.Problem(response, HttpStatusCode.BadRequest);
        Assert.Equal(0, (await _api.Transactions(account)).GetArrayLength());
    }

    [Fact]
    public async Task Moving_a_transaction_to_0001_01_01_is_refused()
    {
        var account = await _api.CreateAccount("Unset Date Edit Cash");
        var row = await _api.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = -100, categoryId = await _api.Spending() });
        var id = row.GetProperty("id").GetGuid();

        var response = await _api.Patch($"/api/transactions/{id}", new { date = "0001-01-01" });

        Assert.Contains("date", await TestApi.Problem(response, HttpStatusCode.BadRequest));
        Assert.Equal("2026-11-05", (await _api.Transaction(account, id)).GetProperty("date").GetString());
    }

    [Fact]
    public async Task An_ingested_row_dated_0001_01_01_is_refused()
    {
        var account = await _api.CreateAccount("Unset Date Ingest Cash");
        var response = await _api.Post($"/api/ingest/accounts/{account}/transactions", new
        {
            source = "testbank",
            transactions = new[] { new { importId = "unset-date-1", date = "0001-01-01", amountCents = -100, payeeName = "Unset Date Shop" } },
        });

        await TestApi.Problem(response, HttpStatusCode.BadRequest);
        Assert.Equal(0, (await _api.Transactions(account)).GetArrayLength());
    }

    [Fact]
    public async Task An_account_opening_dated_0001_01_01_is_refused()
    {
        var response = await _api.Post("/api/accounts", new { name = "Unset Date Opening", group = "cash", openingCents = 500, asAt = "0001-01-01" });

        Assert.Contains("asAt", await TestApi.Problem(response, HttpStatusCode.BadRequest));
    }
}
