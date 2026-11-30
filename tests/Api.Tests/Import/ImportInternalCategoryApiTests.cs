using System.Text.Json;
using Budgeting.Api.Categories;
using Budgeting.Api.Import;
using Budgeting.Api.Tests.Budget;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Import;

/// <summary>Categories the source marks as its own, through the API with the stub source (SPEC 4.11).</summary>
public class ImportInternalCategoryApiTests
{
    private static void AssertNothingPlannedOrListed(JsonElement report)
    {
        Assert.Empty(report.GetProperty("items").EnumerateArray());
        foreach (var kind in new[] { "accounts", "categoryGroups", "categories", "transactions", "allocations" })
            foreach (var what in new[] { "created", "updated", "deleted", "leftAlone" })
                Assert.True(report.Count(kind, what) == 0, $"{kind} {what}: {report.Count(kind, what)}");
    }

    /// <summary>The report never shows the source's field codes or product terms.</summary>
    private static void AssertNoSourceTerms(JsonElement report)
    {
        string[] forbidden =
        [
            "goal", "TBD", "MF", "NEED", "DEBT", "cadence", "milliunit", "subtransaction", "Ready to Assign", "To be Budgeted",
            "Inflow", "_", "plan", "Plan", "flag", "server_knowledge", "on_budget", "categoryId", "amountCents", "internal", "Internal",
        ];
        var texts = report.Items().Select(i => i.Str("text")!)
            .Concat(report.GetProperty("balances").EnumerateArray().SelectMany(b => b.GetProperty("causes").EnumerateArray().Select(c => c.GetString()!)));
        foreach (var text in texts)
            foreach (var term in forbidden)
                Assert.False(text.Contains(term, StringComparison.Ordinal), $"\"{term}\" in: {text}");
    }

    private static async Task<Category> CategoryAsync(ImportApp app, string externalId)
    {
        Category? found = null;
        await app.WithDbAsync(async db => found = await db.Set<Category>().AsNoTracking().SingleAsync(c => c.ExternalId == externalId));
        return found!;
    }

    /// <summary>The owner's case: a visible, used Groceries that the source marks as one of its own.</summary>
    [Fact]
    public async Task The_owners_marked_groceries_previews_and_applies_as_an_ordinary_visible_category_and_an_unchanged_rerun_does_nothing()
    {
        using var app = new ImportApp();
        app.X = ImportInternalCategoryTests.OwnersCase();

        var preview = await app.PreviewOk();
        AssertNoSourceTerms(preview);
        Assert.Single(preview.Items("category-marked-by-source"), i => i.Str("sourceId") == "cat-groceries");
        var applied = await app.Api.Ok(app.Apply(preview.Str("planHash")!));
        AssertNoSourceTerms(applied);
        Assert.Single(applied.Items("category-marked-by-source"));
        foreach (var balance in applied.GetProperty("balances").EnumerateArray())
            Assert.Equal(balance.Cents("sourceCents"), balance.Cents("hereCents"));

        var groceries = await CategoryAsync(app, "cat-groceries");
        Assert.Equal(("Groceries", false), (groceries.Name, groceries.IsHidden));
        await app.WithDbAsync(async db =>
        {
            var group = await db.Set<CategoryGroup>().SingleAsync(g => g.Id == groceries.GroupId);
            Assert.Equal(("Everyday spending", "grp-spending"), (group.Name, group.ExternalId));
            Assert.Equal(15_000, (await db.Set<Allocation>().SingleAsync(a => a.CategoryId == groceries.Id && a.Month == 202609)).AmountCents);
            var shop = await db.Set<Budgeting.Api.Transactions.Transaction>().SingleAsync(t => t.ImportId == "ynab:tx-shop");
            Assert.Equal(groceries.Id, shop.CategoryId);
        });
        Assert.Equal(10_000, (await app.Api.Get("/api/budget/2026-11")).Figures(groceries.Id).Cents("allocatedCents"));
        await app.Api.Get("/api/budget/2026-09");

        AssertNothingPlannedOrListed(await app.PreviewOk());
    }

    [Fact]
    public async Task A_hidden_category_of_the_same_name_in_a_marked_group_applies_hidden_beside_the_live_one_and_an_unchanged_rerun_does_nothing()
    {
        using var app = new ImportApp();
        app.X = ImportInternalCategoryTests.SameNameCase();

        var applied = await app.ImportOk();
        Assert.Empty(applied.Items());

        var hidden = await CategoryAsync(app, "cat-old-groceries");
        var live = await CategoryAsync(app, "cat-groceries");
        Assert.Equal(("Groceries", true), (hidden.Name, hidden.IsHidden));
        Assert.Equal(("Groceries", false), (live.Name, live.IsHidden));
        await app.WithDbAsync(async db =>
            Assert.Equal(("Hidden in YNAB", ImportPlanner.HiddenGroupSourceId),
                await db.Set<CategoryGroup>().Where(g => g.Id == hidden.GroupId).Select(g => ValueTuple.Create(g.Name, g.ExternalId)).SingleAsync()));

        AssertNothingPlannedOrListed(await app.PreviewOk());
    }

    [Fact]
    public async Task A_used_category_in_a_marked_group_is_listed_when_it_is_created_and_not_again_on_a_rerun()
    {
        using var app = new ImportApp();
        app.X = ImportInternalCategoryTests.OwnersCase();
        var group = app.X.Group("Leftovers", isInternal: true);
        var bucket = app.X.Category(group, "Old Bucket", id: "cat-bucket");
        app.X.Tx("acct-everyday", -1_200, "2026-10-04", payee: "Somewhere", categoryId: bucket);

        var first = await app.ImportOk();
        Assert.Single(first.Items("category-group-marked-by-source"), i => i.Str("sourceId") == bucket);
        AssertNoSourceTerms(first);
        Assert.False((await CategoryAsync(app, bucket)).IsHidden);

        AssertNothingPlannedOrListed(await app.PreviewOk());
    }

    [Fact]
    public async Task Two_source_categories_that_are_one_payment_category_apply_as_one_summed_allocation_and_an_unchanged_rerun_does_nothing()
    {
        using var app = new ImportApp();
        app.X = ImportInternalCategoryTests.TwoPaymentCategories();

        var applied = await app.ImportOk();
        Assert.Single(applied.Items("allocation-categories-combined"));
        AssertNoSourceTerms(applied);
        foreach (var balance in applied.GetProperty("balances").EnumerateArray())
            Assert.Equal(balance.Cents("sourceCents"), balance.Cents("hereCents"));

        var payment = Guid.Empty;
        await app.WithDbAsync(async db =>
        {
            payment = (await db.Set<Budgeting.Api.Accounts.Account>().SingleAsync(a => a.ExternalId == "acct-visa")).PaymentCategoryId!.Value;
            Assert.Equal(1_500, (await db.Set<Allocation>().SingleAsync(a => a.CategoryId == payment && a.Month == 202610)).AmountCents);
            Assert.Equal(500, (await db.Set<Allocation>().SingleAsync(a => a.CategoryId == payment && a.Month == 202611)).AmountCents);
        });
        await app.Api.Get("/api/budget/2026-10");
        await app.Api.Get("/api/budget/2026-11");

        AssertNothingPlannedOrListed(await app.PreviewOk());
        AssertNothingPlannedOrListed(await app.PreviewOk(replaceAllocations: true));
    }

    [Fact]
    public async Task A_negative_allocation_is_written_as_it_is_and_the_budget_month_loads()
    {
        using var app = new ImportApp();
        app.X = ImportInternalCategoryTests.OwnersCase();
        app.X.Months.RemoveAll(m => m.Month == "2026-11-01");
        app.X.Month("2026-11-01", ("cat-fun", -2_500));

        await app.ImportOk();

        var fun = await CategoryAsync(app, "cat-fun");
        Assert.Equal(-2_500, (await app.Api.Get("/api/budget/2026-11")).Figures(fun.Id).Cents("allocatedCents"));
        AssertNothingPlannedOrListed(await app.PreviewOk());
    }
}
