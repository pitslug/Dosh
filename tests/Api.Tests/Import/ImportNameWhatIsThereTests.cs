using Budgeting.Api.Categories;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// A re-run after "Name what is there" (docs/SPEC.md 4.9): the importer finds the category by its source id, which stays on
/// the category that now holds the history as a line item, so it plans nothing for categories and moves nothing back.
/// Synthetic export through the stub source.
/// </summary>
public class ImportNameWhatIsThereTests
{
    [Fact]
    public async Task A_rerun_after_naming_what_is_there_plans_no_category_change_and_leaves_the_line_item_where_it_is()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        await app.ImportOk();
        Category groceries = null!;
        await app.WithDbAsync(async db => groceries = await db.Set<Category>().AsNoTracking().SingleAsync(c => c.ExternalId == "cat-groceries"));

        var created = await app.Api.Ok(app.Api.Post("/api/categories",
            new { groupId = groceries.GroupId, parentId = groceries.Id, name = "Treats", holdExistingAs = "Weekly shop" }));
        var parentId = created.GetProperty("parentId").GetGuid();
        var named = await app.DumpAsync();

        var again = await app.PreviewOk();
        foreach (var kind in new[] { "accounts", "categoryGroups", "categories", "transactions", "allocations" })
            foreach (var what in new[] { "created", "updated", "deleted" })
                Assert.Equal(0, again.Count(kind, what));
        Assert.Empty(again.Items());
        await app.Api.Ok(app.Apply(again.Str("planHash")!));

        Assert.Equal(named, await app.DumpAsync());
        await app.WithDbAsync(async db =>
        {
            var row = await db.Set<Category>().SingleAsync(c => c.ExternalId == "cat-groceries");
            Assert.Equal((groceries.Id, "Weekly shop", (Guid?)parentId), (row.Id, row.Name, row.ParentId));
            Assert.Equal(1, await db.Set<Category>().CountAsync(c => c.Name == groceries.Name));
        });
    }
}
