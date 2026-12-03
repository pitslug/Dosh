using System.Net;
using System.Text.Json;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Budgets;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// docs/SPEC.md 4.9. "Category names": with several categories of the name a person types, the refusal names the first in
/// group order, then categories before line items, then sort order. Twins are stored directly through the database, since
/// no person can make them. "Moving a category": five rows of the refusal table. The host is shared, so every test uses
/// names of its own. All names are invented.
/// </summary>
public class CategoryNameTwinOrderAndMoveRefusalTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private static string Taken(string name, string where) => $"There is already a category called {name} (in {where}). Names are used once.";

    private Task<HttpResponseMessage> Add(Guid groupId, string name) => _api.Post("/api/categories", new { groupId, name });

    private async Task<Guid> StoreGroup(string name, int sortOrder)
    {
        var group = new CategoryGroup { Name = name, SortOrder = sortOrder };
        await host.WithDbAsync(async db =>
        {
            db.Add(group);
            await db.SaveChangesAsync();
        });
        return group.Id;
    }

    private async Task StoreCategories(params Category[] categories) =>
        await host.WithDbAsync(async db =>
        {
            db.AddRange(categories);
            await db.SaveChangesAsync();
        });

    private async Task<Category> Stored(Guid id)
    {
        Category? found = null;
        await host.WithDbAsync(async db => found = await db.Set<Category>().AsNoTracking().SingleAsync(c => c.Id == id));
        return found!;
    }

    // ---- Which twin a refusal names ----

    [Fact]
    public async Task With_twins_in_two_groups_the_refusal_names_the_one_in_the_group_shown_first()
    {
        var name = BudgetKit.Name("Twin rates");
        var earlyName = BudgetKit.Name("Early group");
        var early = await StoreGroup(earlyName, 1);
        var late = await StoreGroup(BudgetKit.Name("Late group"), 2);
        // The later group's twin has the lower sort order and is stored first: only the group order names the other.
        await StoreCategories(
            new Category { GroupId = late, Name = name.ToUpperInvariant(), SortOrder = 0 },
            new Category { GroupId = early, Name = name, SortOrder = 9 });

        var detail = await TestApi.Problem(await Add(late, name), HttpStatusCode.Conflict);

        Assert.Equal(Taken(name, earlyName), detail);
    }

    [Fact]
    public async Task With_a_category_and_a_line_item_as_twins_in_one_group_the_refusal_names_the_category()
    {
        var name = BudgetKit.Name("Twin fees");
        var groupName = BudgetKit.Name("Fees group");
        var group = await StoreGroup(groupName, 3);
        var holder = new Category { GroupId = group, Name = BudgetKit.Name("Fee holder"), SortOrder = 1 };
        await StoreCategories(holder);
        // The line item has the lower sort order: only "categories before line items" names the category.
        await StoreCategories(
            new Category { GroupId = group, ParentId = holder.Id, Name = name.ToUpperInvariant(), SortOrder = 0 },
            new Category { GroupId = group, Name = name, SortOrder = 9 });

        var detail = await TestApi.Problem(await Add(group, name), HttpStatusCode.Conflict);

        Assert.Equal(Taken(name, groupName), detail);
    }

    [Fact]
    public async Task With_two_category_twins_in_one_group_the_refusal_names_the_one_with_the_lower_sort_order()
    {
        var name = BudgetKit.Name("Twin tolls");
        var groupName = BudgetKit.Name("Tolls group");
        var group = await StoreGroup(groupName, 4);
        // The twin with the higher sort order gets the lower id, so a tie broken on id alone would name it.
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() }.Order().ToArray();
        await StoreCategories(
            new Category { Id = ids[0], GroupId = group, Name = name.ToUpperInvariant(), SortOrder = 8 },
            new Category { Id = ids[1], GroupId = group, Name = name, SortOrder = 2 });

        var detail = await TestApi.Problem(await Add(group, name), HttpStatusCode.Conflict);

        Assert.Equal(Taken(name, groupName), detail);
    }

    // ---- Moving a category: five rows of the refusal table ----

    private Task<HttpResponseMessage> Move(Guid id, object body) => _api.Patch($"/api/categories/{id}", body);

    private async Task AssertUnmoved(Guid id, Guid groupId, Guid? parentId)
    {
        var stored = await Stored(id);
        Assert.Equal((groupId, parentId), (stored.GroupId, stored.ParentId));
    }

    [Fact]
    public async Task Moving_under_an_unknown_parent_is_refused()
    {
        var group = await _api.CreateGroup(BudgetKit.Name("Move unknown parent"));
        var mover = await _api.CreateCategory(group, BudgetKit.Name("Mover one"));
        var unknown = Guid.NewGuid();

        var detail = await TestApi.Problem(await Move(mover, new { parentId = unknown }), HttpStatusCode.BadRequest);

        Assert.Equal($"There is no category with id {unknown}.", detail);
        await AssertUnmoved(mover, group, null);
    }

    [Fact]
    public async Task Moving_under_a_line_item_is_refused()
    {
        var group = await _api.CreateGroup(BudgetKit.Name("Move under item"));
        var top = await _api.CreateCategory(group, BudgetKit.Name("Top two"));
        var itemName = BudgetKit.Name("Item two");
        var item = await _api.CreateCategory(group, itemName, top);
        var mover = await _api.CreateCategory(group, BudgetKit.Name("Mover two"));

        var detail = await TestApi.Problem(await Move(mover, new { parentId = item }), HttpStatusCode.BadRequest);

        Assert.Equal($"{itemName} is already a line item. Categories nest one level only.", detail);
        await AssertUnmoved(mover, group, null);
    }

    [Fact]
    public async Task A_group_sent_beside_a_parent_in_another_group_is_refused()
    {
        var home = await _api.CreateGroup(BudgetKit.Name("Move home"));
        var away = await _api.CreateGroup(BudgetKit.Name("Move away"));
        var parent = await _api.CreateCategory(away, BudgetKit.Name("Parent three"));
        var mover = await _api.CreateCategory(home, BudgetKit.Name("Mover three"));

        var detail = await TestApi.Problem(await Move(mover, new { parentId = parent, groupId = home }), HttpStatusCode.BadRequest);

        Assert.Equal("A line item must be in the same group as the category that holds it.", detail);
        await AssertUnmoved(mover, home, null);
    }

    [Fact]
    public async Task An_empty_group_is_refused()
    {
        var group = await _api.CreateGroup(BudgetKit.Name("Move null group"));
        var mover = await _api.CreateCategory(group, BudgetKit.Name("Mover four"));

        var detail = await TestApi.Problem(await _api.Send(HttpMethod.Patch, $"/api/categories/{mover}", "{\"groupId\":null}"), HttpStatusCode.BadRequest);

        Assert.Equal("groupId cannot be empty.", detail);
        await AssertUnmoved(mover, group, null);
    }

    [Fact]
    public async Task Moving_to_an_unknown_group_is_refused()
    {
        var group = await _api.CreateGroup(BudgetKit.Name("Move unknown group"));
        var mover = await _api.CreateCategory(group, BudgetKit.Name("Mover five"));
        var unknown = Guid.NewGuid();

        var detail = await TestApi.Problem(await Move(mover, new { groupId = unknown }), HttpStatusCode.BadRequest);

        Assert.Equal($"There is no category group with id {unknown}.", detail);
        await AssertUnmoved(mover, group, null);
    }
}
