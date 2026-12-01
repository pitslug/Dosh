using System.Net;
using Budgeting.Api.Import.Ynab;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// An import's apply costs time in proportion to what it writes (SPEC 4.11, "Cost"): change detection inside the import is
/// manual, so it scans the tracked rows a fixed number of times, not once or more per row; and the lookups known before the
/// rows are written are made once. Checked by counting, never by timing. Also: revisions behave exactly as before, and a
/// held row changed by another request still fails the apply (holds are judged at the apply's first save, while detection
/// is still automatic; the rows are written later, with detection manual).
/// </summary>
public class ImportApplyCostTests
{
    private static async Task<(int Created, int Commands, int Queries, int Detects)> FirstImportCostAsync(int size)
    {
        var counter = new ApplyCostCounter();
        using var app = new ImportApp(extra: [counter], quietLogs: true);
        app.X = ImportScaleKit.Household(size);
        var preview = await app.PreviewOk();
        counter.Reset();
        counter.Armed = true;
        var applied = await app.Api.Ok(app.Apply(preview.Str("planHash")!));
        counter.Armed = false;
        Assert.True(applied.GetProperty("applied").GetBoolean());
        return (applied.Count("transactions", "created"), counter.Commands, counter.Queries, counter.Detects);
    }

    [Fact]
    public async Task A_first_import_twice_the_size_scans_the_tracked_rows_no_more_often_and_asks_the_database_little_more_per_row()
    {
        var small = await FirstImportCostAsync(150);
        var large = await FirstImportCostAsync(300);
        AssertLinear(small, large);
    }

    /// <summary>
    /// A re-run adding new rows to accounts already here: the stored import ids and tombstones of those accounts are read
    /// once (the covered branch of <c>ImportLookups</c>), not asked about row by row.
    /// </summary>
    [Fact]
    public async Task A_rerun_adding_twice_the_rows_to_accounts_already_here_scans_no_more_often_and_asks_the_database_little_more_per_row()
    {
        var small = await RerunCostAsync(120);
        var large = await RerunCostAsync(240);
        AssertLinear(small, large);
    }

    /// <summary>Imports a small household, then measures the apply of a re-run adding <paramref name="newRows"/> rows (a fifth of them transfers) to its open cash accounts.</summary>
    private static async Task<(int Created, int Commands, int Queries, int Detects)> RerunCostAsync(int newRows)
    {
        var counter = new ApplyCostCounter();
        using var app = new ImportApp(extra: [counter], quietLogs: true);
        var x = ImportScaleKit.Household(150);
        app.X = x;
        await app.ImportOk();
        string[] names = ["Everyday", "Bills", "Joint", "Holiday", "Wallet"];
        var accounts = names.Select(n => x.Accounts.Single(a => a.Name == n).Id!).ToArray();
        for (var i = 0; i < newRows; i++)
        {
            var day = $"2026-11-{1 + i % 19:D2}";
            if (i % 5 == 4) x.Transfer(accounts[i % accounts.Length], accounts[(i + 1) % accounts.Length], -(1_000 + i), day);
            else x.Tx(accounts[i % accounts.Length], -(500 + i), day, payee: $"Invented Payee {1 + i % 5:D3}", categoryId: $"cat-g1-c{1 + i % 8}");
        }
        var preview = await app.PreviewOk();
        counter.Reset();
        counter.Armed = true;
        var applied = await app.Api.Ok(app.Apply(preview.Str("planHash")!));
        counter.Armed = false;
        Assert.Equal((false, newRows), (applied.GetProperty("firstImport").GetBoolean(), applied.Count("transactions", "created")));
        return (applied.Count("transactions", "created"), counter.Commands, counter.Queries, counter.Detects);
    }

    private static void AssertLinear((int Created, int Commands, int Queries, int Detects) small, (int Created, int Commands, int Queries, int Detects) large)
    {
        var extraRows = large.Created - small.Created;
        Assert.True(extraRows > 100, $"The larger export plans only {extraRows} more rows.");

        // Each full DetectChanges scans every tracked row, so a count that grows with the rows makes the apply quadratic.
        Assert.True(large.Detects <= small.Detects + 10,
            $"Full change detections: {small.Detects} for {small.Created} rows, {large.Detects} for {large.Created} rows.");
        // Inserts may each be a command on a provider that does not batch them (sqlite); per-row lookups on top of them may not.
        var queriesPerRow = (double)(large.Queries - small.Queries) / extraRows;
        Assert.True(queriesPerRow <= 0.1,
            $"Commands other than inserts: {small.Queries} for {small.Created} rows, {large.Queries} for {large.Created} rows ({queriesPerRow:F2} per extra row).");
        var commandsPerRow = (double)(large.Commands - small.Commands) / extraRows;
        Assert.True(commandsPerRow <= 3, $"Commands: {small.Commands} for {small.Created} rows, {large.Commands} for {large.Created} rows ({commandsPerRow:F2} per extra row).");
    }

    private static async Task<Transaction> RowAsync(ImportApp app, string sourceId)
    {
        Transaction? row = null;
        await app.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.ImportId == "ynab:" + sourceId));
        return row!;
    }

    /// <summary>
    /// A held row is written at the apply's first save (the hold is checked there, before any row is written) and again with
    /// its change at the next, so its revision rises by two, as it did before change detection became manual.
    /// </summary>
    [Fact]
    public async Task An_import_update_raises_the_rows_revision_by_one_per_save_that_writes_it_and_leaves_rows_it_does_not_change_alone()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        await app.ImportOk();
        var bakery = await RowAsync(app, "tx-bakery");
        var pay = await RowAsync(app, "tx-pay");

        app.X.Set("tx-bakery", nameof(YnabTransaction.Memo), "from the source");
        app.X.Tx("acct-savings", 1_000, "2026-11-16", payee: "Interest", categoryId: "cat-fun", id: "tx-new-after");
        var report = await app.ImportOk();

        Assert.Equal((1, 1), (report.Count("transactions", "updated"), report.Count("transactions", "created")));
        var after = await RowAsync(app, "tx-bakery");
        Assert.Equal(("from the source", bakery.Revision + 2), (after.Memo, after.Revision));
        Assert.Equal(pay.Revision, (await RowAsync(app, "tx-pay")).Revision);
        Assert.Equal(0, (await RowAsync(app, "tx-new-after")).Revision);
    }

    [Fact]
    public async Task A_held_row_changed_by_another_request_after_the_writer_loaded_it_fails_the_apply_and_nothing_is_saved()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        await app.ImportOk();
        var bakery = await RowAsync(app, "tx-bakery");

        app.X.Set("tx-bakery", nameof(YnabTransaction.Memo), "from the source");
        app.X.Tx("acct-savings", 1_000, "2026-11-16", payee: "Interest", categoryId: "cat-fun", id: "tx-new-during-race");
        app.X.Month("2026-10-01", ("cat-groceries", 12_000));
        var preview = await app.PreviewOk(replaceAllocations: true);
        string? afterRace = null;
        app.BeforeTransaction.Race = async () =>
        {
            await app.Api.Ok(app.Api.Patch($"/api/transactions/{bakery.Id}", new { memo = "the other writer" }));
            afterRace = await app.DumpAsync();
        };

        await TestApi.Problem(await app.Apply(preview.Str("planHash")!, replaceAllocations: true), HttpStatusCode.Conflict);

        Assert.True(app.BeforeTransaction.Ran);
        Assert.Equal(afterRace, await app.DumpAsync());
        var row = await RowAsync(app, "tx-bakery");
        Assert.Equal(("the other writer", bakery.Revision + 1), (row.Memo, row.Revision));
    }
}
