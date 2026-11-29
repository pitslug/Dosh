using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.TestHost;
using Budgeting.Api.Transactions;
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
        await _api.CreateTransaction(new { accountId = id, date = "2026-11-05", amountCents = -10000, cleared = true, categoryId = await _api.Spending() });
        await _api.CreateTransaction(new { accountId = id, date = "2026-11-06", amountCents = -5000, categoryId = await _api.Spending() });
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
        var row = await _api.CreateTransaction(new { accountId = id, date = "2026-11-05", amountCents = -1000, cleared = true, categoryId = await _api.Spending() });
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
        var row = await _api.CreateTransaction(new { accountId = id, date = "2026-11-05", amountCents = -1000, cleared = true, categoryId = await _api.Spending() });
        await TestApi.Problem(await _api.Patch($"/api/transactions/{row.Id()}", new { state = "reconciled" }), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Closed_account_cannot_be_reconciled()
    {
        var id = await _api.CreateAccount("Acacia Closed");
        await _api.Ok(_api.Post($"/api/accounts/{id}/close", null));
        await TestApi.Problem(await _api.Post($"/api/accounts/{id}/reconcile", new { bankBalanceCents = 0, addBalancingTransaction = false }), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Split_lines_are_reconciled_with_their_account_and_reopen_on_unlock()
    {
        var id = await _api.CreateAccount("Acacia Split");
        var a = await _api.NewCategory("Reconcile split A");
        var b = await _api.NewCategory("Reconcile split B");
        var row = await _api.CreateTransaction(new
        {
            accountId = id, date = "2026-11-05", amountCents = -3000, cleared = true,
            splits = new[] { new { categoryId = a, amountCents = -1000 }, new { categoryId = b, amountCents = -2000 } },
        });

        await _api.Ok(_api.Post($"/api/accounts/{id}/reconcile", new { bankBalanceCents = -3000, addBalancingTransaction = false }));
        Assert.Equal(new[] { TransactionState.Reconciled, TransactionState.Reconciled }, await LineStates(row.Id()));

        await _api.Ok(_api.Patch($"/api/transactions/{row.Id()}", new { unlock = true }));
        Assert.Equal(new[] { TransactionState.Cleared, TransactionState.Cleared }, await LineStates(row.Id()));
    }

    [Fact]
    public async Task Balancing_transaction_is_dated_today_by_the_injected_clock()
    {
        await using var root = new TestHost();
        await using var fixedHost = root.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddSingleton<TimeProvider>(new FixedClock(new DateTimeOffset(2027, 3, 4, 10, 0, 0, TimeSpan.Zero)))));
        var api = new TestApi(fixedHost.CreateClient());
        var id = await api.CreateAccount("Fixed Clock Cash", openingCents: 1000);

        await api.Ok(api.Post($"/api/accounts/{id}/reconcile", new { bankBalanceCents = 1500, addBalancingTransaction = true }));

        var balancing = (await api.Transactions(id)).EnumerateArray().Single(t => t.Cents("amountCents") == 500);
        Assert.Equal("2027-03-04", balancing.Str("date"));
    }

    private async Task<TransactionState[]> LineStates(Guid parentId)
    {
        var states = Array.Empty<TransactionState>();
        await host.WithDbAsync(async db => states = await db.Set<Transaction>().AsNoTracking()
            .Where(t => t.SplitParentId == parentId).Select(t => t.State).ToArrayAsync());
        return states;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
