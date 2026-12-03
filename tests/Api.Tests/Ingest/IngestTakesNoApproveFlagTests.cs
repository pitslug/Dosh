using Budgeting.Api.Tests.Budgets;

namespace Budgeting.Api.Tests.Ingest;

/// <summary>
/// Fields only an importer may set are never part of the ingest body (AGENTS.md), and <c>approveIfReady</c> belongs to the
/// register's Save only (docs/SPEC.md 4.8). The row here would be ready to clear (its payee's last category fills it), so a
/// flag the endpoint honoured would show. All names and figures are invented.
/// </summary>
public class IngestTakesNoApproveFlagTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    [Fact]
    public async Task A_row_ready_to_clear_sent_with_approveIfReady_still_lands_uncleared_and_waiting()
    {
        var cash = await _api.CreateAccount(BudgetKit.Name("Flag Cash"));
        var food = await _api.NewCategory(BudgetKit.Name("Flag Food"));
        var shop = BudgetKit.Name("Flag Grocer");
        await _api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -900, payeeName = shop, categoryId = food });

        var result = await _api.Ingest(cash, new { importId = "flag:ready", date = "2026-11-12", amountCents = -1200, payeeName = shop, approveIfReady = true });

        var row = await _api.Transaction(cash, result.GetProperty("results")[0].GetProperty("transactionId").GetGuid());
        Assert.Equal(food, row.GetProperty("categoryId").GetGuid());
        Assert.Equal("uncleared", row.Str("state"));
        Assert.True(row.GetProperty("needsApproval").GetBoolean());
    }
}
