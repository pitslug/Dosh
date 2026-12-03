using System.Data;
using System.Net;
using Budgeting.Api.Categories;
using Budgeting.Api.Import;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Ingest;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// The import's apply runs in one serialisable transaction (SPEC 4.11), as every other allocation writer does, so it
/// cannot interleave with fund underfunded (which hands out the Unallocated the import's allocations take) or with a line
/// item added under a category it lands rows on. The races are interleaved by hand at the apply's own saves, with the
/// other writer on its own connection, so they need Postgres and run in CI; what they rest on, the isolation the apply asks
/// for, is shown on any database. All data is invented.
/// </summary>
public class ImportSerialisableTests
{
    [Fact]
    public async Task The_apply_runs_in_a_serialisable_transaction()
    {
        var levels = new TransactionLevels();
        using var app = new ImportApp(extra: [levels]);
        app.X = ExportBuilder.Household();
        var preview = await app.PreviewOk();
        levels.Clear();

        await app.Api.Ok(app.Apply(preview.Str("planHash")!));

        Assert.Equal([IsolationLevel.Serializable], levels.Seen);
    }

    private static async Task<Guid> CategoryAsync(ImportApp app, string externalId)
    {
        var id = Guid.Empty;
        await app.WithDbAsync(async db => id = (await db.Set<Category>().SingleAsync(c => c.ExternalId == externalId)).Id);
        return id;
    }

    [PostgresFact]
    public async Task Fund_underfunded_landing_inside_an_apply_that_adds_allocations_makes_the_apply_answer_try_again()
    {
        // Fund underfunded hands out all of Unallocated to Fun while the apply, which planned before it, adds 400.00 to
        // October. Were both to land, Unallocated would be 400.00 below zero, which fund underfunded never leaves it.
        var race = new RaceBeforeSave();
        using var app = new ImportApp(extra: [race]);
        app.X = ExportBuilder.Household();
        await app.ImportOk();
        var fun = await CategoryAsync(app, "cat-fun");
        await app.Api.Ok(app.Api.Put($"/api/categories/{fun}/need", new { kind = "monthly", amountCents = 2_000_000_00L }));
        app.X.Month("2026-10-01", ("cat-fun", 40_000));
        var preview = await app.PreviewOk(replaceAllocations: true);
        HttpStatusCode? funded = null;
        race.When = db => db.ChangeTracker.Entries<Allocation>().Any(e => e.State == EntityState.Added && e.Entity.Month == 202610);
        race.Race = async () => funded = (await app.Api.Post("/api/budget/2026-11/fund-underfunded", new { categoryIds = new[] { fun } })).StatusCode;

        var apply = await app.Apply(preview.Str("planHash")!, replaceAllocations: true);

        Assert.True(race.Ran);
        Assert.Equal(HttpStatusCode.OK, funded);
        Assert.Equal(ImportFeature.TryAgain, await TestApi.Problem(apply, HttpStatusCode.Conflict));
        Assert.Equal(0, (await app.Api.Get("/api/budget/2026-11")).Cents("unallocatedCents"));
        await app.WithDbAsync(async db => Assert.False(await db.Set<Allocation>().AnyAsync(a => a.Month == 202610)));
    }

    [PostgresFact]
    public async Task A_category_moved_under_another_while_the_apply_lands_a_row_on_that_one_makes_the_apply_answer_try_again()
    {
        var race = new RaceBeforeSave();
        using var app = new ImportApp(extra: [race]);
        app.X = ExportBuilder.Household();
        var spending = app.X.Groups.Single(g => g.Name == "Spending").Id!;
        app.X.Category(spending, "Hobbies", id: "cat-hobbies");
        app.X.Category(spending, "Model kits", id: "cat-kits");
        await app.ImportOk();
        var hobbies = await CategoryAsync(app, "cat-hobbies");
        var kits = await CategoryAsync(app, "cat-kits");
        app.X.Tx("acct-everyday", -1_200, "2026-11-14", payee: "Craft Shop", categoryId: "cat-hobbies", id: "tx-hobby");
        var preview = await app.PreviewOk();
        HttpStatusCode? moved = null;
        race.When = db => db.ChangeTracker.Entries<Transaction>().Any(e => e.State == EntityState.Added && e.Entity.CategoryId == hobbies);
        race.Race = async () => moved = (await app.Api.Patch($"/api/categories/{kits}", new { parentId = hobbies })).StatusCode;

        var apply = await app.Apply(preview.Str("planHash")!);

        Assert.True(race.Ran);
        Assert.Equal(HttpStatusCode.OK, moved);
        Assert.Equal(ImportFeature.TryAgain, await TestApi.Problem(apply, HttpStatusCode.Conflict));
        await app.WithDbAsync(async db => Assert.False(await db.Set<Transaction>().AnyAsync(t => t.CategoryId == hobbies)));
    }

    [PostgresFact]
    public async Task A_line_item_added_under_a_category_while_the_apply_lands_a_row_on_it_makes_the_apply_answer_try_again()
    {
        var race = new RaceBeforeSave();
        using var app = new ImportApp(extra: [race]);
        app.X = ExportBuilder.Household();
        var spending = app.X.Groups.Single(g => g.Name == "Spending").Id!;
        app.X.Category(spending, "Hobbies", id: "cat-hobbies");
        await app.ImportOk();
        var hobbies = await CategoryAsync(app, "cat-hobbies");
        Guid group = Guid.Empty;
        await app.WithDbAsync(async db => group = (await db.Set<Category>().SingleAsync(c => c.Id == hobbies)).GroupId);
        app.X.Tx("acct-everyday", -1_200, "2026-11-14", payee: "Craft Shop", categoryId: "cat-hobbies", id: "tx-hobby");
        var preview = await app.PreviewOk();
        HttpStatusCode? added = null;
        race.When = db => db.ChangeTracker.Entries<Transaction>().Any(e => e.State == EntityState.Added && e.Entity.CategoryId == hobbies);
        race.Race = async () => added = (await app.Api.Post("/api/categories", new { groupId = group, name = "Model kits", parentId = hobbies })).StatusCode;

        var apply = await app.Apply(preview.Str("planHash")!);

        Assert.True(race.Ran);
        Assert.Equal(HttpStatusCode.OK, added);
        Assert.Equal(ImportFeature.TryAgain, await TestApi.Problem(apply, HttpStatusCode.Conflict));
        await app.WithDbAsync(async db =>
        {
            Assert.False(await db.Set<Transaction>().AnyAsync(t => t.CategoryId == hobbies));
            Assert.True(await db.Set<Category>().AnyAsync(c => c.ParentId == hobbies));
        });
    }
}
