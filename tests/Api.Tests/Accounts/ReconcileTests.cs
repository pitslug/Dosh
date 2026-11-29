using System.Net;
using System.Text.Json;

namespace Budgeting.Api.Tests.Accounts;

public class ReconcileTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    /// <summary>Opening 1,000.00 cleared, -100.00 cleared, -50.00 uncleared: cleared balance 900.00.</summary>
    private async Task<Guid> AccountWithClearedAndUnclearedRows(string name)
    {
        var id = await _api.CreateAccount(name, openingCents: 100000);
        await _api.CreateTransaction(new { accountId = id, date = "2026-11-05", amountCents = -10000, cleared = true });
        await _api.CreateTransaction(new { accountId = id, date = "2026-11-06", amountCents = -5000 });
        return id;
    }

    private static string[] States(JsonElement rows) => rows.EnumerateArray().Select(r => r.Str("state")!).ToArray();

    [Fact]
    public async Task Matching_bank_balance_locks_every_cleared_transaction()
    {
        var id = await AccountWithClearedAndUnclearedRows("Acacia Everyday");

        var result = await _api.Ok(_api.Post($"/api/accounts/{id}/reconcile", new { bankBalanceCents = 90000, addBalancingTransaction = false }));

        Assert.True(result.GetProperty("reconciled").GetBoolean());
        Assert.Equal(0, result.Cents("differenceCents"));
        Assert.Equal(2, result.GetProperty("lockedCount").GetInt32());
        Assert.Equal(new[] { "uncleared", "reconciled", "reconciled" }, States(await _api.Transactions(id)));
        Assert.NotEqual(JsonValueKind.Null, (await _api.Account(id)).GetProperty("lastReconciledAt").ValueKind);
    }

    [Fact]
    public async Task Different_bank_balance_without_balancing_changes_nothing_and_reports_the_difference()
    {
        var id = await AccountWithClearedAndUnclearedRows("Acacia Bills");

        var result = await _api.Ok(_api.Post($"/api/accounts/{id}/reconcile", new { bankBalanceCents = 88750, addBalancingTransaction = false }));

        Assert.False(result.GetProperty("reconciled").GetBoolean());
        Assert.Equal(-1250, result.Cents("differenceCents"));
        Assert.Equal(0, result.GetProperty("lockedCount").GetInt32());
        Assert.Equal(new[] { "uncleared", "cleared", "cleared" }, States(await _api.Transactions(id)));
        Assert.Equal(JsonValueKind.Null, (await _api.Account(id)).GetProperty("lastReconciledAt").ValueKind);
    }

    [Fact]
    public async Task Different_bank_balance_with_balancing_adds_a_cleared_row_for_the_difference_then_locks()
    {
        var id = await AccountWithClearedAndUnclearedRows("Acacia Savings");

        var result = await _api.Ok(_api.Post($"/api/accounts/{id}/reconcile", new { bankBalanceCents = 88750, addBalancingTransaction = true }));

        Assert.True(result.GetProperty("reconciled").GetBoolean());
        Assert.Equal(-1250, result.Cents("differenceCents"));
        Assert.Equal(3, result.GetProperty("lockedCount").GetInt32());

        var rows = await _api.Transactions(id);
        var balancing = rows.EnumerateArray().Single(r => r.Cents("amountCents") == -1250);
        Assert.Equal("reconciled", balancing.Str("state"));
        Assert.Equal(88750, (await _api.Account(id)).Cents("clearedBalanceCents"));
    }

    [Fact]
    public async Task Reconciled_transaction_rejects_changes_until_unlocked()
    {
        var id = await _api.CreateAccount("Acacia Locked", openingCents: 5000);
        var row = await _api.CreateTransaction(new { accountId = id, date = "2026-11-05", amountCents = -1000, cleared = true });
        await _api.Ok(_api.Post($"/api/accounts/{id}/reconcile", new { bankBalanceCents = 4000, addBalancingTransaction = false }));

        foreach (var change in new object[] { new { amountCents = -2000 }, new { memo = "edited" }, new { state = "uncleared" }, new { cleared = false } })
            await TestApi.Problem(await _api.Patch($"/api/transactions/{row.Id()}", change), HttpStatusCode.Conflict);
        await TestApi.Problem(await _api.Client.DeleteAsync($"/api/transactions/{row.Id()}"), HttpStatusCode.Conflict);
        var bulk = await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = new[] { row.Id() }, action = "unclear" }));
        Assert.Equal(1, bulk.GetProperty("skippedReconciled").GetInt32());
        Assert.Equal("reconciled", (await _api.Transaction(id, row.Id())).Str("state"));

        var unlocked = await _api.Ok(_api.Patch($"/api/transactions/{row.Id()}", new { unlock = true }));
        Assert.Equal("cleared", unlocked.Str("state"));
        var edited = await _api.Ok(_api.Patch($"/api/transactions/{row.Id()}", new { amountCents = -2000 }));
        Assert.Equal(-2000, edited.Cents("amountCents"));
    }

    [Fact]
    public async Task State_cannot_be_set_to_reconciled_directly()
    {
        var id = await _api.CreateAccount("Acacia Direct");
        var row = await _api.CreateTransaction(new { accountId = id, date = "2026-11-05", amountCents = -1000, cleared = true });
        await TestApi.Problem(await _api.Patch($"/api/transactions/{row.Id()}", new { state = "reconciled" }), HttpStatusCode.BadRequest);
    }
}
