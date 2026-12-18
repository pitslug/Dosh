using System.Net;
using System.Text.Json;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Budget;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// The suggested list (owner, 19 December 2026; docs/SPEC.md 4.38): <c>POST /categories/starter</c> adds three groups and
/// thirteen categories, in order, in one serialisable save, to a budget with no category but payment categories. Each test has
/// its own database.
/// </summary>
public class StarterCategoriesTests
{
    private static readonly (string Group, string[] Categories)[] Expected =
    [
        ("Bills", ["Rent or mortgage", "Power", "Water", "Phone and internet", "Insurance", "Council rates"]),
        ("Everyday", ["Groceries", "Fuel and transport", "Eating out", "Household"]),
        ("Goals", ["Emergency fund", "Holiday", "Christmas and gifts"]),
    ];

    private static async Task<(int Status, string? Code, string? Detail)> RefusedAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        var body = JsonDocument.Parse(text).RootElement;
        return ((int)response.StatusCode, body.TryGetProperty("code", out var c) ? c.GetString() : null, body.GetProperty("detail").GetString());
    }

    private static async Task<List<(string Group, List<string> Categories)>> TreeAsync(TestApi api) =>
        (await api.Get("/api/categories")).EnumerateArray()
            .Where(g => g.GetProperty("systemKind").ValueKind == JsonValueKind.Null)
            .Select(g => (g.Str("name")!, g.GetProperty("categories").EnumerateArray().Select(c => c.Str("name")!).ToList()))
            .ToList();

    [Fact]
    public async Task A_budget_with_no_categories_gets_the_suggested_groups_and_categories_in_order_with_no_needs()
    {
        using var app = new FixedDateApp("2026-12-21");
        await GettingStartedKit.MakeNewAsync(app);

        var answer = await app.Api.Ok(app.Api.Post("/api/categories/starter", null));

        Assert.Equal(3, answer.GetProperty("groupCount").GetInt32());
        Assert.Equal(13, answer.GetProperty("categoryCount").GetInt32());
        var tree = await TreeAsync(app.Api);
        Assert.Equal(Expected.Select(e => e.Group), tree.Select(t => t.Group));
        for (var i = 0; i < Expected.Length; i++) Assert.Equal(Expected[i].Categories, tree[i].Categories);
        await app.WithDbAsync(async db =>
        {
            Assert.Equal(0, await db.Set<Need>().CountAsync());
            var all = await db.Set<Category>().ToListAsync();
            Assert.All(all, c => Assert.Equal((CategoryKind.Normal, false, (Guid?)null), (c.Kind, c.IsHidden, c.ParentId)));
        });

        var month = await app.Month("2026-12");
        Assert.True(month.GetProperty("gettingStarted").GetProperty("envelopes").GetBoolean());
        Assert.False(month.GetProperty("gettingStarted").GetProperty("offersSuggestedList").GetBoolean());
    }

    [Fact]
    public async Task A_budget_holding_only_a_cards_payment_category_gets_the_list_after_its_payment_group()
    {
        using var app = new FixedDateApp("2026-12-19");
        await app.Api.CreateAccount("Visa", group: "credit", openingCents: -10_000, asAt: "2026-12-01");

        await app.Api.Ok(app.Api.Post("/api/categories/starter", null));

        var groups = (await app.Api.Get("/api/categories")).EnumerateArray().ToList();
        Assert.Equal("cardPayments", groups[0].Str("systemKind"));
        Assert.Equal(["Bills", "Everyday", "Goals"], groups.Skip(1).Select(g => g.Str("name")));
    }

    [Fact]
    public async Task A_budget_with_any_category_of_its_own_is_refused_and_nothing_is_added()
    {
        using var app = new FixedDateApp("2026-12-19");
        var old = await app.Api.NewCategory("Fax line");
        await app.Api.Ok(app.Api.Patch($"/api/categories/{old}", new { isHidden = true }));

        var refused = await RefusedAsync(await app.Api.Post("/api/categories/starter", null));

        Assert.Equal((409, "starter_has_categories", "This budget already has categories, so the suggested list was not added. Add more in Categories."), refused);
        await app.WithDbAsync(async db => Assert.Equal(1, await db.Set<Category>().CountAsync()));
    }

    [Fact]
    public async Task A_second_press_is_refused_because_the_first_added_categories()
    {
        using var app = new FixedDateApp("2026-12-19");
        await app.Api.Ok(app.Api.Post("/api/categories/starter", null));

        var refused = await RefusedAsync(await app.Api.Post("/api/categories/starter", null));

        Assert.Equal((409, "starter_has_categories"), (refused.Status, refused.Code));
        await app.WithDbAsync(async db => Assert.Equal(3, await db.Set<CategoryGroup>().CountAsync()));
    }

    [Fact]
    public async Task A_name_a_payment_category_already_uses_is_refused_by_the_one_name_rule_and_nothing_is_added()
    {
        using var app = new FixedDateApp("2026-12-19");
        await app.Api.CreateAccount("Power", group: "credit", openingCents: 0, asAt: "2026-12-01");

        var refused = await RefusedAsync(await app.Api.Post("/api/categories/starter", null));

        Assert.Equal(409, refused.Status);
        Assert.StartsWith("There is already a category called Power", refused.Detail);
        await app.WithDbAsync(async db =>
        {
            Assert.Equal(1, await db.Set<Category>().CountAsync());
            Assert.Equal(1, await db.Set<CategoryGroup>().CountAsync());
        });
    }

    [Fact]
    public async Task A_budget_from_before_the_cut_over_with_no_categories_may_still_take_the_list()
    {
        // Only the card is for new budgets (docs/SPEC.md 4.38); the write keeps its own rule.
        using var app = new FixedDateApp("2026-12-21");
        await GettingStartedKit.MakeNewAsync(app, GettingStartedKit.CutOver.AddDays(-100));

        Assert.Equal(13, (await app.Api.Ok(app.Api.Post("/api/categories/starter", null))).GetProperty("categoryCount").GetInt32());
    }

    [Fact]
    public async Task The_list_reads_the_categories_and_groups_once_not_once_per_name()
    {
        var counter = new Budgeting.Api.Tests.Reports.ReportReadCostTests.CommandCounter();
        using var app = new FixedDateApp("2026-12-21", counter);
        await app.Api.CreateAccount("Visa", group: "credit", openingCents: 0, asAt: "2026-12-01");
        counter.Commands.Clear();
        counter.Count = 0;
        counter.Counting = true;
        await app.Api.Ok(app.Api.Post("/api/categories/starter", null));
        counter.Counting = false;

        var reads = counter.Commands.ToList();
        var text = string.Join("\n---\n", reads);
        Assert.True(reads.Count(c => c.Contains("FROM \"Categories\"", StringComparison.Ordinal)) == 1, text);
        Assert.True(reads.Count(c => c.Contains("FROM \"CategoryGroups\"", StringComparison.Ordinal)) == 1, text);
    }

    [Fact]
    public async Task The_list_is_added_in_one_serialisable_transaction()
    {
        var levels = new TransactionLevels();
        using var app = new FixedDateApp("2026-12-19", levels);
        await app.Api.Get("/api/categories");
        lock (levels.Seen) levels.Seen.Clear();

        await app.Api.Ok(app.Api.Post("/api/categories/starter", null));

        Assert.Equal([System.Data.IsolationLevel.Serializable], levels.Seen);
    }

    /// <summary>Records the isolation level of every database transaction the app begins.</summary>
    private sealed class TransactionLevels : Microsoft.EntityFrameworkCore.Diagnostics.DbTransactionInterceptor
    {
        public List<System.Data.IsolationLevel> Seen { get; } = [];

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbTransaction>> TransactionStartingAsync(
            System.Data.Common.DbConnection connection, Microsoft.EntityFrameworkCore.Diagnostics.TransactionStartingEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbTransaction> result, CancellationToken cancellationToken = default)
        {
            lock (Seen) Seen.Add(eventData.IsolationLevel);
            return ValueTask.FromResult(result);
        }
    }
}
