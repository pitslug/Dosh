using System.Net;
using System.Text.Json;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Import;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Undo;

/// <summary>Undo and an import from YNAB (docs/SPEC.md 4.14, "Tombstones" and "Imports and payees"), with the stub source.</summary>
public class UndoImportTests
{
    private static async Task<ImportApp> ImportedAsync()
    {
        var app = new ImportApp { X = ExportBuilder.Household() };
        await app.ImportOk();
        return app;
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

    private static Task<HttpResponseMessage> Undo(ImportApp app, Guid step) => app.Api.Post($"/api/undo-steps/{step}/undo", null);

    [Fact]
    public async Task An_import_run_between_a_delete_and_its_undo_and_again_after_lists_nothing_wrong()
    {
        using var app = await ImportedAsync();
        var bakery = await RowAsync(app, "tx-bakery");
        var delete = UndoApp.StepOf(await app.Api.Ok(app.Api.Delete($"/api/transactions/{bakery.Id}")));
        await app.ImportOk();
        await app.WithDbAsync(async db => Assert.False(await db.Set<Transaction>().AnyAsync(t => t.ImportId == "ynab:tx-bakery")));

        await app.Api.Ok(Undo(app, delete));

        await app.WithDbAsync(async db => Assert.False(await db.Set<ImportTombstone>().AnyAsync()));
        Assert.Equal(bakery.Id, (await RowAsync(app, "tx-bakery")).Id);
        AssertNothingPlannedOrListed(await app.PreviewOk());
    }

    [Fact]
    public async Task Undoing_an_edit_of_an_imported_row_makes_it_untouched_again()
    {
        using var app = await ImportedAsync();
        var bakery = await RowAsync(app, "tx-bakery");
        var edit = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{bakery.Id}", new { memo = "sourdough" })));
        Assert.NotEqual(0, (await app.PreviewOk()).Count("transactions", "leftAlone"));

        await app.Api.Ok(Undo(app, edit));

        Assert.Equal(bakery.ImportHash, (await RowAsync(app, "tx-bakery")).ImportHash);
        AssertNothingPlannedOrListed(await app.PreviewOk());
    }

    [Fact]
    public async Task An_import_that_updates_a_row_makes_a_step_on_it_stale()
    {
        using var app = await ImportedAsync();
        var bakery = await RowAsync(app, "tx-bakery");
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{bakery.Id}", new { memo = "sourdough" }));
        // Edited back by hand: the row is untouched again by the import's measure, so the import may update it.
        var back = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{bakery.Id}", new { memo = "bread" })));
        app.X.Set("tx-bakery", "Amount", -3_400L * 10);
        await app.ImportOk();
        Assert.Equal(-3_400, (await RowAsync(app, "tx-bakery")).AmountCents);

        Assert.Equal("This was changed afterwards, so it cannot be undone.",
            await UndoApp.Refused(await Undo(app, back), HttpStatusCode.Conflict, "undo_stale"));
        Assert.Equal(-3_400, (await RowAsync(app, "tx-bakery")).AmountCents);
    }

    [Fact]
    public async Task An_import_that_writes_an_allocation_makes_an_allocation_step_on_it_stale()
    {
        using var app = await ImportedAsync();
        var groceries = Guid.Empty;
        await app.WithDbAsync(async db => groceries = (await db.Set<Category>().SingleAsync(c => c.ExternalId == "cat-groceries")).Id);
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{groceries}", new { allocatedCents = 40_000 })));
        app.X.Months.Clear();
        app.X.Month("2026-11-01", ("cat-groceries", 35_000), ("cat-fun", 5_000));

        await app.ImportOk(replaceAllocations: true);

        Assert.Equal("This was changed afterwards, so it cannot be undone.",
            await UndoApp.Refused(await Undo(app, step), HttpStatusCode.Conflict, "undo_stale"));
    }
}
