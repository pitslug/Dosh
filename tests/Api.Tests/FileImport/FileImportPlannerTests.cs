using Budgeting.Api.FileImport;

namespace Budgeting.Api.Tests.FileImport;

/// <summary>Which rows of a bank file are new (docs/SPEC.md 4.31), planned by the pure <see cref="FileImportPlanner"/>. All values are synthetic.</summary>
public class FileImportPlannerTests
{
    private static readonly Guid Account = Guid.Parse("6d1c1f0e-2b3a-4c5d-8e9f-0a1b2c3d4e5f");
    private static readonly CsvColumns Columns = new(false, 0, 1, null, null, 2, null, DateOrder.DayMonthYear, false, 3);

    private static BankFileRow R(int line, string date, long cents, string payee = "INVENTED SHOP") => new(line, FileKit.Day(date), cents, payee, null);

    private static BankFileRead Csv(params BankFileRow[] rows) => new(BankFileFormat.Csv, rows, 0, Columns, false, null, []);

    private static string Id(string date, long cents, int occurrence = 1) => FileRows.ImportIdFor(Account, FileKit.Day(date), cents, occurrence);

    private static FileImportPlan Plan(BankFileRead read, IEnumerable<string>? stored = null, IEnumerable<string>? tombstoned = null, string? feedThrough = null) =>
        FileImportPlanner.Plan(Account, read, (stored ?? []).ToHashSet(), (tombstoned ?? []).ToHashSet(), feedThrough is null ? null : FileKit.Day(feedThrough));

    [Fact]
    public void Each_row_is_named_by_its_date_amount_and_which_it_is_among_the_files_rows_with_both_in_file_order()
    {
        var plan = Plan(Csv(R(1, "2026-11-03", -500), R(2, "2026-11-03", -500, "OTHER TEXT"), R(3, "2026-11-03", -700), R(4, "2026-11-04", -500)));

        Assert.Equal([Id("2026-11-03", -500, 1), Id("2026-11-03", -500, 2), Id("2026-11-03", -700, 1), Id("2026-11-04", -500, 1)],
            plan.Rows.Select(r => r.ImportId));
        Assert.All(plan.Rows, r => Assert.Equal(FileRowFate.New, r.Fate));
    }

    [Fact]
    public void A_stored_id_is_already_here_a_tombstoned_one_deleted_earlier_and_the_rest_new()
    {
        var plan = Plan(Csv(R(1, "2026-11-03", -500), R(2, "2026-11-04", -600), R(3, "2026-11-05", -700)),
            stored: [Id("2026-11-03", -500)], tombstoned: [Id("2026-11-04", -600)]);

        Assert.Equal([FileRowFate.AlreadyHere, FileRowFate.DeletedEarlier, FileRowFate.New], plan.Rows.Select(r => r.Fate));
        Assert.Equal(new FileImportCounts(3, 1, 1, 1, 0, 0), plan.Counts);
        var deleted = Assert.Single(plan.Deleted);
        Assert.Equal((FileKit.Day("2026-11-04"), "INVENTED SHOP", -600L), (deleted.Date, deleted.PayeeText, deleted.AmountCents));
    }

    [Fact]
    public void Rows_dated_on_or_before_the_feeds_newest_posted_date_are_skipped_deleted_or_not()
    {
        var plan = Plan(Csv(R(1, "2026-11-03", -500), R(2, "2026-11-04", -600), R(3, "2026-11-05", -700)),
            tombstoned: [Id("2026-11-04", -600)], feedThrough: "2026-11-04");

        Assert.Equal([FileRowFate.SkippedFeed, FileRowFate.SkippedFeed, FileRowFate.New], plan.Rows.Select(r => r.Fate));
        Assert.Equal(new FileImportCounts(3, 1, 0, 0, 0, 2), plan.Counts);
        Assert.Equal(FileKit.Day("2026-11-04"), plan.FeedThrough);
        Assert.Empty(plan.Deleted);
    }

    [Fact]
    public void Feed_through_is_named_only_when_a_row_was_skipped_for_it()
    {
        Assert.Null(Plan(Csv(R(1, "2026-11-05", -700)), feedThrough: "2026-11-04").FeedThrough);
    }

    [Fact]
    public void The_counts_add_up_to_every_row_of_the_file_zero_rows_included_and_the_dates_are_the_files_first_and_last()
    {
        var read = Csv(R(1, "2026-11-09", -500), R(2, "2026-11-02", -600), R(3, "2026-11-05", -700)) with { ZeroSkipped = 2 };

        var plan = Plan(read);

        Assert.Equal(new FileImportCounts(5, 3, 0, 0, 2, 0), plan.Counts);
        Assert.Equal((FileKit.Day("2026-11-02"), FileKit.Day("2026-11-09")), (plan.FirstDate, plan.LastDate));
    }

    [Fact]
    public void At_most_500_deleted_rows_are_listed_and_all_are_counted()
    {
        var rows = Enumerable.Range(1, 520).Select(i => R(i, "2026-11-03", -i)).ToArray();

        var plan = Plan(Csv(rows), tombstoned: rows.Select(r => Id("2026-11-03", r.AmountCents)));

        Assert.Equal(520, plan.Counts.DeletedEarlier);
        Assert.Equal(500, plan.Deleted.Count);
        Assert.Equal(-1, plan.Deleted[0].AmountCents);
    }

    [Fact]
    public void The_plan_hash_covers_the_account_the_new_and_deleted_rows_and_the_columns_and_nothing_else()
    {
        var read = Csv(R(1, "2026-11-03", -500), R(2, "2026-11-04", -600), R(3, "2026-11-05", -700));
        var hash = Plan(read, stored: [Id("2026-11-05", -700)], tombstoned: [Id("2026-11-04", -600)]).PlanHash;

        Assert.NotNull(hash);
        // The same plan: the same hash, whatever the descriptions say.
        Assert.Equal(hash, Plan(read with { Rows = [.. read.Rows.Select(r => r with { PayeeText = "CHANGED", Line = r.Line + 9 })] },
            stored: [Id("2026-11-05", -700)], tombstoned: [Id("2026-11-04", -600)]).PlanHash);
        // An already-here row changing to new, a deleted row coming back, other columns, another account: another hash.
        Assert.NotEqual(hash, Plan(read, tombstoned: [Id("2026-11-04", -600)]).PlanHash);
        Assert.NotEqual(hash, Plan(read, stored: [Id("2026-11-05", -700)]).PlanHash);
        Assert.NotEqual(hash, Plan(read with { Columns = Columns with { ReverseAmounts = true } }, stored: [Id("2026-11-05", -700)], tombstoned: [Id("2026-11-04", -600)]).PlanHash);
        Assert.NotEqual(hash, Plan(read with { Columns = Columns with { Width = 4 } }, stored: [Id("2026-11-05", -700)], tombstoned: [Id("2026-11-04", -600)]).PlanHash);
        Assert.NotEqual(hash, FileImportPlanner.Plan(Guid.NewGuid(), read, new HashSet<string> { Id("2026-11-05", -700) }, new HashSet<string> { Id("2026-11-04", -600) }, null).PlanHash);
    }

    [Fact]
    public void Columns_that_do_not_read_plan_nothing_and_give_no_hash()
    {
        var read = new BankFileRead(BankFileFormat.Csv, [], 0, Columns, false, "Line 2: the date did not read.", [["x", "y"]]);

        var plan = Plan(read);

        Assert.Null(plan.PlanHash);
        Assert.Empty(plan.Rows);
        Assert.Equal((null, null), (plan.FirstDate, plan.LastDate));
    }
}
