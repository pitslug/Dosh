using System.Data.Common;
using System.Net;
using System.Text.Json;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Import;
using Budgeting.Api.Tests.Undo;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using AllocationChange = Budgeting.Api.Budget.AllocationChange;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// The moves list (owner, 3 December 2026; docs/SPEC.md 4.6, "Changes this month"): what the four allocation writes, undo
/// and redo record, and how the read proves its own chain. Each test has a database of its own and a clock that moves on
/// every read, so rows of one write after another are ordered. All names and figures are invented.
/// </summary>
public class AllocationChangeTests
{
    private const string Nov = "2026-11";

    private static FixedDateApp NewApp(params IInterceptor[] interceptors) =>
        new(new SteppingClock(new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero)), interceptors);

    private static Task<JsonElement> Moves(TestApi api, Guid categoryId, string month = Nov) =>
        api.Get($"/api/budget/{month}/categories/{categoryId}/moves");

    private static List<JsonElement> Lines(JsonElement moves) => moves.GetProperty("lines").EnumerateArray().ToList();

    private static List<JsonElement> Changes(JsonElement moves) => Lines(moves).Where(l => l.Str("line") == "change").ToList();

    private static Guid? Other(JsonElement line) =>
        line.GetProperty("otherCategoryId").ValueKind == JsonValueKind.Null ? null : line.GetProperty("otherCategoryId").GetGuid();

    /// <summary>A line as "line kind before>after delta", newest first, for comparing a whole list at once.</summary>
    private static string Text(JsonElement line) =>
        $"{line.Str("line")} {(line.GetProperty("kind").ValueKind == JsonValueKind.Null ? "-" : line.Str("kind"))} " +
        $"{line.Cents("beforeCents")}>{line.Cents("afterCents")} {line.Cents("deltaCents")}";

    private static async Task<List<string>> TextsAsync(TestApi api, Guid categoryId) => Lines(await Moves(api, categoryId)).Select(Text).ToList();

    private static Task Put(TestApi api, Guid categoryId, long cents) =>
        api.Ok(api.Put($"/api/budget/{Nov}/categories/{categoryId}", new { allocatedCents = cents }));

    private static async Task<int> RowCountAsync(FixedDateApp app)
    {
        var n = 0;
        await app.WithDbAsync(async db => n = await db.Set<AllocationChange>().CountAsync());
        return n;
    }

    // ---- What each write records ----

    [Fact]
    public async Task Setting_an_allocation_records_one_set_row_and_setting_it_to_the_same_figure_records_none()
    {
        using var app = NewApp();
        var groceries = await app.Api.NewCategory("Groceries");

        await Put(app.Api, groceries, 10_000);
        await Put(app.Api, groceries, 10_000);

        var moves = await Moves(app.Api, groceries);
        Assert.Equal(Nov, moves.Str("month"));
        Assert.Equal(groceries, moves.GetProperty("categoryId").GetGuid());
        Assert.Equal(10_000, moves.Cents("allocatedCents"));
        var line = Assert.Single(Lines(moves));
        Assert.Equal("change set 0>10000 10000", Text(line));
        Assert.Null(Other(line));
        Assert.Equal(2026, line.GetProperty("at").GetDateTimeOffset().Year);
        Assert.Equal(1, await RowCountAsync(app));
    }

    [Fact]
    public async Task A_move_records_moved_out_on_one_side_and_moved_in_on_the_other_each_naming_the_other()
    {
        using var app = NewApp();
        var groceries = await app.Api.NewCategory("Groceries");
        var fuel = await app.Api.NewCategory("Fuel");
        await Put(app.Api, groceries, 10_000);

        await app.Api.Ok(app.Api.Post($"/api/budget/{Nov}/moves", new { fromCategoryId = groceries, toCategoryId = fuel, amountCents = 4_000 }));

        var outLine = Changes(await Moves(app.Api, groceries))[0];
        Assert.Equal("change movedOut 10000>6000 -4000", Text(outLine));
        Assert.Equal((fuel, "Fuel"), (Other(outLine)!.Value, outLine.Str("otherCategoryName")));
        var inLine = Assert.Single(Changes(await Moves(app.Api, fuel)));
        Assert.Equal("change movedIn 0>4000 4000", Text(inLine));
        Assert.Equal((groceries, "Groceries"), (Other(inLine)!.Value, inLine.Str("otherCategoryName")));
    }

    [Fact]
    public async Task A_move_to_or_from_Unallocated_names_no_other_category()
    {
        using var app = NewApp();
        var fuel = await app.Api.NewCategory("Fuel");

        await app.Api.Ok(app.Api.Post($"/api/budget/{Nov}/moves", new { fromCategoryId = (Guid?)null, toCategoryId = fuel, amountCents = 5_000 }));
        await app.Api.Ok(app.Api.Post($"/api/budget/{Nov}/moves", new { fromCategoryId = fuel, toCategoryId = (Guid?)null, amountCents = 2_000 }));

        var lines = Changes(await Moves(app.Api, fuel));
        Assert.Equal(["change movedOut 5000>3000 -2000", "change movedIn 0>5000 5000"], lines.Select(Text));
        Assert.All(lines, l =>
        {
            Assert.Null(Other(l));
            Assert.Equal(JsonValueKind.Null, l.GetProperty("otherCategoryName").ValueKind);
        });
    }

    [Fact]
    public async Task Fund_underfunded_records_a_funded_row_for_each_category_it_funds()
    {
        using var app = NewApp();
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var groceries = await app.Api.NewCategory("Groceries");
        await app.SetNeed(groceries, "monthly", 30_000);

        var funded = await app.Api.Ok(app.Api.Post($"/api/budget/{Nov}/fund-underfunded", new { categoryIds = new[] { groceries } }));

        Assert.Equal(30_000, funded.Cents("allocatedCents"));
        Assert.Equal(["change fundedUnderfunded 0>30000 30000"], await TextsAsync(app.Api, groceries));
    }

    [Fact]
    public async Task Fund_a_period_records_a_funded_period_row_and_pressing_again_with_nothing_to_add_records_none()
    {
        using var app = NewApp();
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var groceries = await app.Api.NewCategory("Groceries");
        await app.SetNeed(groceries, "monthly", 30_000);

        var first = await app.Api.Ok(app.Api.Post($"/api/budget/{Nov}/fund-period", new { categoryId = groceries, scale = "month" }));
        var again = await app.Api.Ok(app.Api.Post($"/api/budget/{Nov}/fund-period", new { categoryId = groceries, scale = "month" }));

        Assert.Equal(30_000, first.Cents("allocatedCents"));
        Assert.Equal(0, again.Cents("allocatedCents"));
        Assert.Equal(["change fundedPeriod 0>30000 30000"], await TextsAsync(app.Api, groceries));
    }

    [Fact]
    public async Task Undo_records_undone_and_redo_records_redone_and_a_repeated_undo_or_redo_records_nothing()
    {
        using var app = NewApp();
        var groceries = await app.Api.NewCategory("Groceries");
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Put($"/api/budget/{Nov}/categories/{groceries}", new { allocatedCents = 10_000 })));
        Task<JsonElement> Undo() => app.Api.Ok(app.Api.Post($"/api/undo-steps/{step}/undo", null));
        Task<JsonElement> Redo() => app.Api.Ok(app.Api.Post($"/api/undo-steps/{step}/redo", null));

        await Undo();
        await Undo();
        Assert.Equal(["change undone 10000>0 -10000", "change set 0>10000 10000"], await TextsAsync(app.Api, groceries));

        await Redo();
        await Redo();
        Assert.Equal(["change redone 0>10000 10000", "change undone 10000>0 -10000", "change set 0>10000 10000"], await TextsAsync(app.Api, groceries));
    }

    [Fact]
    public async Task Undoing_a_move_records_an_undone_row_on_each_side()
    {
        using var app = NewApp();
        var groceries = await app.Api.NewCategory("Groceries");
        var fuel = await app.Api.NewCategory("Fuel");
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Post($"/api/budget/{Nov}/moves", new { fromCategoryId = groceries, toCategoryId = fuel, amountCents = 4_000 })));

        await app.Api.Ok(app.Api.Post($"/api/undo-steps/{step}/undo", null));

        Assert.Equal(["change undone -4000>0 4000", "change movedOut 0>-4000 -4000"], await TextsAsync(app.Api, groceries));
        Assert.Equal(["change undone 4000>0 -4000", "change movedIn 0>4000 4000"], await TextsAsync(app.Api, fuel));
    }

    // ---- Atomicity ----

    /// <summary>Points the moves list's insert at a table that does not exist, so the database itself refuses the save.</summary>
    private sealed class MissingTable : DbCommandInterceptor
    {
        public bool On { get; set; }

        private void Rewrite(DbCommand command)
        {
            if (On) command.CommandText = command.CommandText.Replace("INSERT INTO \"AllocationChanges\"", "INSERT INTO \"AllocationChangesRefused\"", StringComparison.Ordinal);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Rewrite(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Rewrite(command);
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task When_the_database_refuses_the_moves_list_row_the_allocation_is_not_saved_either()
    {
        var refuse = new MissingTable();
        using var app = NewApp(refuse);
        var groceries = await app.Api.NewCategory("Groceries");
        await Put(app.Api, groceries, 10_000);

        refuse.On = true;
        var response = await app.Api.Put($"/api/budget/{Nov}/categories/{groceries}", new { allocatedCents = 25_000 });
        refuse.On = false;

        Assert.False(response.IsSuccessStatusCode);
        Assert.Equal(10_000, (await app.Month(Nov)).Figures(groceries).Cents("allocatedCents"));
        Assert.Equal(["change set 0>10000 10000"], await TextsAsync(app.Api, groceries));
    }

    // ---- The read proves its own chain ----

    [Fact]
    public async Task With_no_rows_and_an_allocation_made_outside_the_list_the_read_has_the_opening_line_alone()
    {
        using var app = NewApp();
        var groceries = await app.Api.NewCategory("Groceries");
        await app.WithDbAsync(async db =>
        {
            db.Add(new Allocation { Month = 202611, CategoryId = groceries, AmountCents = 30_000 });
            await db.SaveChangesAsync();
        });

        Assert.Equal(["opening - 0>30000 30000"], await TextsAsync(app.Api, groceries));
        Assert.Empty(await TextsAsync(app.Api, groceries, "2026-12"));
    }

    private static async Task<List<string>> TextsAsync(TestApi api, Guid categoryId, string month) =>
        Lines(await Moves(api, categoryId, month)).Select(Text).ToList();

    /// <summary>Stores <paramref name="count"/> rows of 1.00 each from <paramref name="from"/> cents up, and the allocation they end at.</summary>
    private static Task StoreRowsAsync(FixedDateApp app, Guid category, int count, long from = 0)
    {
        var first = new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero).Ticks;
        return app.WithDbAsync(async db =>
        {
            for (var i = 1; i <= count; i++)
                db.Add(new AllocationChange
                {
                    Month = 202611, CategoryId = category, BeforeCents = from + (i - 1) * 100L, AfterCents = from + i * 100L,
                    Kind = Budgeting.Api.Budget.AllocationChangeKind.Set, AtTicks = first + i, Sequence = i,
                });
            db.Add(new Allocation { Month = 202611, CategoryId = category, AmountCents = from + count * 100L });
            await db.SaveChangesAsync();
        });
    }

    /// <summary>
    /// The list is ordered by the order the writes were saved in (a sequence per category and month), never by the clock: a
    /// clock stepped backwards between two writes shows them in the order they happened, with no false gap line, and each
    /// line still says the time its write read from the clock.
    /// </summary>
    [Fact]
    public async Task Two_writes_with_the_clock_stepped_backwards_between_them_read_in_the_order_they_were_saved_with_no_gap()
    {
        var clock = new SteppingClock(new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero));
        using var app = new FixedDateApp(clock);
        var groceries = await app.Api.NewCategory("Groceries");
        await Put(app.Api, groceries, 10_000);
        clock.Advance(TimeSpan.FromHours(-1));
        await Put(app.Api, groceries, 30_000);

        var moves = await Moves(app.Api, groceries);

        Assert.Equal(["change set 10000>30000 20000", "change set 0>10000 10000"], Lines(moves).Select(Text).ToList());
        var times = Changes(moves).Select(l => l.GetProperty("at").GetDateTimeOffset()).ToList();
        Assert.True(times[0] < times[1], "Each line keeps the time its write read, even when the clock went backwards.");
        await app.WithDbAsync(async db =>
        {
            var sequences = (await db.Set<AllocationChange>().Where(c => c.CategoryId == groceries).ToListAsync()).OrderBy(c => c.AfterCents).Select(c => c.Sequence).ToList();
            Assert.True(sequences[0] > 0 && sequences[1] > sequences[0], $"Sequences rise in save order: {string.Join(", ", sequences)}");
        });
    }

    [Fact]
    public async Task With_more_than_200_rows_the_read_shows_the_newest_200_and_an_older_line_instead_of_an_opening_line()
    {
        // The 201st row is read only to learn that older changes exist: the oldest shown row's before figure is then
        // explained by rows not shown, so no opening line claims it came before the list began (TODO.md, "The 200-row cap
        // gives a false opening line").
        using var app = NewApp();
        var groceries = await app.Api.NewCategory("Groceries");
        await StoreRowsAsync(app, groceries, 201);

        var texts = await TextsAsync(app.Api, groceries);

        Assert.Equal(201, texts.Count);
        Assert.Equal(200, texts.Count(t => t.StartsWith("change ", StringComparison.Ordinal)));
        Assert.Equal("change set 20000>20100 100", texts[0]);
        Assert.Equal("change set 100>200 100", texts[199]);
        Assert.Equal("older - 0>100 100", texts[200]);
        Assert.DoesNotContain(texts, t => t.StartsWith("opening ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_exactly_200_rows_the_read_still_ends_in_an_opening_line_when_the_oldest_does_not_start_from_zero()
    {
        using var app = NewApp();
        var groceries = await app.Api.NewCategory("Groceries");
        await StoreRowsAsync(app, groceries, 200, from: 5_000);

        var texts = await TextsAsync(app.Api, groceries);

        Assert.Equal(201, texts.Count);
        Assert.Equal("change set 5000>5100 100", texts[199]);
        Assert.Equal("opening - 0>5000 5000", texts[200]);
    }

    [Fact]
    public async Task With_more_than_200_rows_an_older_line_is_shown_even_when_the_oldest_shown_row_starts_from_zero()
    {
        using var app = NewApp();
        var groceries = await app.Api.NewCategory("Groceries");
        // 201 rows starting at -1.00, so the oldest shown row (the 200th from the top) starts at zero.
        await StoreRowsAsync(app, groceries, 201, from: -100);

        var texts = await TextsAsync(app.Api, groceries);

        Assert.Equal("change set 0>100 100", texts[199]);
        Assert.Equal("older - 0>0 0", texts[200]);
    }

    [Fact]
    public async Task With_more_than_200_rows_a_201st_row_that_does_not_join_the_oldest_shown_row_gives_a_gap_line_above_the_older_line()
    {
        // The 201st row is read anyway, so it is checked against the oldest shown row like any other pair (review of
        // 3 December 2026): here it ends at 0.50, while the oldest shown row starts from 1.00.
        using var app = NewApp();
        var groceries = await app.Api.NewCategory("Groceries");
        await StoreRowsAsync(app, groceries, 201);
        await app.WithDbAsync(async db =>
        {
            var oldest = (await db.Set<AllocationChange>().Where(c => c.CategoryId == groceries).ToListAsync()).MinBy(c => c.AtTicks)!;
            oldest.AfterCents = 50;
            await db.SaveChangesAsync();
        });

        var texts = await TextsAsync(app.Api, groceries);

        Assert.Equal(202, texts.Count);
        Assert.Equal("change set 100>200 100", texts[199]);
        Assert.Equal("gap - 50>100 50", texts[200]);
        Assert.Equal("older - 0>50 50", texts[201]);
    }

    [Fact]
    public async Task Set_100_then_200_then_100_and_undoing_the_first_reads_as_one_unbroken_chain()
    {
        using var app = NewApp();
        var groceries = await app.Api.NewCategory("Groceries");
        var first = UndoApp.StepOf(await app.Api.Ok(app.Api.Put($"/api/budget/{Nov}/categories/{groceries}", new { allocatedCents = 10_000 })));
        await Put(app.Api, groceries, 20_000);
        await Put(app.Api, groceries, 10_000);

        await app.Api.Ok(app.Api.Post($"/api/undo-steps/{first}/undo", null));

        Assert.Equal(
            ["change undone 10000>0 -10000", "change set 20000>10000 -10000", "change set 10000>20000 10000", "change set 0>10000 10000"],
            await TextsAsync(app.Api, groceries));
    }

    [Fact]
    public async Task An_import_before_between_and_after_the_rows_shows_as_an_opening_line_and_gap_lines_with_the_servers_figures()
    {
        using var app = new ImportApp(clock: new SteppingClock(new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero))) { X = ExportBuilder.Household() };
        await app.ImportOk();
        var groceries = Guid.Empty;
        await app.WithDbAsync(async db => groceries = (await db.Set<Category>().SingleAsync(c => c.ExternalId == "cat-groceries")).Id);
        Assert.Equal(["opening - 0>30000 30000"], await TextsAsync(app.Api, groceries));

        await Put(app.Api, groceries, 40_000);
        Assert.Equal(["change set 30000>40000 10000", "opening - 0>30000 30000"], await TextsAsync(app.Api, groceries));

        // An import after the newest row: the list no longer ends at the stored figure.
        app.X.Months.Clear();
        app.X.Month("2026-11-01", ("cat-groceries", 35_000), ("cat-fun", 5_000));
        await app.ImportOk(replaceAllocations: true);
        var moves = await Moves(app.Api, groceries);
        Assert.Equal(35_000, moves.Cents("allocatedCents"));
        Assert.Equal(["gap - 40000>35000 -5000", "change set 30000>40000 10000", "opening - 0>30000 30000"], Lines(moves).Select(Text));

        // A row after it: the import now sits between two rows.
        await Put(app.Api, groceries, 45_000);
        Assert.Equal(
            ["change set 35000>45000 10000", "gap - 40000>35000 -5000", "change set 30000>40000 10000", "opening - 0>30000 30000"],
            await TextsAsync(app.Api, groceries));
    }

    [Fact]
    public async Task An_import_first_run_and_a_replace_allocations_re_run_write_no_moves_list_row()
    {
        using var app = new ImportApp { X = ExportBuilder.Household() };
        await app.ImportOk();
        app.X.Months.Clear();
        app.X.Month("2026-11-01", ("cat-groceries", 35_000), ("cat-fun", 5_000));
        await app.ImportOk(replaceAllocations: true);

        var groceries = Guid.Empty;
        await app.WithDbAsync(async db =>
        {
            groceries = (await db.Set<Category>().SingleAsync(c => c.ExternalId == "cat-groceries")).Id;
            Assert.Equal(35_000, (await db.Set<Allocation>().SingleAsync(a => a.CategoryId == groceries && a.Month == 202611)).AmountCents);
            Assert.False(await db.Set<AllocationChange>().IgnoreQueryFilters().AnyAsync());
        });
    }

    // ---- Lifetime ----

    [Fact]
    public async Task Deleting_a_category_with_history_and_no_allocation_succeeds_and_the_other_side_names_it_as_since_deleted()
    {
        using var app = NewApp();
        var groceries = await app.Api.NewCategory("Groceries");
        var fuel = await app.Api.NewCategory("Fuel");
        await app.Api.Ok(app.Api.Post($"/api/budget/{Nov}/moves", new { fromCategoryId = groceries, toCategoryId = fuel, amountCents = 4_000 }));
        await app.Api.Ok(app.Api.Post($"/api/budget/{Nov}/moves", new { fromCategoryId = fuel, toCategoryId = groceries, amountCents = 4_000 }));

        Assert.True((await app.Api.Delete($"/api/categories/{fuel}")).IsSuccessStatusCode);

        var lines = Changes(await Moves(app.Api, groceries));
        Assert.Equal(2, lines.Count);
        Assert.All(lines, l =>
        {
            Assert.Equal(fuel, Other(l));
            Assert.Equal(JsonValueKind.Null, l.GetProperty("otherCategoryName").ValueKind);
        });
        await app.WithDbAsync(async db => Assert.False(await db.Set<AllocationChange>().IgnoreQueryFilters().AnyAsync(c => c.CategoryId == fuel)));
    }

    [Fact]
    public async Task Naming_what_is_there_keeps_the_rows_with_the_category_that_has_the_history_now_a_line_item()
    {
        using var app = NewApp();
        var group = await app.Api.CreateGroup("Transport");
        var car = await app.Api.CreateCategory(group, "Car");
        await Put(app.Api, car, 25_000);

        var created = await app.Api.Ok(app.Api.Post("/api/categories", new { groupId = group, parentId = car, name = "Fuel", holdExistingAs = "Car running" }));

        Assert.Equal(["change set 0>25000 25000"], await TextsAsync(app.Api, car));
        Assert.Empty(await TextsAsync(app.Api, created.Id()));
        await app.WithDbAsync(async db => Assert.NotNull((await db.Set<Category>().SingleAsync(c => c.Id == car)).ParentId));
    }

    [Fact]
    public async Task An_unknown_category_and_another_budgets_category_answer_the_same_404()
    {
        using var app = NewApp();
        var groceries = await app.Api.NewCategory("Groceries");
        var other = app.Api.ForBudget(await BudgetKit.CreateBudgetAsync(app.Api.Client, "Second"));

        var foreign = await other.Client.GetAsync(TestApi.ForBudgetPath($"/api/budget/{Nov}/categories/{groceries}/moves", other.BudgetId));
        var unknown = await other.Client.GetAsync(TestApi.ForBudgetPath($"/api/budget/{Nov}/categories/{Guid.NewGuid()}/moves", other.BudgetId));

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(await BudgetKit.RefusalAsync(unknown), await BudgetKit.RefusalAsync(foreign));
    }
}
