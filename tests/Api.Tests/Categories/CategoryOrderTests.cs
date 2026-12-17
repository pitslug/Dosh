using System.Data.Common;
using System.Net;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Accounts;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Undo;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// A list of category groups, of a group's top-level categories or of a category's line items is ordered whole by
/// <c>PUT /category-groups/order</c> or <c>PUT /categories/order</c> (docs/SPEC.md 4.32): exactly the rows that place holds,
/// numbered 0, 1, 2 in the order sent, in one serialisable save that writes only the rows whose number changes; anything
/// else is 409 <c>order_changed</c> with nothing saved. Each test works in a budget of its own. Invented names.
/// </summary>
public class CategoryOrderTests(TestHost host) : IClassFixture<TestHost>
{
    private async Task<TestApi> NewBudgetAsync()
    {
        var api = new TestApi(host.CreateClient());
        return api.ForBudget(await BudgetKit.CreateBudgetAsync(api.Client, BudgetKit.Name("Order")));
    }

    private static async Task<List<Guid>> GroupIdsAsync(TestApi api) => (await api.Get("/api/categories")).EnumerateArray().Select(g => g.Id()).ToList();

    private static async Task<List<Guid>> TopLevelAsync(TestApi api, Guid group) =>
        (await api.Get("/api/categories")).EnumerateArray().Single(g => g.Id() == group).GetProperty("categories").EnumerateArray().Select(c => c.Id()).ToList();

    private static async Task<List<Guid>> ItemsAsync(TestApi api, Guid group, Guid parent) =>
        (await api.Get("/api/categories")).EnumerateArray().Single(g => g.Id() == group).GetProperty("categories").EnumerateArray()
            .Single(c => c.Id() == parent).GetProperty("items").EnumerateArray().Select(c => c.Id()).ToList();

    /// <summary>The list a place holds as the tree reads it (empty for a group or parent this budget does not have): what a client sends as <c>from</c>.</summary>
    private static async Task<List<Guid>> FromAsync(TestApi api, Guid groupId, Guid? parentId)
    {
        var g = (await api.Get("/api/categories")).EnumerateArray().FirstOrDefault(x => x.Id() == groupId);
        if (g.ValueKind == System.Text.Json.JsonValueKind.Undefined) return [];
        var top = g.GetProperty("categories").EnumerateArray().ToList();
        if (parentId is null) return top.Select(c => c.Id()).ToList();
        var parent = top.FirstOrDefault(c => c.Id() == parentId);
        return parent.ValueKind == System.Text.Json.JsonValueKind.Undefined ? [] : parent.GetProperty("items").EnumerateArray().Select(c => c.Id()).ToList();
    }

    private static async Task<HttpResponseMessage> PutCategories(TestApi api, Guid groupId, Guid? parentId, IEnumerable<Guid> ids) =>
        await api.Put("/api/categories/order", new { groupId, parentId, ids, from = await FromAsync(api, groupId, parentId) });

    private static async Task<HttpResponseMessage> PutGroups(TestApi api, IEnumerable<Guid> ids) =>
        await api.Put("/api/category-groups/order", new { ids, from = await GroupIdsAsync(api) });

    private async Task<Dictionary<Guid, int>> OrdersAsync(TestApi api)
    {
        var orders = new Dictionary<Guid, int>();
        await host.WithDbAsync(async db =>
        {
            orders = await db.Set<Category>().AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.SortOrder);
            foreach (var g in await db.Set<CategoryGroup>().AsNoTracking().ToListAsync()) orders[g.Id] = g.SortOrder;
        }, api.BudgetId);
        return orders;
    }

    private static async Task AssertChangedAsync(HttpResponseMessage response)
    {
        Assert.Equal(AccountOrderTests.ChangedText, await TestApi.Problem(response, HttpStatusCode.Conflict));
        Assert.Contains("\"code\":\"order_changed\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_group_order_numbers_every_group_payment_groups_included_in_the_order_sent()
    {
        var api = await NewBudgetAsync();
        await api.CreateGroup("Home");
        await api.CreateGroup("Fun");
        await api.CreateAccount("Wattle Card", group: "credit");
        var groups = await GroupIdsAsync(api);
        Assert.True(groups.Count >= 3);
        var reversed = Enumerable.Reverse(groups).ToList();

        Assert.Equal(HttpStatusCode.NoContent, (await PutGroups(api, reversed)).StatusCode);

        Assert.Equal(reversed, await GroupIdsAsync(api));
        var orders = await OrdersAsync(api);
        Assert.Equal(Enumerable.Range(0, reversed.Count), reversed.Select(id => orders[id]));
    }

    [Fact]
    public async Task A_category_order_numbers_the_groups_top_level_categories_hidden_ones_included()
    {
        var api = await NewBudgetAsync();
        var group = await api.CreateGroup("Home");
        var a = await api.CreateCategory(group, "Rent");
        var b = await api.CreateCategory(group, "Power");
        var c = await api.CreateCategory(group, "Water");
        await api.Ok(api.Patch($"/api/categories/{b}", new { isHidden = true }));
        await api.CreateCategory(group, "Phone line", parentId: c);

        Assert.Equal(HttpStatusCode.NoContent, (await PutCategories(api, group, null, new[] { c, b, a })).StatusCode);

        Assert.Equal([c, b, a], await TopLevelAsync(api, group));
        var orders = await OrdersAsync(api);
        Assert.Equal((0, 1, 2), (orders[c], orders[b], orders[a]));
    }

    [Fact]
    public async Task A_line_item_order_numbers_the_items_under_its_category()
    {
        var api = await NewBudgetAsync();
        var group = await api.CreateGroup("Car");
        var car = await api.CreateCategory(group, "Running costs");
        var fuel = await api.CreateCategory(group, "Fuel", parentId: car);
        var tyres = await api.CreateCategory(group, "Tyres", parentId: car);
        var rego = await api.CreateCategory(group, "Rego", parentId: car);

        Assert.Equal(HttpStatusCode.NoContent, (await PutCategories(api, group, car, new[] { rego, fuel, tyres })).StatusCode);

        Assert.Equal([rego, fuel, tyres], await ItemsAsync(api, group, car));
    }

    [Fact]
    public async Task An_order_missing_repeating_or_naming_a_row_from_elsewhere_is_409_and_saves_nothing()
    {
        var api = await NewBudgetAsync();
        var group = await api.CreateGroup("Home");
        var a = await api.CreateCategory(group, "Rent");
        var b = await api.CreateCategory(group, "Power");
        var item = await api.CreateCategory(group, "Gas line", parentId: b);
        var item2 = await api.CreateCategory(group, "Gas bottle", parentId: b);
        var otherGroup = await api.CreateGroup("Fun");
        var elsewhere = await api.CreateCategory(otherGroup, "Movies");
        var other = await NewBudgetAsync();
        var foreignGroup = await other.CreateGroup("Away");
        var foreign = await other.CreateCategory(foreignGroup, "Away rent");
        var groups = await GroupIdsAsync(api);
        var before = await OrdersAsync(api);

        // Top-level categories of the group.
        await AssertChangedAsync(await PutCategories(api, group, null, new[] { b }));
        await AssertChangedAsync(await PutCategories(api, group, null, new[] { b, a, b }));
        await AssertChangedAsync(await PutCategories(api, group, null, new[] { b, b }));
        await AssertChangedAsync(await PutCategories(api, group, null, new[] { b, a, item }));
        await AssertChangedAsync(await PutCategories(api, group, null, new[] { b, a, elsewhere }));
        await AssertChangedAsync(await PutCategories(api, group, null, new[] { b, a, foreign }));
        await AssertChangedAsync(await PutCategories(api, foreignGroup, null, new[] { foreign }));
        // Line items.
        await AssertChangedAsync(await PutCategories(api, group, b, new[] { item2 }));
        await AssertChangedAsync(await PutCategories(api, otherGroup, b, new[] { item2, item }));
        // Groups.
        await AssertChangedAsync(await PutGroups(api, groups.Skip(1)));
        await AssertChangedAsync(await PutGroups(api, groups.Append(groups[0])));
        await AssertChangedAsync(await PutGroups(api, groups.Append(foreignGroup)));

        Assert.Equal(before, await OrdersAsync(api));
    }

    [Fact]
    public async Task An_order_worked_out_from_a_stale_list_is_409_and_saves_nothing()
    {
        var api = await NewBudgetAsync();
        var group = await api.CreateGroup("Home");
        var a = await api.CreateCategory(group, "Rent");
        var b = await api.CreateCategory(group, "Power");
        var c = await api.CreateCategory(group, "Water");
        var car = await api.CreateCategory(group, "Running costs");
        var fuel = await api.CreateCategory(group, "Fuel", parentId: car);
        var tyres = await api.CreateCategory(group, "Tyres", parentId: car);
        await api.CreateGroup("Fun");
        var groups = await GroupIdsAsync(api);
        var before = await OrdersAsync(api);

        await AssertChangedAsync(await api.Put("/api/categories/order", new { groupId = group, parentId = (Guid?)null, ids = new[] { b, a, c, car }, from = new[] { a, c, b, car } }));
        await AssertChangedAsync(await api.Put("/api/categories/order", new { groupId = group, parentId = car, ids = new[] { tyres, fuel }, from = new[] { tyres, fuel } }));
        var reversed = Enumerable.Reverse(groups).ToList();
        await AssertChangedAsync(await api.Put("/api/category-groups/order", new { ids = reversed, from = reversed }));
        Assert.Equal(before, await OrdersAsync(api));
    }

    [Fact]
    public async Task An_order_with_no_ids_or_no_group_is_400()
    {
        var api = await NewBudgetAsync();
        var group = await api.CreateGroup("Home");
        var a = await api.CreateCategory(group, "Rent");

        await TestApi.Problem(await api.Put("/api/categories/order", new { groupId = group, ids = Array.Empty<Guid>() }), HttpStatusCode.BadRequest);
        await TestApi.Problem(await api.Put("/api/categories/order", new { groupId = group }), HttpStatusCode.BadRequest);
        await TestApi.Problem(await api.Put("/api/categories/order", new { ids = new[] { a } }), HttpStatusCode.BadRequest);
        await TestApi.Problem(await PutGroups(api, Array.Empty<Guid>()), HttpStatusCode.BadRequest);
        // The list as the client saw it is required (docs/SPEC.md 4.32).
        await TestApi.Problem(await api.Put("/api/categories/order", new { groupId = group, ids = new[] { a } }), HttpStatusCode.BadRequest);
        await TestApi.Problem(await api.Put("/api/category-groups/order", new { ids = new[] { group } }), HttpStatusCode.BadRequest);
        await TestApi.Problem(await api.Put("/api/category-groups/order", new { }), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Patch_still_sets_a_categorys_and_a_groups_sort_order()
    {
        var api = await NewBudgetAsync();
        var group = await api.CreateGroup("Home");
        var a = await api.CreateCategory(group, "Rent");

        Assert.Equal(7, (await api.Ok(api.Patch($"/api/categories/{a}", new { sortOrder = 7 }))).GetProperty("sortOrder").GetInt32());
        Assert.Equal(9, (await api.Ok(api.Patch($"/api/category-groups/{group}", new { sortOrder = 9 }))).GetProperty("sortOrder").GetInt32());
    }

    /// <summary>Records the text of every command the app sends.</summary>
    private sealed class Commands : DbCommandInterceptor
    {
        private readonly List<string> _texts = [];

        public List<string> Texts
        {
            get { lock (_texts) return [.. _texts]; }
        }

        public void Clear()
        {
            lock (_texts) _texts.Clear();
        }

        private void Add(DbCommand command)
        {
            lock (_texts) _texts.Add(command.CommandText);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Add(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Add(command);
            return ValueTask.FromResult(result);
        }
    }

    private static int Updates(IEnumerable<string> texts, string table) =>
        texts.Sum(t => t.Split($"UPDATE \"{table}\"").Length - 1);

    [Fact]
    public async Task An_order_writes_only_the_rows_whose_number_changes_in_one_serialisable_save()
    {
        var commands = new Commands();
        using var app = new UndoApp(commands);
        var api = app.Api;
        var group = await api.CreateGroup("Home");
        var a = await api.CreateCategory(group, "Rent");
        var b = await api.CreateCategory(group, "Power");
        var c = await api.CreateCategory(group, "Water");
        var d = await api.CreateCategory(group, "Phone");
        commands.Clear();
        app.Levels.Clear();

        // Swapping the middle two leaves the first and last where they are.
        await api.Ok(PutCategories(api, group, null, new[] { a, c, b, d }));

        Assert.Equal(2, Updates(commands.Texts, "Categories"));
        Assert.Equal([System.Data.IsolationLevel.Serializable], app.Levels.Seen);

        // Groups: once numbered, the same order again writes nothing.
        var groups = (await api.Get("/api/categories")).EnumerateArray().Select(g => g.Id()).ToList();
        await api.Ok(PutGroups(api, groups));
        commands.Clear();
        await api.Ok(PutGroups(api, groups));
        Assert.Equal(0, Updates(commands.Texts, "CategoryGroups"));
    }
}
