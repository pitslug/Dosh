using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Budget;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Import;

/// <summary>How categories are recognised and brought across, through the API with the stub source (SPEC 4.11).</summary>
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

    /// <summary>The owner's case: real-shaped data with every group flagged as the source's own.</summary>
    [Fact]
    public async Task Real_shaped_data_previews_and_applies_with_every_category_in_its_own_group_and_an_unchanged_rerun_does_nothing()
    {
        using var app = new ImportApp();
        app.X = ImportInternalCategoryTests.RealShape();

        var preview = await app.PreviewOk();
        AssertNoSourceTerms(preview);
        var applied = await app.Api.Ok(app.Apply(preview.Str("planHash")!));
        AssertNoSourceTerms(applied);
        Assert.Equal(["account-payment-category-matched"], applied.Items().Select(i => i.Str("code")));
        foreach (var balance in applied.GetProperty("balances").EnumerateArray())
            Assert.Equal(balance.Cents("sourceCents"), balance.Cents("hereCents"));

        await app.WithDbAsync(async db =>
        {
            var groups = await db.Set<CategoryGroup>().AsNoTracking().ToListAsync();
            Assert.Equal(["grp-home", "grp-daily", "grp-saving"],
                groups.Where(g => g.ExternalId != null).OrderBy(g => g.SortOrder).Select(g => g.ExternalId));
            foreach (var (id, name, group, hidden) in ImportInternalCategoryTests.RealShapeCategories)
            {
                var c = await db.Set<Category>().AsNoTracking().SingleAsync(c => c.ExternalId == id);
                Assert.Equal((name, group, hidden), (c.Name, groups.Single(g => g.Id == c.GroupId).ExternalId, c.IsHidden));
            }
            var card = await db.Set<Account>().SingleAsync(a => a.ExternalId == "acct-bluecard");
            Assert.Equal(5_000, (await db.Set<Allocation>().SingleAsync(a => a.CategoryId == card.PaymentCategoryId && a.Month == 202609)).AmountCents);
            Assert.True((await db.Set<Budgeting.Api.Transactions.Transaction>().SingleAsync(t => t.ImportId == "ynab:tx-pay")).IsIncome);
        });
        var food = await CategoryAsync(app, "cat-food");
        Assert.Equal(20_000, (await app.Api.Get("/api/budget/2026-11")).Figures(food.Id).Cents("allocatedCents"));
        await app.Api.Get("/api/budget/2026-09");

        AssertNothingPlannedOrListed(await app.PreviewOk());
    }

    [Fact]
    public async Task A_hidden_category_of_the_same_name_applies_hidden_in_its_own_group_and_an_unchanged_rerun_does_nothing()
    {
        using var app = new ImportApp();
        app.X = ImportInternalCategoryTests.SameNameCase();

        var applied = await app.ImportOk();
        Assert.Empty(applied.Items());
        var hidden = await CategoryAsync(app, "cat-old-groceries");
        var live = await CategoryAsync(app, "cat-groceries");
        Assert.Equal(("Groceries", true), (hidden.Name, hidden.IsHidden));
        Assert.Equal(("Groceries", false), (live.Name, live.IsHidden));
        Assert.NotEqual(hidden.GroupId, live.GroupId);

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

        await app.WithDbAsync(async db =>
        {
            var payment = (await db.Set<Account>().SingleAsync(a => a.ExternalId == "acct-visa")).PaymentCategoryId!.Value;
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
        app.X = ImportInternalCategoryTests.RealShape();
        app.X.Month("2026-12-01", ("cat-treats", -2_500));

        await app.ImportOk();

        var treats = await CategoryAsync(app, "cat-treats");
        Assert.Equal(-2_500, (await app.Api.Get("/api/budget/2026-12")).Figures(treats.Id).Cents("allocatedCents"));
        AssertNothingPlannedOrListed(await app.PreviewOk());
    }
}
