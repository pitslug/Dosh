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
    private readonly record struct Cost(int Rows, int Commands, int Queries, int Reads, int Detects, int Scans);

    private static async Task<Cost> FirstImportCostAsync(int size)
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
        return new Cost(applied.Count("transactions", "created"), counter.Commands, counter.Queries, counter.Reads, counter.Detects, counter.Scans);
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

    /// <summary>
    /// A re-run changing and removing rows already here (plain rows, transfers and splits): every held row's other leg and
    /// split lines are proved loaded once, not asked for row by row, and found without a walk over the tracked rows.
    /// </summary>
    [Fact]
    public async Task A_rerun_changing_and_removing_twice_the_rows_scans_no_more_often_and_asks_the_database_little_more_per_row()
    {
        var small = await RerunChangesCostAsync(120);
        var large = await RerunChangesCostAsync(240);
        AssertLinear(small, large, writesChangedRows: true);
    }

    private static readonly string[] OpenCash = ["Everyday", "Bills", "Joint", "Holiday", "Wallet"];

    /// <summary>Imports a small household, then measures the apply of a re-run adding <paramref name="newRows"/> rows (a fifth of them transfers) to its open cash accounts.</summary>
    private static async Task<Cost> RerunCostAsync(int newRows)
    {
        var counter = new ApplyCostCounter();
        using var app = new ImportApp(extra: [counter], quietLogs: true);
        var x = ImportScaleKit.Household(150);
        app.X = x;
        await app.ImportOk();
        var accounts = OpenCash.Select(n => x.Accounts.Single(a => a.Name == n).Id!).ToArray();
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
        return new Cost(applied.Count("transactions", "created"), counter.Commands, counter.Queries, counter.Reads, counter.Detects, counter.Scans);
    }

    /// <summary>
    /// Imports a small household with <paramref name="rows"/> more rows on its open cash accounts (plain rows to new payees,
    /// transfers and splits), then measures the apply of a re-run in which the source changed every one of them and no longer
    /// has a quarter of the plain rows.
    /// </summary>
    private static async Task<Cost> RerunChangesCostAsync(int rows)
    {
        var counter = new ApplyCostCounter();
        using var app = new ImportApp(extra: [counter], quietLogs: true);
        var x = ImportScaleKit.Household(150);
        app.X = x;
        var accounts = OpenCash.Select(n => x.Accounts.Single(a => a.Name == n).Id!).ToArray();
        var plain = new List<string>();
        var transfers = new List<(string From, string To)>();
        var splits = new List<string>();
        for (var i = 0; i < rows; i++)
        {
            var account = accounts[i % accounts.Length];
            var day = $"2026-11-{1 + i % 19:D2}";
            switch (i % 5)
            {
                case 3: transfers.Add(x.Transfer(account, accounts[(i + 1) % accounts.Length], -(1_000 + i), day)); break;
                case 4: splits.Add(x.Split(account, -(2_000 + i), day, $"Split Payee {i:D3}", ("cat-g2-c1", -1_000, null), ("cat-g2-c2", -(1_000 + i), null))); break;
                default: plain.Add(x.Tx(account, -(500 + i), day, payee: $"Changed Payee {i:D3}", categoryId: $"cat-g1-c{1 + i % 8}")); break;
            }
        }
        await app.ImportOk();

        var gone = plain.Where((_, i) => i % 4 == 0).ToHashSet();
        foreach (var id in plain.Where(id => !gone.Contains(id))) x.Set(id, nameof(YnabTransaction.Memo), "changed in the source");
        x.Transactions.RemoveAll(t => gone.Contains(t.Id!));
        foreach (var (from, to) in transfers)
        {
            x.Set(from, nameof(YnabTransaction.Memo), "changed in the source");
            x.Set(to, nameof(YnabTransaction.Memo), "changed in the source too");
        }
        foreach (var id in splits) x.Set(id, nameof(YnabTransaction.Memo), "changed in the source");
        var preview = await app.PreviewOk();
        counter.Reset();
        counter.Armed = true;
        var applied = await app.Api.Ok(app.Apply(preview.Str("planHash")!));
        counter.Armed = false;
        var (updated, deleted) = (applied.Count("transactions", "updated"), applied.Count("transactions", "deleted"));
        // A transfer is one update, both legs together.
        Assert.Equal((plain.Count - gone.Count + transfers.Count + splits.Count, gone.Count), (updated, deleted));
        return new Cost(updated + deleted, counter.Commands, counter.Queries, counter.Reads, counter.Detects, counter.Scans);
    }

    /// <param name="writesChangedRows">
    /// The apply changes and removes stored rows: each held row (both legs, every split line) is written at the first save as
    /// its hold and again if it changes, and each removal is a delete, so writes other than inserts grow with the rows; reads
    /// still may not.
    /// </param>
    private static void AssertLinear(Cost small, Cost large, bool writesChangedRows = false)
    {
        var extraRows = large.Rows - small.Rows;
        Assert.True(extraRows > 100, $"The larger export plans only {extraRows} more rows.");

        // Each full DetectChanges scans every tracked row, so a count that grows with the rows makes the apply quadratic.
        Assert.True(large.Detects <= small.Detects + 10,
            $"Full change detections: {small.Detects} for {small.Rows} rows, {large.Detects} for {large.Rows} rows.");
        // So does any other walk over the tracked rows (DbSet.Local, ChangeTracker.Entries): with detection manual these are
        // what a lookup per written row would cost. The count includes detection's and each save's own walks, a fixed number
        // per save, so it holds still only while nothing walks per row.
        Assert.True(large.Scans <= small.Scans + 10,
            $"Walks over the tracked rows: {small.Scans} for {small.Rows} rows, {large.Scans} for {large.Rows} rows.");
        // Inserts may each be a command on a provider that does not batch them (sqlite); per-row lookups on top of them may not.
        var readsPerRow = (double)(large.Reads - small.Reads) / extraRows;
        Assert.True(readsPerRow <= 0.1,
            $"Reads: {small.Reads} for {small.Rows} rows, {large.Reads} for {large.Rows} rows ({readsPerRow:F2} per extra row).");
        if (!writesChangedRows)
        {
            var queriesPerRow = (double)(large.Queries - small.Queries) / extraRows;
            Assert.True(queriesPerRow <= 0.1,
                $"Commands other than inserts: {small.Queries} for {small.Rows} rows, {large.Queries} for {large.Rows} rows ({queriesPerRow:F2} per extra row).");
        }
        var commandsPerRow = (double)(large.Commands - small.Commands) / extraRows;
        Assert.True(commandsPerRow <= (writesChangedRows ? 4 : 3),
            $"Commands: {small.Commands} for {small.Rows} rows, {large.Commands} for {large.Rows} rows ({commandsPerRow:F2} per extra row).");
    }

    private static async Task<Transaction> RowAsync(ImportApp app, string sourceId)
    {
        Transaction? row = null;
        await app.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.ImportId == "ynab:" + sourceId));
        return row!;
    }

    /// <summary>
    /// A held row is written at the apply's first save (the hold is checked there, before any row is written) with its revision
    /// unchanged, and again with its change at the next, so its revision rises once (4 December 2026; until then twice).
    /// </summary>
    [Fact]
    public async Task An_import_update_raises_the_rows_revision_once_and_leaves_rows_it_does_not_change_alone()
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
        Assert.Equal(("from the source", bakery.Revision + 1), (after.Memo, after.Revision));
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
