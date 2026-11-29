using System.Net;
using System.Text.Json;

namespace Budgeting.Api.Tests.Transactions;

public class StartingBalanceTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private async Task<(Guid Account, Guid Row)> StartingBalance(string name)
    {
        var account = await _api.CreateAccount(name, openingCents: 50000, asAt: "2026-10-01");
        var row = (await _api.Transactions(account)).EnumerateArray().Single(t => t.GetProperty("isStartingBalance").GetBoolean());
        return (account, row.Id());
    }

    [Fact]
    public async Task Starting_balance_cannot_become_a_transfer()
    {
        var (_, row) = await StartingBalance("Start Transfer Cash");
        var other = await _api.CreateAccount("Start Transfer Other");
        await TestApi.Problem(await _api.Patch($"/api/transactions/{row}", new { transferAccountId = other }), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Starting_balance_cannot_be_split()
    {
        var (_, row) = await StartingBalance("Start Split Cash");
        var category = await _api.NewCategory("Start split category");
        await TestApi.Problem(
            await _api.Patch($"/api/transactions/{row}", new { splits = new[] { new { categoryId = category, amountCents = 50000 } } }),
            HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Starting_balance_cannot_take_a_category()
    {
        var (_, row) = await StartingBalance("Start Category Cash");
        var category = await _api.NewCategory("Start category");
        await TestApi.Problem(await _api.Patch($"/api/transactions/{row}", new { categoryId = category }), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Starting_balance_cannot_be_marked_as_income()
    {
        var (_, row) = await StartingBalance("Start Income Cash");
        await TestApi.Problem(await _api.Patch($"/api/transactions/{row}", new { isIncome = true }), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Bulk_set_category_leaves_a_starting_balance_alone()
    {
        var (account, row) = await StartingBalance("Start Bulk Cash");
        var category = await _api.NewCategory("Start bulk category");
        var result = await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = new[] { row }, action = "setCategory", categoryId = category }));
        Assert.Equal(0, result.GetProperty("changed").GetInt32());
        Assert.Equal(JsonValueKind.Null, (await _api.Transaction(account, row)).GetProperty("categoryId").ValueKind);
    }

    [Fact]
    public async Task Starting_balance_date_amount_and_memo_can_change()
    {
        var (_, row) = await StartingBalance("Start Edit Cash");
        var edited = await _api.Ok(_api.Patch($"/api/transactions/{row}", new { date = "2026-09-30", amountCents = 52000, memo = "Corrected opening" }));

        Assert.Equal("2026-09-30", edited.Str("date"));
        Assert.Equal(52000, edited.Cents("amountCents"));
        Assert.Equal("Corrected opening", edited.Str("memo"));
        Assert.True(edited.GetProperty("isStartingBalance").GetBoolean());
    }

    [Fact]
    public async Task Reconciled_starting_balance_cannot_change_until_unlocked()
    {
        var (account, row) = await StartingBalance("Start Locked Cash");
        await _api.Ok(_api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = 50000, addBalancingTransaction = false }));
        await TestApi.Problem(await _api.Patch($"/api/transactions/{row}", new { amountCents = 1 }), HttpStatusCode.Conflict);
    }
}
