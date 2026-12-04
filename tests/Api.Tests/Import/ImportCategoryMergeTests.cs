using System.Text.Json;
using Budgeting.Api.Categories;
using Budgeting.Api.Import.Ynab;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// The importer after a category merge (owner, 4 December 2026; docs/SPEC.md 4.9 "Merging a category", 4.11 "Running it
/// again"): the source's import id is kept on the target as an alias, so a re-run finds the target for the source's
/// category id, never creates the source again and never moves a row back; rows that were untouched before the merge stay
/// untouched, so a change in the source still updates them. Through the API with the stub source; all data invented.
/// </summary>
public class ImportCategoryMergeTests
{
    private static async Task<ImportApp> ImportedAsync(ExportBuilder? x = null)
    {
        var app = new ImportApp();
        app.X = x ?? ExportBuilder.Household();
        await app.ImportOk();
        return app;
    }

    private static async Task<Guid> CategoryAsync(ImportApp app, string sourceId)
    {
        Guid id = default;
        await app.WithDbAsync(async db => id = await db.Set<Category>().Where(c => c.ExternalId == sourceId).Select(c => c.Id).SingleAsync());
        return id;
    }

    private static async Task<Transaction> RowAsync(ImportApp app, string sourceId)
    {
        Transaction? row = null;
        await app.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.ImportId == "ynab:" + sourceId));
        return row!;
    }

    private static void AssertNothingPlannedOrListed(JsonElement report)
    {
        Assert.Empty(report.GetProperty("items").EnumerateArray());
        foreach (var kind in new[] { "accounts", "categoryGroups", "categories", "transactions", "allocations" })
            foreach (var what in new[] { "created", "updated", "deleted", "leftAlone" })
                Assert.True(report.Count(kind, what) == 0, $"{kind} {what}: {report.Count(kind, what)}");
    }

    private static async Task MergeAsync(ImportApp app, Guid source, Guid into) =>
        await app.Api.Ok(app.Api.Post($"/api/categories/{source}/merge", new { intoId = into }));

    [Fact]
    public async Task After_a_merge_an_unchanged_rerun_plans_no_writes_and_lists_nothing()
    {
        using var app = await ImportedAsync();
        var fun = await CategoryAsync(app, "cat-fun");
        var groceries = await CategoryAsync(app, "cat-groceries");

        await MergeAsync(app, fun, groceries);

        AssertNothingPlannedOrListed(await app.PreviewOk());
        await app.WithDbAsync(async db =>
        {
            Assert.False(await db.Set<Category>().AnyAsync(c => c.Name == "Fun"));
            var alias = await db.Set<CategoryAlias>().SingleAsync();
            Assert.Equal((groceries, "cat-fun"), (alias.CategoryId, alias.ExternalId));
        });
    }

    [Fact]
    public async Task A_new_source_row_in_the_merged_category_lands_on_the_target_and_nothing_is_created_again()
    {
        using var app = await ImportedAsync();
        var fun = await CategoryAsync(app, "cat-fun");
        var groceries = await CategoryAsync(app, "cat-groceries");
        await MergeAsync(app, fun, groceries);
        app.X.Tx("acct-everyday", -1_200, "2026-11-15", payee: "Cinema", categoryId: "cat-fun", id: "tx-fun-again");

        var report = await app.ImportOk();

        Assert.Equal((1, 0), (report.Count("transactions", "created"), report.Count("categories", "created")));
        Assert.Equal(groceries, (await RowAsync(app, "tx-fun-again")).CategoryId);
        AssertNothingPlannedOrListed(await app.PreviewOk());
    }

    [Fact]
    public async Task A_row_untouched_before_the_merge_stays_untouched_so_a_change_in_the_source_still_updates_it()
    {
        using var app = await ImportedAsync();
        var fun = await CategoryAsync(app, "cat-fun");
        var groceries = await CategoryAsync(app, "cat-groceries");
        var splitSource = app.X.Subtransactions.First().TransactionId!;
        await MergeAsync(app, fun, groceries);

        app.X.Set("tx-cinema", nameof(YnabTransaction.Memo), "film night");
        app.X.Set(splitSource, nameof(YnabTransaction.Memo), "weekly shop");
        var report = await app.ImportOk();

        Assert.Equal((2, 0), (report.Count("transactions", "updated"), report.Count("transactions", "leftAlone")));
        var cinema = await RowAsync(app, "tx-cinema");
        Assert.Equal(("film night", (Guid?)groceries), (cinema.Memo, cinema.CategoryId));
        Assert.Equal("weekly shop", (await RowAsync(app, splitSource)).Memo);
    }

    [Fact]
    public async Task Replacing_allocations_after_a_merge_adds_the_sources_months_to_the_target()
    {
        using var app = await ImportedAsync();
        var fun = await CategoryAsync(app, "cat-fun");
        var groceries = await CategoryAsync(app, "cat-groceries");
        await MergeAsync(app, fun, groceries);

        await app.ImportOk(replaceAllocations: true);

        long november = 0;
        await app.WithDbAsync(async db => november = await db.Set<Allocation>().Where(a => a.CategoryId == groceries && a.Month == 202611).Select(a => a.AmountCents).SingleAsync());
        Assert.Equal(35_000, november);
    }

    [Fact]
    public async Task A_loans_repayments_kept_in_an_ordinary_category_are_merged_into_its_payment_category_and_a_rerun_leaves_them_there()
    {
        // A loan imported before a payment category could be chosen: its repayments came across in the owner's own category
        // beside the loan's empty payment category.
        var x = new ExportBuilder();
        var cash = x.Account("Everyday", id: "acct-everyday");
        var loan = x.Account("Bike Loan", "personalLoan", id: "acct-bike");
        var (inflow, _) = x.Internals();
        var debts = x.Group("Debts");
        var repayments = x.Category(debts, "Bike repayments", id: "cat-bike-repayments");
        x.Tx(cash, 200_000, "2026-10-01", payee: ExportBuilder.StartingBalancePayeeName, categoryId: inflow, id: "tx-start");
        x.Tx(loan, -500_000, "2026-10-01", payee: ExportBuilder.StartingBalancePayeeName, id: "tx-loan-start");
        x.Transfer(cash, loan, -12_000, "2026-11-05", categoryId: repayments);
        x.Month("2026-11-01", (repayments, 12_000));
        using var app = await ImportedAsync(x);
        var ordinary = await CategoryAsync(app, "cat-bike-repayments");
        Guid payment = default;
        await app.WithDbAsync(async db => payment = await db.Set<Budgeting.Api.Accounts.Account>().Where(a => a.ExternalId == "acct-bike").Select(a => a.PaymentCategoryId!.Value).SingleAsync());

        await MergeAsync(app, ordinary, payment);

        AssertNothingPlannedOrListed(await app.PreviewOk());
        await app.WithDbAsync(async db =>
        {
            Assert.Equal(12_000, await db.Set<Allocation>().Where(a => a.CategoryId == payment).SumAsync(a => a.AmountCents));
            Assert.Equal(1, await db.Set<Transaction>().CountAsync(t => t.CategoryId == payment));
            Assert.False(await db.Set<Category>().AnyAsync(c => c.Id == ordinary));
        });
    }

    [Fact]
    public async Task A_row_edited_here_before_the_merge_stays_edited_so_a_rerun_leaves_it_alone()
    {
        using var app = await ImportedAsync();
        var fun = await CategoryAsync(app, "cat-fun");
        var groceries = await CategoryAsync(app, "cat-groceries");
        var cinema = await RowAsync(app, "tx-cinema");
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{cinema.Id}", new { memo = "edited here" }));

        await MergeAsync(app, fun, groceries);
        var report = await app.ImportOk();

        Assert.Equal((0, 1), (report.Count("transactions", "updated"), report.Count("transactions", "leftAlone")));
        var after = await RowAsync(app, "tx-cinema");
        Assert.Equal(("edited here", (Guid?)groceries), (after.Memo, after.CategoryId));
    }

    [Fact]
    public async Task Merging_the_target_on_again_carries_every_import_id_it_answers_to()
    {
        using var app = await ImportedAsync();
        var fun = await CategoryAsync(app, "cat-fun");
        var groceries = await CategoryAsync(app, "cat-groceries");
        Guid spare = default;
        await app.WithDbAsync(async db => spare = (await db.Set<Category>().FirstAsync(c => c.Id == groceries)).GroupId);
        var kept = await app.Api.CreateCategory(spare, "Everything");
        await MergeAsync(app, fun, groceries);

        await MergeAsync(app, groceries, kept);

        AssertNothingPlannedOrListed(await app.PreviewOk());
        await app.WithDbAsync(async db =>
            Assert.Equal(["cat-fun", "cat-groceries"], (await db.Set<CategoryAlias>().Where(a => a.CategoryId == kept).Select(a => a.ExternalId).ToListAsync()).Order(StringComparer.Ordinal)));
    }
}
