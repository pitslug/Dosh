using System.Net;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Transactions;

public class ApprovalAndBulkTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    /// <summary>An imported row. Each gets its own payee, so a category remembered in one test never leaks into another.</summary>
    private async Task<Guid> Imported(Guid account, string importId, long amountCents = -1000, string? payeeName = null)
    {
        payeeName ??= "Kiosk " + importId;
        var result = await _api.Ingest(account, new { importId, date = "2026-11-10", amountCents, payeeName });
        return result.GetProperty("results")[0].GetProperty("transactionId").GetGuid();
    }

    [Fact]
    public async Task Row_needing_approval_cannot_be_cleared_without_a_category()
    {
        var account = await _api.CreateAccount("Approve Cash");
        var row = await Imported(account, "approve-1");

        await TestApi.Problem(await _api.Patch($"/api/transactions/{row}", new { cleared = true }), HttpStatusCode.Conflict);
        await TestApi.Problem(await _api.Patch($"/api/transactions/{row}", new { state = "cleared" }), HttpStatusCode.Conflict);
        Assert.Equal("uncleared", (await _api.Transaction(account, row)).Str("state"));
    }

    [Fact]
    public async Task Clearing_with_a_category_approves_the_row()
    {
        var account = await _api.CreateAccount("Approve With Category Cash");
        var category = await _api.NewCategory("Approve category");
        var row = await Imported(account, "approve-2");

        var approved = await _api.Ok(_api.Patch($"/api/transactions/{row}", new { categoryId = category, cleared = true }));

        Assert.Equal("cleared", approved.Str("state"));
        Assert.False(approved.GetProperty("needsApproval").GetBoolean());
    }

    [Fact]
    public async Task Income_counts_as_somewhere_to_go_when_approving()
    {
        var account = await _api.CreateAccount("Approve Income Cash");
        var row = await Imported(account, "approve-pay", amountCents: 250000, payeeName: "Employer Pty");

        var approved = await _api.Ok(_api.Patch($"/api/transactions/{row}", new { isIncome = true, cleared = true }));
        Assert.Equal("cleared", approved.Str("state"));
    }

    [Fact]
    public async Task Hand_entered_row_with_a_category_can_be_cleared()
    {
        var account = await _api.CreateAccount("Hand Cash");
        var row = await _api.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = -100, categoryId = await _api.Spending() });
        var cleared = await _api.Ok(_api.Patch($"/api/transactions/{row.Id()}", new { cleared = true }));
        Assert.Equal("cleared", cleared.Str("state"));
    }

    [Fact]
    public async Task Bulk_clear_skips_uncategorised_rows_needing_approval_and_reconciled_rows()
    {
        var account = await _api.CreateAccount("Bulk Cash", openingCents: 5000);
        await _api.Ok(_api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = 5000, addBalancingTransaction = false }));
        var reconciled = (await _api.Transactions(account))[0].Id();
        var category = await _api.NewCategory("Bulk category");
        var uncategorised = await Imported(account, "bulk-1");
        var categorised = await Imported(account, "bulk-2");
        await _api.Ok(_api.Patch($"/api/transactions/{categorised}", new { categoryId = category }));
        var typed = (await _api.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = -100, categoryId = await _api.Spending() })).Id();

        var result = await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = new[] { reconciled, uncategorised, categorised, typed }, action = "clear" }));

        Assert.Equal(2, result.GetProperty("changed").GetInt32());
        Assert.Equal(1, result.GetProperty("skippedReconciled").GetInt32());
        Assert.Equal(1, result.GetProperty("skippedNoCategory").GetInt32());
        Assert.Equal("uncleared", (await _api.Transaction(account, uncategorised)).Str("state"));
        Assert.Equal("cleared", (await _api.Transaction(account, categorised)).Str("state"));
    }

    [Fact]
    public async Task Bulk_set_category_and_unclear()
    {
        var account = await _api.CreateAccount("Bulk Category Cash");
        var category = await _api.NewCategory("Bulk set category");
        var a = (await _api.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = -100, cleared = true, categoryId = await _api.Spending() })).Id();
        var b = (await _api.CreateTransaction(new { accountId = account, date = "2026-11-06", amountCents = -200, categoryId = await _api.Spending() })).Id();

        var set = await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = new[] { a, b }, action = "setCategory", categoryId = category }));
        Assert.Equal(2, set.GetProperty("changed").GetInt32());
        Assert.Equal(category, (await _api.Transaction(account, b)).GetProperty("categoryId").GetGuid());

        var unclear = await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = new[] { a, b }, action = "unclear" }));
        Assert.Equal(1, unclear.GetProperty("changed").GetInt32());
    }

    [Fact]
    public async Task Bulk_delete_removes_both_legs_and_writes_tombstones_for_imported_rows()
    {
        var account = await _api.CreateAccount("Bulk Delete Cash");
        var other = await _api.CreateAccount("Bulk Delete Other");
        var imported = await Imported(account, "bulk-delete-1");
        var transfer = (await _api.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = -100, transferAccountId = other })).Id();

        var result = await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = new[] { imported, transfer }, action = "delete" }));

        Assert.Equal(2, result.GetProperty("changed").GetInt32());
        Assert.Equal(0, (await _api.Transactions(account)).GetArrayLength());
        Assert.Equal(0, (await _api.Transactions(other)).GetArrayLength());
        await host.WithDbAsync(async db =>
            Assert.True(await db.Set<ImportTombstone>().AnyAsync(t => t.AccountId == account && t.ImportId == "bulk-delete-1")));
    }

    [Fact]
    public async Task Bulk_delete_answers_the_ids_of_the_rows_it_deleted_and_not_those_it_left()
    {
        var account = await _api.CreateAccount("Bulk Deleted Ids Cash");
        var other = await _api.CreateAccount("Bulk Deleted Ids Other");
        var spending = await _api.Spending();
        var plain = (await _api.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = -100, categoryId = spending, cleared = true })).Id();
        await _api.Ok(_api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = -100 }));
        var transfer = (await _api.CreateTransaction(new { accountId = account, date = "2026-11-06", amountCents = -200, transferAccountId = other })).Id();
        var gone = Guid.NewGuid();

        var result = await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = new[] { plain, transfer, gone }, action = "delete" }));

        // The reconciled row is left and the unknown id was never there: only the transfer the request named is listed,
        // not its other leg, which went with it.
        Assert.Equal(1, result.GetProperty("changed").GetInt32());
        Assert.Equal([transfer], result.GetProperty("deletedIds").EnumerateArray().Select(e => e.GetGuid()).ToList());
    }

    [Fact]
    public async Task A_bulk_action_other_than_delete_answers_no_deleted_ids()
    {
        var account = await _api.CreateAccount("Bulk No Deleted Ids Cash");
        var row = (await _api.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = -100, categoryId = await _api.Spending() })).Id();

        var result = await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = new[] { row }, action = "clear" }));

        Assert.Empty(result.GetProperty("deletedIds").EnumerateArray());
    }
}
