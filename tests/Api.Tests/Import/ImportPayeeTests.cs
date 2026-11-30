using System.Net;
using System.Text.Json;
using Budgeting.Api.Import.Ynab;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// The importer and managed payees (docs/SPEC.md 4.12, "The importer"): the import hash covers a row's payee by id, a planned
/// row names an existing payee by id or a new one by name, and a name removed or a payee merged between preview and apply
/// never lands a row on a payee the owner did not see. Through the API with the stub source; all data invented.
/// </summary>
public class ImportPayeeTests
{
    private static async Task<ImportApp> ImportedAsync()
    {
        var app = new ImportApp();
        app.X = ExportBuilder.Household();
        await app.ImportOk();
        return app;
    }

    private static async Task<Transaction> RowAsync(ImportApp app, string sourceId)
    {
        Transaction? row = null;
        await app.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.ImportId == "ynab:" + sourceId));
        return row!;
    }

    private static async Task<Guid> PayeeAsync(ImportApp app, string name) =>
        (await app.Api.Get("/api/payees?query=" + Uri.EscapeDataString(name))).EnumerateArray().Single(p => p.Str("name") == name).Id();

    private static async Task MergeAsync(ImportApp app, string from, string into) =>
        await app.Api.Ok(app.Api.Post($"/api/payees/{await PayeeAsync(app, from)}/merge", new { intoId = await PayeeAsync(app, into) }));

    private static async Task RemoveOtherNameAsync(ImportApp app, string payee, string otherName)
    {
        var id = await PayeeAsync(app, payee);
        var entry = (await app.Api.Get("/api/payees/all")).EnumerateArray().Single(p => p.Id() == id);
        var name = entry.GetProperty("otherNames").EnumerateArray().Single(n => n.Str("name") == otherName).Id();
        await app.Api.Ok(app.Api.Delete($"/api/payees/{id}/names/{name}"));
    }

    private static void AssertNothingPlannedOrListed(JsonElement report)
    {
        Assert.Empty(report.GetProperty("items").EnumerateArray());
        foreach (var kind in new[] { "accounts", "categoryGroups", "categories", "transactions", "allocations" })
            foreach (var what in new[] { "created", "updated", "deleted", "leftAlone" })
                Assert.True(report.Count(kind, what) == 0, $"{kind} {what}: {report.Count(kind, what)}");
    }

    [Fact]
    public async Task After_a_rename_an_unchanged_rerun_plans_no_writes_and_lists_nothing()
    {
        using var app = await ImportedAsync();
        await app.Api.Ok(app.Api.Patch($"/api/payees/{await PayeeAsync(app, "Bakery")}", new { name = "Village Bakery" }));
        await app.Api.Ok(app.Api.Patch($"/api/payees/{await PayeeAsync(app, "Big Shop")}", new { name = "big shop" }));

        AssertNothingPlannedOrListed(await app.PreviewOk());
    }

    [Fact]
    public async Task After_a_merge_an_unchanged_rerun_plans_no_writes_and_lists_nothing()
    {
        using var app = await ImportedAsync();
        await MergeAsync(app, "Bakery", "Grocer");
        await MergeAsync(app, "Big Shop", "Corner Shop");

        AssertNothingPlannedOrListed(await app.PreviewOk());
    }

    [Fact]
    public async Task A_merged_split_row_and_its_lines_stay_untouched_so_a_change_in_the_source_still_updates_it()
    {
        using var app = await ImportedAsync();
        var splitSource = app.X.Subtransactions.First().TransactionId!;
        await MergeAsync(app, "Big Shop", "Corner Shop");

        app.X.Set(splitSource, nameof(YnabTransaction.Memo), "memo from the source");
        var report = await app.ImportOk();

        Assert.Equal((1, 0), (report.Count("transactions", "updated"), report.Count("transactions", "leftAlone")));
        var row = await RowAsync(app, splitSource);
        Assert.Equal(("memo from the source", (Guid?)await PayeeAsync(app, "Corner Shop")), (row.Memo, row.PayeeId));
    }

    [Fact]
    public async Task A_row_edited_here_before_a_merge_stays_edited_after_it()
    {
        using var app = await ImportedAsync();
        var bakery = await RowAsync(app, "tx-bakery");
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{bakery.Id}", new { memo = "edited here" }));
        await MergeAsync(app, "Bakery", "Grocer");

        var report = await app.ImportOk();

        Assert.Equal(1, report.Count("transactions", "leftAlone"));
        Assert.Contains(report.Items("left-edited-here"), i => i.Str("sourceId") == "tx-bakery");
        Assert.Equal("edited here", (await RowAsync(app, "tx-bakery")).Memo);
    }

    [Fact]
    public async Task A_hand_change_of_a_rows_payee_is_listed_as_edited_here()
    {
        using var app = await ImportedAsync();
        var bakery = await RowAsync(app, "tx-bakery");
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{bakery.Id}", new { payeeName = "Grocer" }));

        var report = await app.PreviewOk();

        var item = Assert.Single(report.Items("left-edited-here"));
        Assert.Equal("tx-bakery", item.Str("sourceId"));
        Assert.Contains("payee", item.Str("text"));
    }

    [Fact]
    public async Task A_new_source_row_whose_name_is_an_other_name_lands_on_that_payee()
    {
        using var app = await ImportedAsync();
        await MergeAsync(app, "Bakery", "Grocer");
        app.X.Tx("acct-everyday", -1_100, "2026-11-15", payee: "Bakery", categoryId: "cat-groceries", id: "tx-bakery-again");

        var report = await app.ImportOk();

        Assert.Equal(1, report.Count("transactions", "created"));
        Assert.Equal(await PayeeAsync(app, "Grocer"), (await RowAsync(app, "tx-bakery-again")).PayeeId);
        Assert.Single((await app.Api.Get("/api/payees?query=bakery")).EnumerateArray());
    }

    [Fact]
    public async Task A_rerun_after_removing_an_other_name_moves_the_untouched_rows_to_a_new_payee_of_that_name()
    {
        using var app = await ImportedAsync();
        await MergeAsync(app, "Bakery", "Grocer");
        var grocer = await PayeeAsync(app, "Grocer");
        await RemoveOtherNameAsync(app, "Grocer", "Bakery");

        var report = await app.ImportOk();

        Assert.Equal(1, report.Count("transactions", "updated"));
        var bakery = await PayeeAsync(app, "Bakery");
        Assert.NotEqual(grocer, bakery);
        Assert.Equal(bakery, (await RowAsync(app, "tx-bakery")).PayeeId);
        Assert.Equal(grocer, (await RowAsync(app, "tx-groceries")).PayeeId);
        AssertNothingPlannedOrListed(await app.PreviewOk());
    }

    [Fact]
    public async Task Removing_a_name_between_preview_and_apply_is_refused_and_applies_nothing()
    {
        using var app = await ImportedAsync();
        await MergeAsync(app, "Bakery", "Grocer");
        app.X.Tx("acct-everyday", -1_100, "2026-11-15", payee: "Bakery", categoryId: "cat-groceries", id: "tx-bakery-again");
        var preview = await app.PreviewOk();
        Assert.Equal(1, preview.Count("transactions", "created"));
        await RemoveOtherNameAsync(app, "Grocer", "Bakery");
        var before = await app.DumpAsync();

        var response = await app.Apply(preview.Str("planHash")!);

        await TestApi.Problem(response, HttpStatusCode.Conflict);
        Assert.Equal(before, await app.DumpAsync());
    }

    [Fact]
    public async Task A_merge_racing_an_import_that_lands_a_row_on_the_merged_payee_makes_the_import_fail_and_apply_nothing()
    {
        using var app = await ImportedAsync();
        app.X.Tx("acct-everyday", -1_100, "2026-11-15", payee: "Bakery", categoryId: "cat-groceries", id: "tx-bakery-again");
        var preview = await app.PreviewOk();
        var bakery = await PayeeAsync(app, "Bakery");
        var grocer = await PayeeAsync(app, "Grocer");
        app.BeforeTransaction.Race = async () => await app.Api.Ok(app.Api.Post($"/api/payees/{bakery}/merge", new { intoId = grocer }));

        var response = await app.Apply(preview.Str("planHash")!);

        Assert.True(app.BeforeTransaction.Ran);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await app.WithDbAsync(async db => Assert.False(await db.Set<Transaction>().AnyAsync(t => t.ImportId == "ynab:tx-bakery-again")));
        Assert.Equal(grocer, (await RowAsync(app, "tx-bakery")).PayeeId);
    }
}
