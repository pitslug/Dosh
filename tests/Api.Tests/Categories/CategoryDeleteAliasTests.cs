using System.Net;
using System.Text.Json;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Budgets;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// A category merged into keeps the merged category's import id as an alias (docs/SPEC.md 4.9, "Merging a category"), which is
/// how a later import finds it. Deleting it would drop the aliases with it and the import would bring the merged category back,
/// so the delete is refused while it holds any (409 <c>category_holds_merged_ids</c>), and nothing is removed. All names and ids
/// are invented.
/// </summary>
public class CategoryDeleteAliasTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    [Fact]
    public async Task A_category_holding_a_merged_categorys_import_id_cannot_be_deleted_and_keeps_its_aliases()
    {
        var source = await _api.NewCategory(BudgetKit.Name("Takeaway"));
        var targetName = BudgetKit.Name("Eating out");
        var target = await _api.NewCategory(targetName);
        var externalId = "cat-" + Guid.NewGuid().ToString("N")[..8];
        await host.WithDbAsync(async db =>
        {
            (await db.Set<Category>().SingleAsync(c => c.Id == source)).ExternalId = externalId;
            await db.SaveChangesAsync();
        });
        await _api.Ok(_api.Post($"/api/categories/{source}/merge", new { intoId = target }));

        var response = await _api.Delete($"/api/categories/{target}");

        Assert.Equal($"Other categories were merged into {targetName}, and a later import finds it through them, so it cannot be deleted. Merge it into another category instead: they go with it.",
            await TestApi.Problem(response, HttpStatusCode.Conflict));
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(CategoryService.HoldsMergedIdsCode, body.Str("code"));
        await host.WithDbAsync(async db =>
        {
            Assert.True(await db.Set<Category>().AnyAsync(c => c.Id == target));
            Assert.Equal(externalId, (await db.Set<CategoryAlias>().SingleAsync(a => a.CategoryId == target)).ExternalId);
        });
    }

    [Fact]
    public async Task A_category_merged_into_without_an_import_id_moving_is_deleted_as_before()
    {
        var source = await _api.NewCategory(BudgetKit.Name("Snacks"));
        var target = await _api.NewCategory(BudgetKit.Name("Treats"));
        await _api.Ok(_api.Post($"/api/categories/{source}/merge", new { intoId = target }));

        var response = await _api.Delete($"/api/categories/{target}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task A_category_delete_runs_in_a_serialisable_transaction()
    {
        using var app = new Undo.UndoApp();
        var category = await app.Api.NewCategory("Spare");
        app.Levels.Clear();

        Assert.Equal(HttpStatusCode.NoContent, (await app.Api.Delete($"/api/categories/{category}")).StatusCode);

        Assert.Equal([System.Data.IsolationLevel.Serializable], app.Levels.Seen);
    }

    /// <summary>
    /// A delete that read "no aliases" and a merge into that category committing before the delete's save: the delete is
    /// serialisable and the merge holds its target (a physical update of the row), so the delete fails (40001) and answers 409; the
    /// merged id stays. Needs two connections, so Postgres only (CI).
    /// </summary>
    [PostgresFact]
    public async Task A_delete_racing_a_merge_into_the_category_answers_409_and_the_merged_id_stays()
    {
        using var app = new Undo.UndoApp();
        var source = await app.Api.NewCategory("Takeaway");
        var target = await app.Api.NewCategory("Eating out");
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Category>().SingleAsync(c => c.Id == source)).ExternalId = "cat-race";
            await db.SaveChangesAsync();
        });
        HttpStatusCode? merged = null;
        app.Race.When = db => db.ChangeTracker.Entries<Category>().Any(e => e.Entity.Id == target && e.State == EntityState.Deleted);
        app.Race.Race = async () => merged = (await app.Api.Post($"/api/categories/{source}/merge", new { intoId = target })).StatusCode;

        var response = await app.Api.Delete($"/api/categories/{target}");

        Assert.True(app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, merged);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await app.WithDbAsync(async db => Assert.Equal("cat-race", (await db.Set<CategoryAlias>().SingleAsync(a => a.CategoryId == target)).ExternalId));
    }
}
