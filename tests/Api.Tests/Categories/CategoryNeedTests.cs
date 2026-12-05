using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Categories;
using Budgeting.Api.Import;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Undo;
using Budgeting.Engine;
using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NeedRow = Budgeting.Api.Categories.Need;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// A category's need as one aggregate: one read and one write in the need window's words (docs/SPEC.md 4.9, "A category's
/// need"). The defining property: a PUT of an unedited GET changes nothing. Today is Thursday 10 December 2026 throughout.
/// All names and figures are invented.
/// </summary>
public class CategoryNeedTests
{
    private const string Today = "2026-12-10";

    /// <summary>A second today, in a short month: a stored 31st reads as the 28th and 29 February as 28 February.</summary>
    private const string ShortMonthToday = "2027-02-10";

    /// <summary>The months whose Needed must not move when an unedited need is sent back.</summary>
    private static readonly string[] Months = ["2026-06", "2026-10", "2026-11", "2026-12", "2027-01", "2027-02", "2027-04", "2027-07"];

    private static string Path(Guid categoryId) => $"/api/categories/{categoryId}/need";

    // ---- Shapes stored straight into the database, so shapes the window no longer offers can be tested ----

    private static void Monthly(ScheduledItem b, int day, int everyN, string? anchor, string start)
    {
        b.Pattern = SchedulePatternKind.MonthlyOnDay;
        b.DayOfMonth = day;
        b.EveryN = everyN;
        b.Anchor = anchor is null ? null : DateOnly.Parse(anchor, System.Globalization.CultureInfo.InvariantCulture);
        b.StartDate = DateOnly.Parse(start, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void Weeks(ScheduledItem b, string anchor, int everyN)
    {
        b.Pattern = SchedulePatternKind.EveryNWeeks;
        b.Anchor = DateOnly.Parse(anchor, System.Globalization.CultureInfo.InvariantCulture);
        b.EveryN = everyN;
        b.StartDate = b.Anchor.Value;
    }

    private static readonly Dictionary<string, Action<ScheduledItem>> Shapes = new()
    {
        ["monthly on the 5th from 5 June (today after this month's date)"] = b => Monthly(b, 5, 1, null, "2026-06-05"),
        ["monthly on the 20th (today before this month's date)"] = b => Monthly(b, 20, 1, null, "2026-06-20"),
        ["monthly on the 31st"] = b => Monthly(b, 31, 1, null, "2026-01-31"),
        ["monthly from a start that is not one of its dates"] = b => Monthly(b, 5, 1, null, "2026-06-03"),
        ["every 3 months on the 15th"] = b => Monthly(b, 15, 3, "2027-01-01", "2026-10-15"),
        ["yearly on 29 February"] = b => Monthly(b, 29, 12, "2028-02-01", "2028-02-29"),
        ["monthly with a weekend rule"] = b => { Monthly(b, 15, 1, null, "2026-06-15"); b.WeekendRule = WeekendRule.NextWeekday; },
        ["monthly with days after"] = b => { Monthly(b, 15, 1, null, "2026-06-15"); b.OffsetDays = 3; },
        ["monthly with a weekend rule and days before"] = b => { Monthly(b, 15, 1, null, "2026-06-15"); b.WeekendRule = WeekendRule.PreviousWeekday; b.OffsetDays = -2; },
        ["weekly"] = b => Weeks(b, "2026-12-04", 1),
        ["every 2 weeks"] = b => Weeks(b, "2026-12-04", 2),
        ["last day of the month"] = b => { b.Pattern = SchedulePatternKind.MonthlyLastDay; b.EveryN = 1; b.StartDate = new DateOnly(2026, 6, 30); },
        ["last Friday plus 5 days"] = b =>
        {
            b.Pattern = SchedulePatternKind.MonthlyNthWeekday;
            b.Nth = WeekOfMonth.Last;
            b.Weekday = DayOfWeek.Friday;
            b.EveryN = 1;
            b.OffsetDays = 5;
            b.StartDate = new DateOnly(2026, 6, 1);
        },
        ["twice monthly"] = b => { b.Pattern = SchedulePatternKind.TwiceMonthly; b.DayOfMonth = 1; b.SecondDayOfMonth = 15; b.StartDate = new DateOnly(2026, 6, 1); },
        ["inactive"] = b => { Monthly(b, 20, 1, null, "2026-06-20"); b.IsActive = false; },
        ["every 100,000 months"] = b => Monthly(b, 15, 100_000, "2026-12-01", "2026-12-04"),
        ["every 100,000 weeks"] = b => Weeks(b, "2026-12-04", 100_000),
        ["set aside"] = b => { Monthly(b, 5, 1, null, "2026-06-05"); b.Mode = NeedMode.SetAside; },
        ["yearly on 29 February from 2024"] = b => Monthly(b, 29, 12, "2024-02-01", "2024-02-29"),
        ["monthly from a start after today"] = b => Monthly(b, 10, 1, null, "2027-06-10"),
        ["monthly with no date left before 3000"] = b => Monthly(b, 5, 1, null, "2999-12-20"),
        ["a one-off due 15 June 2027 saving from January"] = b => OneOff(b, "2027-06-15", "2027-01-01"),
        ["a one-off whose date has passed"] = b => OneOff(b, "2026-11-20", "2026-09-01"),
    };

    private static void OneOff(ScheduledItem b, string date, string saveFrom)
    {
        b.Pattern = SchedulePatternKind.Once;
        b.Anchor = DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture);
        b.StartDate = b.Anchor.Value;
        b.SaveFrom = DateOnly.Parse(saveFrom, System.Globalization.CultureInfo.InvariantCulture);
    }

    public static TheoryData<string, string> ShapeNames
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var key in Shapes.Keys)
                foreach (var today in new[] { Today, ShortMonthToday }) data.Add(key, today);
            return data;
        }
    }

    internal static async Task<Guid> StoreBill(FixedDateApp app, Guid categoryId, Action<ScheduledItem> shape, Guid? id = null)
    {
        var bill = new ScheduledItem { Kind = ScheduledKind.Bill, Name = "Stored name", CategoryId = categoryId, AmountCents = 12_000 };
        if (id is Guid given) bill.Id = given;
        shape(bill);
        await app.WithDbAsync(async db =>
        {
            db.Add(bill);
            await db.SaveChangesAsync();
        });
        return bill.Id;
    }

    /// <summary>Every stored field of the category's need rows and bills, and its priority, read past the budget filter.</summary>
    internal static async Task<string> StoredAsync(FixedDateApp app, Guid categoryId)
    {
        var text = new StringBuilder();
        await app.WithDbAsync(async db =>
        {
            foreach (var n in await db.Set<NeedRow>().IgnoreQueryFilters().AsNoTracking().Where(n => n.CategoryId == categoryId).ToListAsync())
                text.AppendLine($"need {n.Id} {n.BudgetId} {n.Kind} {n.AmountCents} {n.Mode}");
            foreach (var b in (await db.Set<ScheduledItem>().IgnoreQueryFilters().AsNoTracking().Where(s => s.CategoryId == categoryId).ToListAsync()).OrderBy(b => b.Id))
                text.AppendLine(JsonSerializer.Serialize(b));
            var c = await db.Set<Category>().IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == categoryId);
            text.AppendLine($"priority {c.Priority}");
        });
        return text.ToString();
    }

    internal static async Task<List<ScheduledItem>> BillsAsync(FixedDateApp app, Guid categoryId)
    {
        var bills = new List<ScheduledItem>();
        await app.WithDbAsync(async db => bills = await db.Set<ScheduledItem>().IgnoreQueryFilters().AsNoTracking().Where(s => s.CategoryId == categoryId).ToListAsync());
        return bills;
    }

    private static async Task<List<NeedRow>> NeedRowsAsync(FixedDateApp app, Guid categoryId)
    {
        var rows = new List<NeedRow>();
        await app.WithDbAsync(async db => rows = await db.Set<NeedRow>().IgnoreQueryFilters().AsNoTracking().Where(n => n.CategoryId == categoryId).ToListAsync());
        return rows;
    }

    private static async Task<string> NeededAsync(FixedDateApp app, Guid categoryId)
    {
        var figures = new List<string>();
        foreach (var month in Months) figures.Add($"{month} {(await app.Month(month)).Figures(categoryId).Cents("monthNeededCents")}");
        return string.Join(", ", figures);
    }

    private static Task<JsonElement> Read(FixedDateApp app, Guid categoryId) => app.Api.Get(Path(categoryId));

    private static Task<HttpResponseMessage> Send(FixedDateApp app, Guid categoryId, string json) => app.Api.Send(HttpMethod.Put, Path(categoryId), json);

    private static Task<HttpResponseMessage> Put(FixedDateApp app, Guid categoryId, object? body) => app.Api.Put(Path(categoryId), body);

    private static string Edited(JsonElement read, Action<JsonObject> edit)
    {
        var node = JsonNode.Parse(read.GetRawText())!.AsObject();
        edit(node);
        return node.ToJsonString();
    }

    private static object ByDate(string nextDue, int everyMonths = 1, int? dayOfMonth = null, Guid? scheduledItemId = null, long amountCents = 5_000, string? priority = null) =>
        new { kind = "byDate", amountCents, mode = "topUp", priority, byDate = new { repeat = "months", nextDue, everyMonths, dayOfMonth, scheduledItemId, isActive = true } };

    // ---- The round trip ----

    [Theory]
    [MemberData(nameof(ShapeNames))]
    public async Task A_need_by_a_date_read_and_sent_back_unchanged_changes_no_stored_field_and_no_months_Needed(string shape, string today)
    {
        using var app = new FixedDateApp(today);
        var category = await app.Category(BudgetKit.Name("Echo"));
        await StoreBill(app, category, Shapes[shape]);
        var stored = await StoredAsync(app, category);
        var needed = await NeededAsync(app, category);

        var read = await Read(app, category);
        Assert.Equal("byDate", read.Str("kind"));
        var answer = await app.Api.Ok(Send(app, category, read.GetRawText()));

        Assert.Equal(stored, await StoredAsync(app, category));
        Assert.Equal(needed, await NeededAsync(app, category));
        Assert.Equal(read.GetRawText(), answer.GetRawText());
    }

    [Theory]
    [InlineData("weekly")]
    [InlineData("fortnightly")]
    [InlineData("monthly")]
    [InlineData("none")]
    public async Task An_amount_need_or_none_read_and_sent_back_unchanged_changes_nothing(string kind)
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Echo"));
        if (kind != "none") await app.Api.Ok(Put(app, category, new { kind, amountCents = 2_500, mode = "setAside" }));
        var stored = await StoredAsync(app, category);
        var needed = await NeededAsync(app, category);

        var read = await Read(app, category);
        Assert.Equal(kind, read.Str("kind"));
        var answer = await app.Api.Ok(Send(app, category, read.GetRawText()));

        Assert.Equal(stored, await StoredAsync(app, category));
        Assert.Equal(needed, await NeededAsync(app, category));
        Assert.Equal(read.GetRawText(), answer.GetRawText());
    }

    [Theory]
    [InlineData("monthly", "2026-12-15")]
    [InlineData("monthly", "2026-12-05")]
    [InlineData("fortnightly", "2026-12-04")]
    [InlineData("weekly", "2026-12-14")]
    public async Task A_loans_repayment_read_and_sent_back_unchanged_changes_nothing(string frequency, string nextDue)
    {
        using var app = new FixedDateApp(Today);
        var loan = await app.Api.CreateAccount(BudgetKit.Name("Home loan"), group: "loan", openingCents: -40_000_000, asAt: "2026-11-01",
            loan: new { rateBasisPoints = 550, repaymentCents = 320_000, frequency, nextDue });
        var repayment = (await app.Api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        var stored = await StoredAsync(app, repayment);
        var needed = await NeededAsync(app, repayment);

        var read = await Read(app, repayment);
        Assert.True(read.GetProperty("loan").GetProperty("isRepayment").GetBoolean());
        Assert.True(read.GetProperty("loan").GetProperty("followsLoan").GetBoolean());
        await app.Api.Ok(Send(app, repayment, read.GetRawText()));

        Assert.Equal(stored, await StoredAsync(app, repayment));
        Assert.Equal(needed, await NeededAsync(app, repayment));
    }

    [Fact]
    public async Task Changing_only_the_priority_of_a_need_due_on_the_5th_since_5_June_leaves_Decembers_Needed_alone()
    {
        // The reviewer's case: today 10 December is after this month's date, so the next date the window reads is 5 January.
        // A window that sent that date back as the start would have dropped December's date and its Needed.
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Phone"));
        await StoreBill(app, category, Shapes["monthly on the 5th from 5 June (today after this month's date)"]);
        var december = (await app.Month("2026-12")).Figures(category).Cents("monthNeededCents");
        Assert.Equal(12_000, december);
        var before = await BillsAsync(app, category);

        var read = await Read(app, category);
        Assert.Equal("2027-01-05", read.GetProperty("byDate").Str("nextDue"));
        var answer = await app.Api.Ok(Send(app, category, Edited(read, n => n["priority"] = "critical")));

        Assert.Equal("critical", answer.Str("priority"));
        Assert.Equal(december, (await app.Month("2026-12")).Figures(category).Cents("monthNeededCents"));
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(await BillsAsync(app, category)));
    }

    // ---- What the read says ----

    [Fact]
    public async Task The_read_describes_a_monthly_need_a_legacy_weeks_one_and_a_rule_the_window_does_not_build()
    {
        using var app = new FixedDateApp(Today);
        var monthly = await app.Category(BudgetKit.Name("Streaming"));
        var monthlyId = await StoreBill(app, monthly, b => { Monthly(b, 15, 1, null, "2026-06-15"); b.AmountCents = 2_800; });
        var read = await Read(app, monthly);
        Assert.Equal(("byDate", 2_800L, "topUp", "important"), (read.Str("kind"), read.Cents("amountCents"), read.Str("mode"), read.Str("priority")));
        var byDate = read.GetProperty("byDate");
        Assert.Equal(monthlyId, byDate.GetProperty("scheduledItemId").GetGuid());
        Assert.Equal(("2026-12-15", "months", 1, 15, true), (byDate.Str("nextDue"), byDate.Str("repeat"), byDate.GetProperty("everyMonths").GetInt32(),
            byDate.GetProperty("dayOfMonth").GetInt32(), byDate.GetProperty("isActive").GetBoolean()));
        var stored = byDate.GetProperty("stored");
        Assert.True(stored.GetProperty("offered").GetBoolean());
        Assert.Equal(JsonValueKind.Null, stored.GetProperty("words").ValueKind);
        Assert.Equal(JsonValueKind.Null, stored.GetProperty("weekendRule").ValueKind);
        Assert.Equal(0, stored.GetProperty("daysAfter").GetInt32());
        Assert.False(read.GetProperty("loan").GetProperty("isRepayment").GetBoolean());

        var fortnightly = await app.Category(BudgetKit.Name("Rent"));
        await StoreBill(app, fortnightly, b => Weeks(b, "2026-12-04", 2));
        var weeks = (await Read(app, fortnightly)).GetProperty("byDate");
        Assert.Equal(("keep", "2026-12-18"), (weeks.Str("repeat"), weeks.Str("nextDue")));
        Assert.Equal(JsonValueKind.Null, weeks.GetProperty("everyMonths").ValueKind);
        Assert.False(weeks.GetProperty("stored").GetProperty("offered").GetBoolean());
        Assert.Equal("Every 2 weeks", weeks.GetProperty("stored").Str("words"));

        var ruled = await app.Category(BudgetKit.Name("Insurance"));
        await StoreBill(app, ruled, b => { Monthly(b, 15, 1, null, "2026-06-15"); b.WeekendRule = WeekendRule.PreviousWeekday; b.OffsetDays = 2; });
        var withRule = (await Read(app, ruled)).GetProperty("byDate");
        Assert.Equal(("keep", 1, 15), (withRule.Str("repeat"), withRule.GetProperty("everyMonths").GetInt32(), withRule.GetProperty("dayOfMonth").GetInt32()));
        Assert.True(withRule.GetProperty("stored").GetProperty("offered").GetBoolean());
        Assert.Equal(("previousWeekday", 2), (withRule.GetProperty("stored").Str("weekendRule"), withRule.GetProperty("stored").GetProperty("daysAfter").GetInt32()));

        var lastDay = await app.Category(BudgetKit.Name("Card fee"));
        await StoreBill(app, lastDay, Shapes["last day of the month"]);
        Assert.Equal("Last day of the month", (await Read(app, lastDay)).GetProperty("byDate").GetProperty("stored").Str("words"));
        var lastFriday = await app.Category(BudgetKit.Name("Club"));
        await StoreBill(app, lastFriday, Shapes["last Friday plus 5 days"]);
        Assert.Equal("Last Friday of the month", (await Read(app, lastFriday)).GetProperty("byDate").GetProperty("stored").Str("words"));
        var twice = await app.Category(BudgetKit.Name("Tutor"));
        await StoreBill(app, twice, Shapes["twice monthly"]);
        Assert.Equal("The 1st and 15th of each month", (await Read(app, twice)).GetProperty("byDate").GetProperty("stored").Str("words"));
    }

    [Fact]
    public async Task An_inactive_need_by_a_date_still_reads_its_next_date_from_today()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Gym"));
        await StoreBill(app, category, Shapes["inactive"]);
        var byDate = (await Read(app, category)).GetProperty("byDate");
        Assert.Equal(("2026-12-20", false), (byDate.Str("nextDue"), byDate.GetProperty("isActive").GetBoolean()));
    }

    [Fact]
    public async Task A_category_with_no_need_and_the_monthly_buffer_read_as_none()
    {
        using var app = new FixedDateApp(Today);
        var plain = await app.Category(BudgetKit.Name("Plain"));
        var none = await Read(app, plain);
        Assert.Equal(("none", 0L, "topUp"), (none.Str("kind"), none.Cents("amountCents"), none.Str("mode")));
        Assert.Equal(JsonValueKind.Null, none.GetProperty("byDate").ValueKind);

        var food = await app.Category(BudgetKit.Name("Food"));
        await app.SetNeed(food, "weekly", 2_500);
        var buffer = await app.Category(BudgetKit.Name("Buffer"));
        await app.Api.Ok(app.Api.Patch($"/api/categories/{buffer}", new { isMonthlyBuffer = true }));
        Assert.True((await app.Month("2026-12")).Figures(buffer).Cents("monthNeededCents") > 0);
        Assert.Equal("none", (await Read(app, buffer)).Str("kind"));
    }

    // ---- The transition matrix ----

    private static readonly string[] Kinds = ["none", "weekly", "fortnightly", "monthly", "byDate"];

    private static object Body(string kind, string? priority = null) => kind switch
    {
        "none" => new { kind, priority },
        "byDate" => ByDate("2027-01-07", priority: priority),
        _ => new { kind, amountCents = 5_000, mode = "topUp", priority },
    };

    [Fact]
    public async Task Every_kind_becomes_every_other_kind_in_one_write_with_the_priority()
    {
        using var app = new FixedDateApp(Today);
        foreach (var from in Kinds)
        {
            foreach (var to in Kinds)
            {
                var category = await app.Category(BudgetKit.Name($"{from} to {to}"));
                if (from != "none") await app.Api.Ok(Put(app, category, Body(from)));
                var billBefore = (await BillsAsync(app, category)).SingleOrDefault()?.Id;

                var answer = await app.Api.Ok(Put(app, category, Body(to, "flexible")));

                var why = $"{from} to {to}";
                Assert.True(to == answer.Str("kind"), why);
                Assert.True("flexible" == answer.Str("priority"), why);
                var rows = await NeedRowsAsync(app, category);
                var bills = await BillsAsync(app, category);
                if (to is "weekly" or "fortnightly" or "monthly")
                {
                    var row = Assert.Single(rows);
                    Assert.True(to == JsonNamingPolicy.CamelCase.ConvertName(row.Kind.ToString()), why);
                }
                else Assert.True(rows.Count == 0, why);
                if (to == "byDate")
                {
                    var bill = Assert.Single(bills);
                    // Updated in place: a need by a date that was there keeps its row.
                    if (from == "byDate") Assert.True(billBefore == bill.Id, why);
                }
                else Assert.True(bills.Count == 0, why);
                Assert.Equal("flexible", (await Read(app, category)).Str("priority"));
            }
        }
    }

    [Fact]
    public async Task An_empty_or_null_body_removes_the_need()
    {
        using var app = new FixedDateApp(Today);
        var weekly = await app.Category(BudgetKit.Name("Weekly"));
        await app.SetNeed(weekly, "weekly", 2_500);
        await app.Api.Ok(Send(app, weekly, "null"));
        Assert.Empty(await NeedRowsAsync(app, weekly));

        var dated = await app.Category(BudgetKit.Name("Dated"));
        await StoreBill(app, dated, Shapes["every 2 weeks"]);
        var answer = await app.Api.Ok(Send(app, dated, ""));
        Assert.Equal("none", answer.Str("kind"));
        Assert.Empty(await BillsAsync(app, dated));
    }

    // ---- Atomicity ----

    /// <summary>Counts every save the app starts.</summary>
    private sealed class SaveCounter : SaveChangesInterceptor
    {
        private int _saves;

        public int Saves => _saves;

        public void Reset() => Interlocked.Exchange(ref _saves, 0);

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _saves);
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task A_write_the_database_refuses_part_way_through_its_save_leaves_the_need_and_the_priority_column_for_column()
    {
        // The duplicate lands in the write's own save, so its statements reach the database (the Need row's delete, the
        // priority's update, the new need by a date) and the unique index refuses the batch after some of them have run.
        Guid category = default, budget = default;
        var duplicate = new DuplicateAtSave(() => category, () => budget);
        using var app = new FixedDateApp(Today, duplicate);
        category = await app.Category(BudgetKit.Name("Weekly"));
        await app.WithDbAsync(async db => budget = (await db.Set<Category>().SingleAsync(c => c.Id == category)).BudgetId);
        await app.Api.Ok(Put(app, category, new { kind = "weekly", amountCents = 2_500, mode = "setAside", priority = "flexible" }));
        var before = await StoredAsync(app, category);
        Assert.Contains("need ", before);
        Assert.Contains("priority Flexible", before);

        duplicate.On = true;
        var refused = await Put(app, category, Body("byDate", "critical"));

        Assert.Equal(OneNeed.ClashWords, await UndoApp.Refused(refused, HttpStatusCode.Conflict, null));
        Assert.False(duplicate.On);
        Assert.Equal(before, await StoredAsync(app, category));
        Assert.Empty(await BillsAsync(app, category));
    }

    [Fact]
    public async Task Every_transition_saves_once()
    {
        var counter = new SaveCounter();
        using var app = new FixedDateApp(Today, counter);
        foreach (var from in Kinds)
        {
            foreach (var to in Kinds)
            {
                var category = await app.Category(BudgetKit.Name($"{from} to {to}"));
                if (from != "none") await app.Api.Ok(Put(app, category, Body(from)));
                counter.Reset();
                await app.Api.Ok(Put(app, category, Body(to, "critical")));
                Assert.True(counter.Saves == 1, $"{from} to {to}: {counter.Saves} saves");
            }
        }
    }

    [Fact]
    public async Task A_refused_write_leaves_everything_as_it_was()
    {
        using var app = new FixedDateApp(Today);
        var dated = await app.Category(BudgetKit.Name("Dated"));
        await StoreBill(app, dated, Shapes["monthly on the 20th (today before this month's date)"]);
        var before = await StoredAsync(app, dated);

        await UndoApp.Refused(await Put(app, dated, new { kind = "byDate", amountCents = 1, priority = "critical", byDate = new { repeat = "keep", scheduledItemId = Guid.NewGuid() } }),
            HttpStatusCode.Conflict, "need_by_date_stale");
        await UndoApp.Refused(await Put(app, dated, new { kind = "weekly", amountCents = -1, priority = "critical" }), HttpStatusCode.BadRequest, "need_invalid");
        await UndoApp.Refused(await Put(app, dated, ByDate("2027-01-07", dayOfMonth: 8, priority: "critical")), HttpStatusCode.BadRequest, "need_invalid");

        Assert.Equal(before, await StoredAsync(app, dated));
    }

    // ---- Rebuilding from the date the owner chose ----

    [Fact]
    public async Task A_changed_date_rebuilds_the_schedule_from_it_and_its_first_date_is_that_date()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Phone"));
        var id = await StoreBill(app, category, Shapes["monthly on the 5th from 5 June (today after this month's date)"]);
        var read = await Read(app, category);

        // The day goes with the date: left out, it is the date's own day.
        var answer = await app.Api.Ok(Send(app, category, Edited(read, n => { n["byDate"]!["nextDue"] = "2027-01-07"; n["byDate"]!.AsObject().Remove("dayOfMonth"); })));

        var bill = Assert.Single(await BillsAsync(app, category));
        Assert.Equal(id, bill.Id);
        Assert.Equal((SchedulePatternKind.MonthlyOnDay, 7, 1, new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 7)),
            (bill.Pattern, bill.DayOfMonth!.Value, bill.EveryN!.Value, bill.Anchor!.Value, bill.StartDate));
        Assert.Equal(("2027-01-07", 7), (answer.GetProperty("byDate").Str("nextDue"), answer.GetProperty("byDate").GetProperty("dayOfMonth").GetInt32()));
    }

    [Fact]
    public async Task A_changed_number_of_months_rebuilds_anchored_at_the_dates_month()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Water"));
        await StoreBill(app, category, Shapes["monthly on the 20th (today before this month's date)"]);
        var read = await Read(app, category);

        await app.Api.Ok(Send(app, category, Edited(read, n => n["byDate"]!["everyMonths"] = 3)));

        var bill = Assert.Single(await BillsAsync(app, category));
        Assert.Equal((20, 3, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 20)), (bill.DayOfMonth!.Value, bill.EveryN!.Value, bill.Anchor!.Value, bill.StartDate));
    }

    [Fact]
    public async Task Choosing_months_on_a_stored_rule_rebuilds_and_clears_the_weekend_rule_and_the_days_after()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Insurance"));
        await StoreBill(app, category, Shapes["monthly with a weekend rule and days before"]);
        var read = await Read(app, category);
        Assert.Equal("keep", read.GetProperty("byDate").Str("repeat"));

        await app.Api.Ok(Send(app, category, Edited(read, n => { n["byDate"]!["repeat"] = "months"; n["byDate"]!["nextDue"] = "2027-01-15"; })));

        var bill = Assert.Single(await BillsAsync(app, category));
        Assert.Equal((WeekendRule.None, 0, 15, new DateOnly(2027, 1, 15)), (bill.WeekendRule, bill.OffsetDays, bill.DayOfMonth!.Value, bill.StartDate));
    }

    [Fact]
    public async Task The_31st_clamps_and_29_February_every_12_months_is_accepted()
    {
        using var app = new FixedDateApp(Today);
        var clamped = await app.Category(BudgetKit.Name("Rent"));
        var answer = await app.Api.Ok(Put(app, clamped, ByDate("2027-04-30", dayOfMonth: 31)));
        Assert.Equal(("2027-04-30", 31), (answer.GetProperty("byDate").Str("nextDue"), answer.GetProperty("byDate").GetProperty("dayOfMonth").GetInt32()));
        var bill = Assert.Single(await BillsAsync(app, clamped));
        Assert.Equal((31, new DateOnly(2027, 4, 30)), (bill.DayOfMonth!.Value, bill.StartDate));

        var leap = await app.Category(BudgetKit.Name("Rego"));
        var leapAnswer = await app.Api.Ok(Put(app, leap, ByDate("2028-02-29", everyMonths: 12)));
        Assert.Equal(("2028-02-29", 12, 29), (leapAnswer.GetProperty("byDate").Str("nextDue"),
            leapAnswer.GetProperty("byDate").GetProperty("everyMonths").GetInt32(), leapAnswer.GetProperty("byDate").GetProperty("dayOfMonth").GetInt32()));
    }

    [Theory]
    [InlineData("2027-01-07", 8)]
    [InlineData("2027-04-30", 29)]
    [InlineData("2027-04-29", 31)]
    public async Task A_day_of_month_that_is_not_the_dates_own_or_its_month_end_clamp_is_refused(string nextDue, int day)
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Water"));
        await UndoApp.Refused(await Put(app, category, ByDate(nextDue, dayOfMonth: day)), HttpStatusCode.BadRequest, "need_invalid");
        Assert.Empty(await BillsAsync(app, category));
    }

    [Fact]
    public async Task Bounds_are_refused_before_anything_is_saved()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Bounded"));
        foreach (var body in new[]
        {
            ByDate("2027-01-07", everyMonths: 0), ByDate("2027-01-07", everyMonths: 121), ByDate("3000-01-07"), ByDate("1899-12-31"),
            ByDate("2027-01-07", amountCents: ImportPlanner.MaxCents + 1), ByDate("2027-01-07", amountCents: -1),
            new { kind = "monthly", amountCents = ImportPlanner.MaxCents + 1 }, (object)new { amountCents = 100 },
            new { kind = "byDate", amountCents = 100 },
        })
            await UndoApp.Refused(await Put(app, category, body), HttpStatusCode.BadRequest, "need_invalid");
        Assert.Empty(await BillsAsync(app, category));
        Assert.Empty(await NeedRowsAsync(app, category));
    }

    [Theory]
    [InlineData("""{"kind":"bill","amountCents":100}""")]
    [InlineData("""{"kind":"buffer","amountCents":100}""")]
    [InlineData("""{"kind":"byDate","amountCents":100,"byDate":{"repeat":"weeks","nextDue":"2027-01-07"}}""")]
    public async Task A_word_the_write_does_not_take_is_the_general_unreadable_refusal(string json)
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Words"));
        Assert.Equal(Budgeting.Api.Logging.RequestLog.UnreadableDetail, await TestApi.Problem(await Send(app, category, json), HttpStatusCode.BadRequest));
    }

    // ---- Keep ----

    [Fact]
    public async Task Keep_leaves_the_whole_stored_schedule_and_changes_only_the_amount_mode_and_active()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Rent"));
        await StoreBill(app, category, b => { Weeks(b, "2026-12-04", 2); b.WeekendRule = WeekendRule.NextWeekday; b.OffsetDays = 1; });
        var before = Assert.Single(await BillsAsync(app, category));
        var read = await Read(app, category);

        await app.Api.Ok(Send(app, category, Edited(read, n =>
        {
            n["amountCents"] = 99_000;
            n["mode"] = "setAside";
            n["byDate"]!["isActive"] = false;
            n["byDate"]!["nextDue"] = "2030-01-01"; // ignored with keep
        })));

        var after = Assert.Single(await BillsAsync(app, category));
        Assert.Equal((99_000L, NeedMode.SetAside, false), (after.AmountCents, after.Mode, after.IsActive));
        after.AmountCents = before.AmountCents;
        after.Mode = before.Mode;
        after.IsActive = before.IsActive;
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(after));
    }

    [Fact]
    public async Task Keep_with_another_id_or_with_nothing_stored_is_a_409_that_names_it()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Rent"));
        await StoreBill(app, category, Shapes["every 2 weeks"]);
        var read = await Read(app, category);
        await UndoApp.Refused(await Send(app, category, Edited(read, n => n["byDate"]!["scheduledItemId"] = Guid.NewGuid().ToString())),
            HttpStatusCode.Conflict, "need_by_date_stale");
        await UndoApp.Refused(await Send(app, category, Edited(read, n => n["byDate"]!.AsObject().Remove("scheduledItemId"))),
            HttpStatusCode.Conflict, "need_by_date_stale");

        var weekly = await app.Category(BudgetKit.Name("Groceries"));
        await app.SetNeed(weekly, "weekly", 2_500);
        await UndoApp.Refused(await Put(app, weekly, new { kind = "byDate", amountCents = 100, byDate = new { repeat = "keep", scheduledItemId = Guid.NewGuid() } }),
            HttpStatusCode.Conflict, "need_by_date_stale");
        Assert.Single(await NeedRowsAsync(app, weekly));

        // An id with months that is not the stored one is refused the same way.
        await UndoApp.Refused(await Put(app, category, ByDate("2027-01-07", scheduledItemId: Guid.NewGuid())), HttpStatusCode.Conflict, "need_by_date_stale");
    }

    // ---- Refusals by the category ----

    [Fact]
    public async Task The_buffer_takes_no_need_of_any_kind_but_takes_none_and_a_priority()
    {
        using var app = new FixedDateApp(Today);
        var buffer = await app.Category(BudgetKit.Name("Buffer"));
        await app.Api.Ok(app.Api.Patch($"/api/categories/{buffer}", new { isMonthlyBuffer = true }));
        foreach (var kind in Kinds.Where(k => k != "none"))
            await UndoApp.Refused(await Put(app, buffer, Body(kind)), HttpStatusCode.Conflict, "buffer_takes_no_need");
        var answer = await app.Api.Ok(Put(app, buffer, Body("none", "critical")));
        Assert.Equal(("none", "critical"), (answer.Str("kind"), answer.Str("priority")));
    }

    [Fact]
    public async Task A_category_holding_line_items_and_a_cards_payment_category_take_only_none_with_one_status_for_every_kind()
    {
        using var app = new FixedDateApp(Today);
        var group = await app.Api.CreateGroup(BudgetKit.Name("Bills"));
        var parent = await app.Api.CreateCategory(group, BudgetKit.Name("Utilities"));
        await app.Api.CreateCategory(group, BudgetKit.Name("Water"), parent);
        var card = await app.Api.CreateAccount(BudgetKit.Name("Rewards card"), group: "credit", asAt: "2026-11-01");
        var cardPayment = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();

        foreach (var kind in Kinds.Where(k => k != "none"))
        {
            await UndoApp.Refused(await Put(app, parent, Body(kind)), HttpStatusCode.Conflict, "need_on_parent");
            await UndoApp.Refused(await Put(app, cardPayment, Body(kind)), HttpStatusCode.Conflict, "need_on_card_payment");
        }
        await app.Api.Ok(Put(app, parent, Body("none")));
        await app.Api.Ok(Put(app, cardPayment, Body("none")));

        // The old scheduled-items door says the same.
        var bill = new { kind = "bill", name = "Water", amountCents = 100, startDate = "2026-12-01", schedule = new { pattern = "monthlyOnDay", dayOfMonth = 1 } };
        await UndoApp.Refused(await app.Api.Post("/api/scheduled-items", new { bill.kind, bill.name, bill.amountCents, categoryId = parent, bill.startDate, bill.schedule }),
            HttpStatusCode.Conflict, "need_on_parent");
        await UndoApp.Refused(await app.Api.Post("/api/scheduled-items", new { bill.kind, bill.name, bill.amountCents, categoryId = cardPayment, bill.startDate, bill.schedule }),
            HttpStatusCode.Conflict, "need_on_card_payment");
    }

    [Fact]
    public async Task An_unknown_category_is_404_for_the_read_the_write_and_the_preview()
    {
        using var app = new FixedDateApp(Today);
        var id = Guid.NewGuid();
        await TestApi.Problem(await app.Api.Client.GetAsync(app.Api.Url(Path(id))), HttpStatusCode.NotFound);
        await TestApi.Problem(await Put(app, id, Body("weekly")), HttpStatusCode.NotFound);
        await TestApi.Problem(await app.Api.Post(Path(id) + "/preview", Body("weekly")), HttpStatusCode.NotFound);
    }

    // ---- Loans ----

    private static async Task<(Guid Loan, Guid Repayment)> LoanAsync(FixedDateApp app, string frequency = "monthly", string nextDue = "2026-12-15")
    {
        var loan = await app.Api.CreateAccount(BudgetKit.Name("Car loan"), group: "loan", openingCents: -2_000_000, asAt: "2026-11-01",
            loan: new { rateBasisPoints = 700, repaymentCents = 50_000, frequency, nextDue });
        return (loan, (await app.Api.Account(loan)).GetProperty("paymentCategoryId").GetGuid());
    }

    private static object Terms(long repaymentCents, string nextDue, string frequency = "monthly") =>
        new { loan = new { rateBasisPoints = 700, repaymentCents, frequency, nextDue } };

    /// <summary>What the account window sends when the next repayment was not edited: the terms without a date (SPEC 4.8).</summary>
    private static object Unedited(long repaymentCents, string frequency = "monthly") =>
        new { loan = new { rateBasisPoints = 700, repaymentCents, frequency } };

    [Fact]
    public async Task A_loans_repayment_saved_unchanged_still_follows_a_change_of_terms()
    {
        using var app = new FixedDateApp(Today);
        var (loan, repayment) = await LoanAsync(app);
        var read = await Read(app, repayment);
        await app.Api.Ok(Send(app, repayment, Edited(read, n => n["priority"] = "flexible")));

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", Terms(60_000, "2026-12-20")));

        var after = await Read(app, repayment);
        Assert.Equal((60_000L, "2026-12-20", 20), (after.Cents("amountCents"), after.GetProperty("byDate").Str("nextDue"), after.GetProperty("byDate").GetProperty("dayOfMonth").GetInt32()));
        Assert.True(after.GetProperty("loan").GetProperty("followsLoan").GetBoolean());
    }

    [Fact]
    public async Task A_loans_repayment_reads_the_terms_and_which_of_amount_and_schedule_still_follow_them()
    {
        using var app = new FixedDateApp(Today);
        var (_, repayment) = await LoanAsync(app);
        var loan = (await Read(app, repayment)).GetProperty("loan");
        Assert.Equal((true, 50_000L, "monthly", true, true, true), (loan.GetProperty("isRepayment").GetBoolean(), loan.Cents("repaymentCents"), loan.Str("frequency"),
            loan.GetProperty("amountFollows").GetBoolean(), loan.GetProperty("scheduleFollows").GetBoolean(), loan.GetProperty("followsLoan").GetBoolean()));

        var read = await Read(app, repayment);
        loan = (await app.Api.Ok(Send(app, repayment, Edited(read, n => n["amountCents"] = 55_000)))).GetProperty("loan");
        Assert.Equal((false, true, false), (loan.GetProperty("amountFollows").GetBoolean(), loan.GetProperty("scheduleFollows").GetBoolean(), loan.GetProperty("followsLoan").GetBoolean()));

        read = await Read(app, repayment);
        loan = (await app.Api.Ok(Send(app, repayment, Edited(read, n => { n["amountCents"] = 50_000; n["byDate"]!["everyMonths"] = 2; })))).GetProperty("loan");
        Assert.Equal((true, false, false), (loan.GetProperty("amountFollows").GetBoolean(), loan.GetProperty("scheduleFollows").GetBoolean(), loan.GetProperty("followsLoan").GetBoolean()));

        var plain = (await Read(app, await app.Category(BudgetKit.Name("Plain")))).GetProperty("loan");
        Assert.Equal((false, JsonValueKind.Null, JsonValueKind.Null, false, false), (plain.GetProperty("isRepayment").GetBoolean(), plain.GetProperty("repaymentCents").ValueKind,
            plain.GetProperty("frequency").ValueKind, plain.GetProperty("amountFollows").GetBoolean(), plain.GetProperty("scheduleFollows").GetBoolean()));
    }

    [Fact]
    public async Task An_amount_the_owner_changed_stays_when_the_terms_change()
    {
        using var app = new FixedDateApp(Today);
        var (loan, repayment) = await LoanAsync(app);
        var read = await Read(app, repayment);
        var changed = await app.Api.Ok(Send(app, repayment, Edited(read, n => n["amountCents"] = 55_000)));
        Assert.False(changed.GetProperty("loan").GetProperty("followsLoan").GetBoolean());

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", Terms(60_000, "2026-12-15")));

        Assert.Equal(55_000, (await Read(app, repayment)).Cents("amountCents"));
    }

    [Fact]
    public async Task None_on_a_loans_repayment_sticks_when_its_terms_are_saved_and_the_need_window_can_add_it_back()
    {
        // Owner, 3 December 2026: deleting a loan's repayment need sticks.
        using var app = new FixedDateApp(Today);
        var (loan, repayment) = await LoanAsync(app);
        await app.Api.Ok(Put(app, repayment, Body("none")));
        Assert.Empty(await BillsAsync(app, repayment));

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", Unedited(50_000)));

        Assert.Empty(await BillsAsync(app, repayment));
        Assert.Equal("none", (await Read(app, repayment)).Str("kind"));

        // The need window adds it back as any need by a date.
        await app.Api.Ok(Put(app, repayment, Body("byDate")));
        Assert.Single(await BillsAsync(app, repayment));
    }

    [Fact]
    public async Task Renaming_a_loan_leaves_its_repayments_stored_name_alone_and_every_read_names_the_category()
    {
        using var app = new FixedDateApp(Today);
        var (loan, repayment) = await LoanAsync(app);
        var storedName = Assert.Single(await BillsAsync(app, repayment)).Name;

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { name = "Ute loan" }));

        Assert.Equal(storedName, Assert.Single(await BillsAsync(app, repayment)).Name);
        var listed = (await app.Api.Get("/api/scheduled-items")).EnumerateArray().Single(i => i.GetProperty("categoryId").GetGuid() == repayment);
        Assert.Equal("Ute loan", listed.Str("name"));
    }

    // ---- The echo rule holds only for a date the read would send ----

    /// <summary>A clock whose today the test moves.</summary>
    private sealed class MovableClock(DateOnly today) : TimeProvider
    {
        public DateOnly Today { get; set; } = today;

        public override DateTimeOffset GetUtcNow() => new(Today.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    [Fact]
    public async Task A_later_date_of_the_same_schedule_is_a_real_change_and_rebuilds_from_it()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Phone"));
        await StoreBill(app, category, Shapes["monthly on the 5th from 5 June (today after this month's date)"]);
        Assert.Equal(12_000, (await app.Month("2027-01")).Figures(category).Cents("monthNeededCents"));
        var read = await Read(app, category);
        Assert.Equal("2027-01-05", read.GetProperty("byDate").Str("nextDue"));

        await app.Api.Ok(Send(app, category, Edited(read, n => n["byDate"]!["nextDue"] = "2027-03-05")));

        var bill = Assert.Single(await BillsAsync(app, category));
        Assert.Equal((new DateOnly(2027, 3, 5), new DateOnly(2027, 3, 1)), (bill.StartDate, bill.Anchor!.Value));
        Assert.Equal(0, (await app.Month("2027-01")).Figures(category).Cents("monthNeededCents"));
        Assert.Equal(0, (await app.Month("2027-02")).Figures(category).Cents("monthNeededCents"));
        Assert.Equal(12_000, (await app.Month("2027-03")).Figures(category).Cents("monthNeededCents"));
    }

    [Fact]
    public async Task A_quarterly_need_moved_to_its_next_quarter_starts_there()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Rates"));
        await StoreBill(app, category, Shapes["every 3 months on the 15th"]);
        var read = await Read(app, category);
        Assert.Equal("2027-01-15", read.GetProperty("byDate").Str("nextDue"));

        await app.Api.Ok(Send(app, category, Edited(read, n => n["byDate"]!["nextDue"] = "2027-04-15")));

        var bill = Assert.Single(await BillsAsync(app, category));
        Assert.Equal((new DateOnly(2027, 4, 15), new DateOnly(2027, 4, 1), 3), (bill.StartDate, bill.Anchor!.Value, bill.EveryN!.Value));
        Assert.Equal("2027-04-15", (await Read(app, category)).GetProperty("byDate").Str("nextDue"));
    }

    [Fact]
    public async Task A_yearly_need_moved_a_year_out_starts_there()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Rego"));
        await StoreBill(app, category, Shapes["yearly on 29 February from 2024"]);
        var read = await Read(app, category);
        Assert.Equal(("2027-02-28", 29), (read.GetProperty("byDate").Str("nextDue"), read.GetProperty("byDate").GetProperty("dayOfMonth").GetInt32()));

        await app.Api.Ok(Send(app, category, Edited(read, n => n["byDate"]!["nextDue"] = "2028-02-29")));

        var bill = Assert.Single(await BillsAsync(app, category));
        Assert.Equal((new DateOnly(2028, 2, 29), 29, 12), (bill.StartDate, bill.DayOfMonth!.Value, bill.EveryN!.Value));
        Assert.Equal(0, (await app.Month("2027-02")).Figures(category).Cents("monthNeededCents"));
    }

    [Fact]
    public async Task A_need_read_before_its_date_passed_and_saved_after_still_changes_nothing()
    {
        var clock = new MovableClock(new DateOnly(2027, 1, 4));
        using var app = new FixedDateApp(clock);
        var category = await app.Category(BudgetKit.Name("Phone"));
        await StoreBill(app, category, Shapes["monthly on the 5th from 5 June (today after this month's date)"]);
        var read = await Read(app, category);
        Assert.Equal("2027-01-05", read.GetProperty("byDate").Str("nextDue"));
        var stored = await StoredAsync(app, category);

        clock.Today = new DateOnly(2027, 1, 6);
        var answer = await app.Api.Ok(Send(app, category, read.GetRawText()));

        Assert.Equal(stored, await StoredAsync(app, category));
        Assert.Equal("2027-02-05", answer.GetProperty("byDate").Str("nextDue"));
    }

    // ---- A schedule with no date left ----

    [Fact]
    public async Task A_schedule_with_no_date_left_reads_its_start_date_says_it_has_ended_and_saves_back_unchanged()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Late"));
        await StoreBill(app, category, Shapes["monthly with no date left before 3000"]);
        var stored = await StoredAsync(app, category);

        var read = await Read(app, category);
        Assert.Equal(("2999-12-20", true), (read.GetProperty("byDate").Str("nextDue"), read.GetProperty("byDate").GetProperty("ended").GetBoolean()));
        await app.Api.Ok(Send(app, category, read.GetRawText()));
        Assert.Equal(stored, await StoredAsync(app, category));

        var plain = await app.Category(BudgetKit.Name("Plain"));
        await StoreBill(app, plain, Shapes["monthly on the 20th (today before this month's date)"]);
        Assert.False((await Read(app, plain)).GetProperty("byDate").GetProperty("ended").GetBoolean());
    }

    // ---- A Need row and a need by a date on one category ----

    [Fact]
    public async Task A_category_with_a_Need_row_and_a_need_by_a_date_reads_the_Need_row_and_saves_back_unchanged()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Pair"));
        await app.Api.Ok(Put(app, category, new { kind = "fortnightly", amountCents = 40_000, mode = "setAside", priority = "critical" }));
        var rowBefore = Assert.Single(await NeedRowsAsync(app, category));
        await StoreBill(app, category, Shapes["monthly on the 20th (today before this month's date)"]);
        var needed = await NeededAsync(app, category);

        var read = await Read(app, category);
        Assert.Equal(("fortnightly", 40_000L), (read.Str("kind"), read.Cents("amountCents")));
        await app.Api.Ok(Send(app, category, read.GetRawText()));

        var rowAfter = Assert.Single(await NeedRowsAsync(app, category));
        Assert.Equal(JsonSerializer.Serialize(rowBefore), JsonSerializer.Serialize(rowAfter));
        Assert.Equal("critical", (await Read(app, category)).Str("priority"));
        Assert.Equal(needed, await NeededAsync(app, category));
        // The need by a date the Need row shadowed is removed by the write, as a second need by a date would be.
        Assert.Empty(await BillsAsync(app, category));
    }

    // ---- A stored need on a category that may no longer hold one ----

    [Fact]
    public async Task A_stored_need_on_a_category_that_may_not_hold_one_reads_mayHold_false_with_the_code_its_save_would_get()
    {
        using var app = new FixedDateApp(Today);
        var plain = await app.Category(BudgetKit.Name("Plain"));
        var plainRead = await Read(app, plain);
        Assert.True(plainRead.GetProperty("mayHold").GetBoolean());
        Assert.Equal(JsonValueKind.Null, plainRead.GetProperty("mayHoldCode").ValueKind);
        Assert.Equal(JsonValueKind.Null, plainRead.GetProperty("mayHoldDetail").ValueKind);

        // A buffer flagged after its need was stored, a category given line items after its need, a card's payment category
        // holding a need written straight to the database.
        var buffer = await app.Category(BudgetKit.Name("Buffer"));
        await app.SetNeed(buffer, "weekly", 2_500);
        var group = await app.Api.CreateGroup(BudgetKit.Name("Bills"));
        var parent = await app.Api.CreateCategory(group, BudgetKit.Name("Utilities"));
        await app.SetNeed(parent, "monthly", 9_000);
        var item = await app.Api.CreateCategory(group, BudgetKit.Name("Water"));
        var card = await app.Api.CreateAccount(BudgetKit.Name("Rewards card"), group: "credit", asAt: "2026-11-01");
        var cardPayment = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Category>().SingleAsync(c => c.Id == buffer)).IsMonthlyBuffer = true;
            (await db.Set<Category>().SingleAsync(c => c.Id == item)).ParentId = parent;
            db.Add(new NeedRow { CategoryId = cardPayment, Kind = NeedKind.Monthly, AmountCents = 100 });
            await db.SaveChangesAsync();
        });

        foreach (var (category, code) in new[] { (buffer, "buffer_takes_no_need"), (parent, "need_on_parent"), (cardPayment, "need_on_card_payment") })
        {
            var read = await Read(app, category);
            Assert.False(read.GetProperty("mayHold").GetBoolean());
            Assert.Equal(code, read.Str("mayHoldCode"));
            // The words are the refusal's own, built by the same code.
            Assert.Equal(await UndoApp.Refused(await Send(app, category, read.GetRawText()), HttpStatusCode.Conflict, code), read.Str("mayHoldDetail"));
            await app.Api.Ok(Put(app, category, Body("none")));
            Assert.Equal(("none", false, code), ((await Read(app, category)).Str("kind"), (await Read(app, category)).GetProperty("mayHold").GetBoolean(), (await Read(app, category)).Str("mayHoldCode")));
        }
    }

    // ---- A field the read sends and the write may omit means "as stored" ----

    public static TheoryData<string, string> ClampedShapes
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var shape in new[] { "monthly on the 31st", "yearly on 29 February from 2024", "monthly with no date left before 3000" })
                foreach (var today in new[] { Today, ShortMonthToday, "2027-04-10" }) data.Add(shape, today);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(ClampedShapes))]
    public async Task An_unedited_body_without_its_day_of_month_changes_nothing(string shape, string today)
    {
        using var app = new FixedDateApp(today);
        var category = await app.Category(BudgetKit.Name("No day"));
        await StoreBill(app, category, Shapes[shape]);
        var stored = await StoredAsync(app, category);
        var needed = await NeededAsync(app, category);

        var read = await Read(app, category);
        await app.Api.Ok(Send(app, category, Edited(read, n => n["byDate"]!.AsObject().Remove("dayOfMonth"))));

        Assert.Equal(stored, await StoredAsync(app, category));
        Assert.Equal(needed, await NeededAsync(app, category));
    }

    [Fact]
    public async Task Every_months_is_required_for_months()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("No months"));
        await StoreBill(app, category, Shapes["monthly on the 20th (today before this month's date)"]);
        var stored = await StoredAsync(app, category);
        var read = await Read(app, category);
        await UndoApp.Refused(await Send(app, category, Edited(read, n => n["byDate"]!.AsObject().Remove("everyMonths"))), HttpStatusCode.BadRequest, "need_invalid");
        Assert.Equal(stored, await StoredAsync(app, category));
    }

    [Fact]
    public async Task A_loans_next_repayment_never_comes_from_a_need_by_a_date_its_Need_row_hides()
    {
        using var app = new FixedDateApp(Today);
        var (loan, repayment) = await LoanAsync(app);
        Assert.Equal("2026-12-15", (await app.Api.Account(loan)).GetProperty("loan").Str("nextDue"));
        await app.WithDbAsync(async db =>
        {
            var bill = await db.Set<ScheduledItem>().SingleAsync(s => s.CategoryId == repayment);
            bill.DayOfMonth = 20;
            bill.StartDate = new DateOnly(2026, 12, 20);
            db.Add(new NeedRow { CategoryId = repayment, Kind = NeedKind.Monthly, AmountCents = 50_000 });
            await db.SaveChangesAsync();
        });

        Assert.Equal("monthly", (await Read(app, repayment)).Str("kind"));
        // Not the hidden need by a date's 20th: the category shows no need by a date, so the loan has no next repayment.
        Assert.Equal(JsonValueKind.Null, (await app.Api.Account(loan)).GetProperty("loan").GetProperty("nextDue").ValueKind);
        // The tree reads the Need row as the category's need too.
        var tree = (await app.Api.Get("/api/categories")).EnumerateArray().SelectMany(g => g.GetProperty("categories").EnumerateArray()).Single(c => c.Id() == repayment);
        Assert.Equal("monthly", tree.GetProperty("need").Str("kind"));
    }

    [Fact]
    public async Task Saving_a_loans_terms_leaves_a_need_by_a_date_its_Need_row_hides_alone()
    {
        using var app = new FixedDateApp(Today);
        var (loan, repayment) = await LoanAsync(app);
        await app.WithDbAsync(async db =>
        {
            db.Add(new NeedRow { CategoryId = repayment, Kind = NeedKind.Monthly, AmountCents = 50_000 });
            await db.SaveChangesAsync();
        });
        var before = await StoredAsync(app, repayment);

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", Unedited(60_000)));
        // The hidden need by a date is not the one the category shows: a date sent lands on the loan's terms instead.
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", Terms(60_000, "2026-12-20")));

        Assert.Equal(before, await StoredAsync(app, repayment));
        Assert.Equal("2026-12-20", (await app.Api.Account(loan)).GetProperty("loan").Str("nextDue"));
    }

    // ---- The base date: the schedule's own date of the occurrence nextDue is ----

    [Fact]
    public async Task A_need_moved_by_a_weekend_rule_reads_its_base_date_and_months_changed_from_it_rebuild_on_the_stored_day()
    {
        // 18 September 2027 is a Saturday, so the need on the 18th moved to the next weekday falls on Monday 20 September.
        using var app = new FixedDateApp("2027-09-01");
        var category = await app.Category(BudgetKit.Name("Moved"));
        await StoreBill(app, category, b => { Monthly(b, 18, 1, null, "2026-06-18"); b.WeekendRule = WeekendRule.NextWeekday; });
        var read = await Read(app, category);
        var byDate = read.GetProperty("byDate");
        Assert.Equal(("2027-09-20", "2027-09-18", 18), (byDate.Str("nextDue"), byDate.Str("baseDue"), byDate.GetProperty("dayOfMonth").GetInt32()));

        var body = Edited(read, n => { n["byDate"]!["repeat"] = "months"; n["byDate"]!["nextDue"] = n["byDate"]!["baseDue"]!.GetValue<string>(); n["byDate"]!["everyMonths"] = 2; });
        var preview = await app.Api.Ok(app.Api.Send(HttpMethod.Post, Path(category) + "/preview", body));
        await app.Api.Ok(Send(app, category, body));

        var bill = Assert.Single(await BillsAsync(app, category));
        Assert.Equal((18, 2, new DateOnly(2027, 9, 1), new DateOnly(2027, 9, 18), WeekendRule.None), (bill.DayOfMonth!.Value, bill.EveryN!.Value, bill.Anchor!.Value, bill.StartDate, bill.WeekendRule));
        Assert.Equal("2027-09-18", preview.GetProperty("nextDates")[0].GetString());
        Assert.Equal((2, 18, true), (preview.GetProperty("schedule").GetProperty("everyMonths").GetInt32(), preview.GetProperty("schedule").GetProperty("dayOfMonth").GetInt32(),
            preview.GetProperty("dropsWeekendRule").GetBoolean()));
    }

    [Fact]
    public async Task A_stored_31st_read_in_February_has_the_28th_as_its_base_and_months_changed_from_it_keep_the_31st()
    {
        using var app = new FixedDateApp(ShortMonthToday);
        var category = await app.Category(BudgetKit.Name("Month end"));
        await StoreBill(app, category, Shapes["monthly on the 31st"]);
        var read = await Read(app, category);
        Assert.Equal(("2027-02-28", "2027-02-28", 31), (read.GetProperty("byDate").Str("nextDue"), read.GetProperty("byDate").Str("baseDue"),
            read.GetProperty("byDate").GetProperty("dayOfMonth").GetInt32()));

        var body = Edited(read, n => { n["byDate"]!["nextDue"] = n["byDate"]!["baseDue"]!.GetValue<string>(); n["byDate"]!["everyMonths"] = 3; });
        var preview = await app.Api.Ok(app.Api.Send(HttpMethod.Post, Path(category) + "/preview", body));
        await app.Api.Ok(Send(app, category, body));

        var bill = Assert.Single(await BillsAsync(app, category));
        Assert.Equal((31, 3, new DateOnly(2027, 2, 1), new DateOnly(2027, 2, 28)), (bill.DayOfMonth!.Value, bill.EveryN!.Value, bill.Anchor!.Value, bill.StartDate));
        Assert.Equal(new[] { "2027-02-28", "2027-05-31", "2027-08-31", "2027-11-30" }, preview.GetProperty("nextDates").EnumerateArray().Select(d => d.GetString()));
        Assert.Equal((3, 31), (preview.GetProperty("schedule").GetProperty("everyMonths").GetInt32(), preview.GetProperty("schedule").GetProperty("dayOfMonth").GetInt32()));
    }

    [Fact]
    public async Task A_need_moved_by_days_after_reads_the_date_before_the_offset_as_its_base()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("After"));
        await StoreBill(app, category, Shapes["monthly with days after"]);
        var byDate = (await Read(app, category)).GetProperty("byDate");
        Assert.Equal(("2026-12-18", "2026-12-15"), (byDate.Str("nextDue"), byDate.Str("baseDue")));
    }

    // ---- Words a person reads ----

    [Fact]
    public async Task The_need_writes_refusals_name_no_field_and_say_it_in_plain_words()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Words"));
        var cases = new (object Body, string Words)[]
        {
            (new { amountCents = 100 }, "Choose what this category needs: nothing, an amount each week, fortnight or month, or an amount by a date."),
            (new { kind = "weekly" }, "Enter an amount."),
            (new { kind = "weekly", amountCents = -1 }, "The amount cannot be negative."),
            (new { kind = "weekly", amountCents = ImportPlanner.MaxCents + 1 }, "The amount is larger than the app can hold."),
            (new { kind = "byDate", amountCents = 100 }, "Choose the date it is next due and how often it repeats."),
            (new { kind = "byDate", amountCents = 100, byDate = new { nextDue = "2027-01-07" } }, "Choose how often it repeats."),
            (new { kind = "byDate", amountCents = 100, byDate = new { repeat = "months", everyMonths = 1 } }, "Choose the date it is next due."),
            (new { kind = "byDate", amountCents = 100, byDate = new { repeat = "months", nextDue = "3000-01-07", everyMonths = 1 } }, "The date must be between 1 January 1900 and 31 December 2999."),
            (new { kind = "byDate", amountCents = 100, byDate = new { repeat = "months", nextDue = "2027-01-07" } }, "Choose every how many months it repeats."),
            (ByDate("2027-01-07", everyMonths: 121), "Every how many months must be from 1 to 120."),
            (ByDate("2027-01-07", dayOfMonth: 32), "The day of the month must be from 1 to 31."),
            (ByDate("2027-01-20", dayOfMonth: 18), "The day must be the day of the date chosen (20), or leave it out."),
        };
        foreach (var (body, words) in cases)
        {
            var detail = await UndoApp.Refused(await Put(app, category, body), HttpStatusCode.BadRequest, "need_invalid");
            Assert.Equal(words, detail);
            Assert.DoesNotMatch("[a-z][A-Z]|byDate|amountCents|everyMonths|dayOfMonth|nextDue", detail);
        }
    }

    // ---- Several stored for one category ----

    [Fact]
    public async Task Two_needs_by_a_date_stored_for_one_category_read_as_the_kept_one_and_a_write_leaves_only_it()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Twice"));
        await app.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("""DROP INDEX "IX_ScheduledItems_CategoryId" """));
        // Kept: the active one first, then the lowest id in its text form, whatever order they were stored in.
        var inactive = await StoreBill(app, category, b => { Monthly(b, 3, 1, null, "2026-06-03"); b.IsActive = false; }, Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var later = await StoreBill(app, category, b => Monthly(b, 9, 1, null, "2026-06-09"), Guid.Parse("ffffffff-0000-0000-0000-000000000000"));
        var kept = await StoreBill(app, category, b => Monthly(b, 20, 1, null, "2026-06-20"), Guid.Parse("a0000000-0000-0000-0000-000000000000"));

        var read = await Read(app, category);
        Assert.Equal(kept, read.GetProperty("byDate").GetProperty("scheduledItemId").GetGuid());
        Assert.Equal(kept, (await app.Month("2026-12")).CategoryIn(category).GetProperty("bill").GetProperty("scheduledItemId").GetGuid());
        Assert.Equal(kept, OneNeed.Keep(await BillsAsync(app, category))!.Id);

        await app.Api.Ok(Send(app, category, read.GetRawText()));

        Assert.Equal(kept, Assert.Single(await BillsAsync(app, category)).Id);
        _ = (inactive, later);
    }

    [Fact]
    public async Task The_migrations_dedupe_keeps_the_same_one_as_the_rule()
    {
        using var app = new FixedDateApp(Today);
        var first = await app.Category(BudgetKit.Name("First"));
        var second = await app.Category(BudgetKit.Name("Second"));
        var single = await app.Category(BudgetKit.Name("Single"));
        await app.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("""DROP INDEX "IX_ScheduledItems_CategoryId" """));
        await StoreBill(app, first, b => { Monthly(b, 3, 1, null, "2026-06-03"); b.IsActive = false; }, Guid.Parse("00000000-0000-0000-0000-000000000002"));
        await StoreBill(app, first, b => Monthly(b, 9, 1, null, "2026-06-09"), Guid.Parse("ffffffff-0000-0000-0000-000000000002"));
        await StoreBill(app, first, b => Monthly(b, 20, 1, null, "2026-06-20"), Guid.Parse("b0000000-0000-0000-0000-000000000002"));
        await StoreBill(app, second, b => { Monthly(b, 3, 1, null, "2026-06-03"); b.IsActive = false; }, Guid.Parse("c0000000-0000-0000-0000-000000000002"));
        await StoreBill(app, second, b => { Monthly(b, 9, 1, null, "2026-06-09"); b.IsActive = false; }, Guid.Parse("10000000-0000-0000-0000-000000000002"));
        await StoreBill(app, single, b => Monthly(b, 9, 1, null, "2026-06-09"));
        // A Need row and a need by a date on one category: the Need row wins.
        var pair = await app.Category(BudgetKit.Name("Pair"));
        await app.SetNeed(pair, "weekly", 2_500);
        await StoreBill(app, pair, b => Monthly(b, 9, 1, null, "2026-06-09"));
        var expected = new Dictionary<Guid, Guid>();
        foreach (var c in new[] { first, second, single }) expected[c] = OneNeed.Keep(await BillsAsync(app, c))!.Id;

        await app.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(Budgeting.Api.Data.Migrations.NeedOneWriter.DedupeSql));

        foreach (var c in new[] { first, second, single }) Assert.Equal(expected[c], Assert.Single(await BillsAsync(app, c)).Id);
        Assert.Empty(await BillsAsync(app, pair));
        Assert.Single(await NeedRowsAsync(app, pair));
        Assert.Equal(Guid.Parse("b0000000-0000-0000-0000-000000000002"), expected[first]);
        Assert.Equal(Guid.Parse("10000000-0000-0000-0000-000000000002"), expected[second]);
    }

    [Fact]
    public async Task A_second_need_by_a_date_for_one_category_cannot_be_stored()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Unique"));
        await StoreBill(app, category, Shapes["every 2 weeks"]);
        await Assert.ThrowsAsync<DbUpdateException>(() => StoreBill(app, category, Shapes["weekly"]));

        // A pay has no category, so any number of pays are stored.
        await app.CreateScheduled(new { kind = "pay", name = "Pay, Alex", amountCents = 100, startDate = "2026-12-01", schedule = new { pattern = "monthlyOnDay", dayOfMonth = 1 } });
        await app.CreateScheduled(new { kind = "pay", name = "Pay, Sam", amountCents = 100, startDate = "2026-12-01", schedule = new { pattern = "monthlyOnDay", dayOfMonth = 1 } });
    }

    /// <summary>Adds a second need by a date for the category to the write's own save, as a racing insert would land.</summary>
    private sealed class DuplicateAtSave(Func<Guid> categoryId, Func<Guid> budgetId) : SaveChangesInterceptor
    {
        public bool On { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (On && eventData.Context is { } db && db.ChangeTracker.Entries<ScheduledItem>().Any(e => e.State == EntityState.Added))
            {
                On = false;
                var twin = new ScheduledItem { Kind = ScheduledKind.Bill, Name = "Twin", CategoryId = categoryId(), BudgetId = budgetId(), StartDate = new DateOnly(2026, 12, 1) };
                Monthly(twin, 1, 1, null, "2026-12-01");
                db.Add(twin);
            }
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task A_second_need_by_a_date_landing_at_the_writes_save_answers_409_not_500()
    {
        Guid category = default, budget = default;
        var duplicate = new DuplicateAtSave(() => category, () => budget);
        using var app = new FixedDateApp(Today, duplicate);
        category = await app.Category(BudgetKit.Name("Raced"));
        await app.WithDbAsync(async db => budget = (await db.Set<Category>().SingleAsync(c => c.Id == category)).BudgetId);

        duplicate.On = true;
        Assert.Equal(OneNeed.ClashWords, await UndoApp.Refused(await Put(app, category, ByDate("2027-01-07")), HttpStatusCode.Conflict, null));

        Assert.Empty(await BillsAsync(app, category));
    }

    // ---- The old scheduled-items door ----

    [Fact]
    public async Task A_need_by_a_date_moved_to_another_category_obeys_one_need_there()
    {
        using var app = new FixedDateApp(Today);
        var from = await app.Category(BudgetKit.Name("From"));
        var to = await app.Category(BudgetKit.Name("To"));
        await app.SetNeed(to, "weekly", 2_500);
        var bill = await app.MonthlyBill("Water", from, 5_000, 7, "2026-12-07");

        await TestApi.Problem(await app.Api.Patch($"/api/scheduled-items/{bill}", new { categoryId = to }), HttpStatusCode.Conflict);
        Assert.Equal(from, Assert.Single(await BillsAsync(app, from)).CategoryId);

        var free = await app.Category(BudgetKit.Name("Free"));
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { categoryId = free }));
        Assert.Empty(await BillsAsync(app, from));
        Assert.Equal("byDate", (await Read(app, free)).Str("kind"));
        Assert.Equal("none", (await Read(app, from)).Str("kind"));
    }

    // ---- Preview ----

    public static TheoryData<string> PreviewCases => new() { "echo", "new date", "clamp", "leap", "keep", "rule dropped", "weekly", "none", "new" };

    [Theory]
    [MemberData(nameof(PreviewCases))]
    public async Task The_preview_is_what_the_write_then_stores_and_it_saves_nothing(string name)
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Preview"));
        if (name != "new") await StoreBill(app, category, name == "rule dropped" ? Shapes["monthly with a weekend rule and days before"] : name == "keep" ? Shapes["every 2 weeks"] : Shapes["monthly on the 5th from 5 June (today after this month's date)"]);
        var read = await Read(app, category);
        var body = name switch
        {
            "echo" or "keep" => read.GetRawText(),
            "new date" => Edited(read, n => { n["byDate"]!["nextDue"] = "2027-01-07"; n["byDate"]!["dayOfMonth"] = 7; }),
            "clamp" => Edited(read, n => { n["byDate"]!["nextDue"] = "2027-04-30"; n["byDate"]!["dayOfMonth"] = 31; }),
            "leap" => Edited(read, n => { n["byDate"]!["nextDue"] = "2028-02-29"; n["byDate"]!["dayOfMonth"] = 29; n["byDate"]!["everyMonths"] = 12; }),
            "rule dropped" => Edited(read, n => { n["byDate"]!["repeat"] = "months"; n["byDate"]!["nextDue"] = "2027-01-15"; }),
            "weekly" => JsonSerializer.Serialize(new { kind = "weekly", amountCents = 100 }),
            "none" => JsonSerializer.Serialize(new { kind = "none" }),
            _ => JsonSerializer.Serialize(ByDate("2027-01-07")),
        };
        var stored = await StoredAsync(app, category);

        var preview = await app.Api.Ok(app.Api.Send(HttpMethod.Post, Path(category) + "/preview", body));
        Assert.Equal(stored, await StoredAsync(app, category));

        await app.Api.Ok(Send(app, category, body));
        var bill = (await BillsAsync(app, category)).SingleOrDefault();
        var dates = preview.GetProperty("nextDates").EnumerateArray().Select(d => DateOnly.Parse(d.GetString()!, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        if (bill is null)
        {
            Assert.Empty(dates);
            Assert.Equal(JsonValueKind.Null, preview.GetProperty("schedule").ValueKind);
            return;
        }
        var start = bill.StartDate > DateOnly.Parse(Today, System.Globalization.CultureInfo.InvariantCulture) ? bill.StartDate : DateOnly.Parse(Today, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(ScheduleMapping.TryToEngine(bill)!.Occurrences(start, new DateOnly(2999, 12, 31)).Take(4).ToList(), dates);
        Assert.Equal(4, dates.Count);
        var after = await Read(app, category);
        if (after.GetProperty("byDate").Str("repeat") == "months")
            Assert.Equal((bill.EveryN!.Value, bill.DayOfMonth!.Value),
                (preview.GetProperty("schedule").GetProperty("everyMonths").GetInt32(), preview.GetProperty("schedule").GetProperty("dayOfMonth").GetInt32()));
        else Assert.Equal(JsonValueKind.Null, preview.GetProperty("schedule").ValueKind);

        var rebuilt = name is "new date" or "clamp" or "leap" or "rule dropped" or "new";
        Assert.Equal(rebuilt, preview.GetProperty("rebuilds").GetBoolean());
        Assert.Equal(name == "rule dropped", preview.GetProperty("dropsWeekendRule").GetBoolean());
        Assert.Equal(name == "rule dropped", preview.GetProperty("dropsDaysAfter").GetBoolean());
        if (name == "clamp") Assert.Equal(new DateOnly[] { new(2027, 4, 30), new(2027, 5, 31), new(2027, 6, 30), new(2027, 7, 31) }, dates);
        if (name == "leap") Assert.Equal(new DateOnly[] { new(2028, 2, 29), new(2029, 2, 28), new(2030, 2, 28), new(2031, 2, 28) }, dates);
    }

    // ---- What the preview says back (the window composes nothing) ----

    private static string Says(JsonElement preview) => preview.GetProperty("repeats").ValueKind == JsonValueKind.Null ? "none" : string.Join(" | ",
        new[] { "everyMonths", "dayOfMonth", "words", "weekendRule", "daysAfter" }.Select(f => $"{f} {preview.GetProperty("repeats").GetProperty(f).GetRawText()}"));

    [Theory]
    [MemberData(nameof(ShapeNames))]
    public async Task The_preview_of_an_unedited_read_says_back_the_amount_sent_and_the_repeat_the_read_shows(string shape, string today)
    {
        using var app = new FixedDateApp(today);
        var category = await app.Category(BudgetKit.Name("Says"));
        await StoreBill(app, category, Shapes[shape]);
        var read = await Read(app, category);
        var preview = await app.Api.Ok(app.Api.Send(HttpMethod.Post, Path(category) + "/preview", Edited(read, n => n["amountCents"] = 4_321)));

        Assert.Equal(4_321, preview.GetProperty("amountCents").GetInt64());
        var b = read.GetProperty("byDate");
        var stored = b.GetProperty("stored");
        Assert.Equal(
            $"everyMonths {b.GetProperty("everyMonths").GetRawText()} | dayOfMonth {b.GetProperty("dayOfMonth").GetRawText()} | words {stored.GetProperty("words").GetRawText()}"
            + $" | weekendRule {stored.GetProperty("weekendRule").GetRawText()} | daysAfter {stored.GetProperty("daysAfter").GetRawText()}",
            Says(preview));
    }

    [Fact]
    public async Task The_preview_of_a_changed_repeat_says_back_its_new_months_and_day_with_no_weekend_rule_or_days_after()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Says"));
        await StoreBill(app, category, Shapes["monthly with a weekend rule and days before"]);
        var read = await Read(app, category);
        var body = Edited(read, n =>
        {
            n["amountCents"] = 9_900;
            n["byDate"]!["repeat"] = "months";
            n["byDate"]!["nextDue"] = "2027-01-15";
            n["byDate"]!["everyMonths"] = 3;
        });
        var preview = await app.Api.Ok(app.Api.Send(HttpMethod.Post, Path(category) + "/preview", body));

        Assert.Equal(9_900, preview.GetProperty("amountCents").GetInt64());
        Assert.Equal("everyMonths 3 | dayOfMonth 15 | words null | weekendRule null | daysAfter 0", Says(preview));
    }

    [Fact]
    public async Task The_preview_of_an_amount_or_nothing_says_back_its_amount_and_no_repeat()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Says"));
        var weekly = await app.Api.Ok(app.Api.Post(Path(category) + "/preview", new { kind = "weekly", amountCents = 2_500 }));
        Assert.Equal((2_500, "none"), (weekly.GetProperty("amountCents").GetInt64(), Says(weekly)));
        var none = await app.Api.Ok(app.Api.Post(Path(category) + "/preview", new { kind = "none" }));
        Assert.Equal((0, "none"), (none.GetProperty("amountCents").GetInt64(), Says(none)));
    }

    [Fact]
    public async Task The_preview_refuses_what_the_write_refuses()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Preview"));
        await UndoApp.Refused(await app.Api.Post(Path(category) + "/preview", ByDate("2027-01-07", dayOfMonth: 9)), HttpStatusCode.BadRequest, "need_invalid");
        await UndoApp.Refused(await app.Api.Post(Path(category) + "/preview", new { kind = "byDate", amountCents = 1, byDate = new { repeat = "keep" } }),
            HttpStatusCode.Conflict, "need_by_date_stale");
    }
}
