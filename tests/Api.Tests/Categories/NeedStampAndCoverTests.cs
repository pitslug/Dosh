using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Undo;
using Budgeting.Engine.Needs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NeedRow = Budgeting.Api.Categories.Need;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// The need read's stamp of what is stored (a stale window's edited Save is refused), the preview's word on whether a
/// need covers a loan's yearly repayments, and needs stored with a kind, mode or pattern the app does not know
/// (docs/SPEC.md 4.9, "A category's need"). Today is Thursday 10 December 2026. All names and figures are invented.
/// </summary>
public class NeedStampAndCoverTests
{
    private const string Today = "2026-12-10";

    private static string Path(Guid categoryId) => $"/api/categories/{categoryId}/need";

    private static Task<JsonElement> Read(FixedDateApp app, Guid categoryId) => app.Api.Get(Path(categoryId));

    private static string Edited(JsonElement read, Action<JsonObject> edit)
    {
        var node = JsonNode.Parse(read.GetRawText())!.AsObject();
        edit(node);
        return node.ToJsonString();
    }

    private static Task<HttpResponseMessage> Send(FixedDateApp app, Guid categoryId, string json) => app.Api.Send(HttpMethod.Put, Path(categoryId), json);

    private static object Monthly(long amountCents) => new { kind = "monthly", amountCents, mode = "topUp" };

    // ---- The stamp ----

    [Fact]
    public async Task The_read_carries_a_stamp_that_changes_with_what_is_stored_and_names_no_id()
    {
        using var app = new FixedDateApp(Today);
        var first = await app.Category(BudgetKit.Name("Stamp first"));
        var second = await app.Category(BudgetKit.Name("Stamp second"));
        await CategoryNeedTests.StoreBill(app, first, b => { b.Pattern = SchedulePatternKind.MonthlyOnDay; b.DayOfMonth = 5; b.EveryN = 1; b.StartDate = new DateOnly(2026, 6, 5); });
        await CategoryNeedTests.StoreBill(app, second, b => { b.Pattern = SchedulePatternKind.MonthlyOnDay; b.DayOfMonth = 5; b.EveryN = 1; b.StartDate = new DateOnly(2026, 6, 5); });

        var a = (await Read(app, first)).Str("revision");
        var b = (await Read(app, second)).Str("revision");

        Assert.False(string.IsNullOrEmpty(a));
        // Two needs stored alike have the same stamp: no id of the row, the category or the budget enters it.
        Assert.Equal(a, b);
        Assert.Equal(a, (await Read(app, first)).Str("revision"));
        await app.WithDbAsync(async db =>
        {
            (await db.Set<ScheduledItem>().SingleAsync(s => s.CategoryId == first)).OffsetDays = 2;
            await db.SaveChangesAsync();
        });
        Assert.NotEqual(a, (await Read(app, first)).Str("revision"));
    }

    [Fact]
    public async Task An_edited_save_from_a_window_read_before_another_change_is_refused_and_changes_nothing()
    {
        using var app = new FixedDateApp(Today);
        var name = BudgetKit.Name("Stale edit");
        var category = await app.Category(name);
        await app.Api.Ok(app.Api.Put(Path(category), new { kind = "byDate", amountCents = 5_000, mode = "topUp", byDate = new { repeat = "months", nextDue = "2027-01-05", everyMonths = 1, isActive = true } }));
        var stale = await Read(app, category);
        // Another tab moves the date.
        var other = await Read(app, category);
        await app.Api.Ok(Send(app, category, Edited(other, n => { n["byDate"]!["nextDue"] = "2027-01-09"; n["byDate"]!.AsObject().Remove("dayOfMonth"); })));
        var stored = await CategoryNeedTests.StoredAsync(app, category);

        var response = await Send(app, category, Edited(stale, n => n["amountCents"] = 6_000));

        var detail = await UndoApp.Refused(response, HttpStatusCode.Conflict, OneNeed.ChangedCode);
        Assert.Equal($"{name}'s need was changed after this window read it. Read the need again before saving.", detail);
        Assert.Equal(stored, await CategoryNeedTests.StoredAsync(app, category));
    }

    [Fact]
    public async Task A_save_whose_stamp_is_current_is_written()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Current stamp"));
        await app.Api.Ok(app.Api.Put(Path(category), Monthly(2_000)));
        var read = await Read(app, category);

        var answer = await app.Api.Ok(Send(app, category, Edited(read, n => n["amountCents"] = 3_000)));

        Assert.Equal(3_000, answer.GetProperty("amountCents").GetInt64());
        Assert.NotEqual(read.Str("revision"), answer.Str("revision"));
    }

    [Fact]
    public async Task An_unedited_save_from_a_stale_window_is_refused_too_so_it_cannot_put_the_old_need_back()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Stale keep"));
        await app.Api.Ok(app.Api.Put(Path(category), Monthly(2_000)));
        var stale = await Read(app, category);
        await app.Api.Ok(app.Api.Put(Path(category), Monthly(2_500)));

        await UndoApp.Refused(await Send(app, category, stale.GetRawText()), HttpStatusCode.Conflict, OneNeed.ChangedCode);

        Assert.Equal(2_500, (await Read(app, category)).GetProperty("amountCents").GetInt64());
    }

    [Fact]
    public async Task The_preview_of_a_stale_body_is_refused_as_the_write_is()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Stale preview"));
        await app.Api.Ok(app.Api.Put(Path(category), Monthly(2_000)));
        var stale = await Read(app, category);
        await app.Api.Ok(app.Api.Put(Path(category), Monthly(2_500)));

        await UndoApp.Refused(await app.Api.Send(HttpMethod.Post, Path(category) + "/preview", stale.GetRawText()), HttpStatusCode.Conflict, OneNeed.ChangedCode);
    }

    [Fact]
    public async Task A_body_without_a_stamp_is_judged_as_before()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("No stamp"));
        await app.Api.Ok(app.Api.Put(Path(category), Monthly(2_000)));

        await app.Api.Ok(app.Api.Put(Path(category), Monthly(2_500)));

        Assert.Equal(2_500, (await Read(app, category)).GetProperty("amountCents").GetInt64());
    }

    // ---- Whether a need covers a loan's repayments ----

    private static async Task<Guid> LoanCategory(FixedDateApp app, long repaymentCents, string frequency)
    {
        var loan = await app.Api.CreateAccount(BudgetKit.Name("Cover loan"), group: "loan", openingCents: -1_000_000, asAt: "2026-11-01",
            loan: new { rateBasisPoints = 500, repaymentCents, frequency, nextDue = "2026-12-15" });
        return (await app.Api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
    }

    private static async Task<JsonElement> Preview(FixedDateApp app, Guid category, object body) =>
        await app.Api.Ok(app.Api.Post(Path(category) + "/preview", body));

    private static object ByDate(long amountCents, int everyMonths, bool isActive = true) =>
        new { kind = "byDate", amountCents, mode = "topUp", byDate = new { repeat = "months", nextDue = "2026-12-15", everyMonths, isActive } };

    public static TheoryData<long, string, string, bool> Cover => new()
    {
        // A monthly repayment of 3,200.00 is 38,400.00 a year.
        { 320_000, "monthly", "byDate 320000 every 1", true },
        { 320_000, "monthly", "byDate 319999 every 1", false },
        { 320_000, "monthly", "byDate 960000 every 3", true },
        { 320_000, "monthly", "byDate 959999 every 3", false },
        { 320_000, "monthly", "byDate 3840000 every 12", true },
        { 320_000, "monthly", "weekly 73847", true },
        { 320_000, "monthly", "weekly 73846", false },
        { 320_000, "monthly", "byDate 320000 every 1 inactive", false },
        { 320_000, "monthly", "none", false },
        // A fortnightly repayment of 1,000.00 is 26,000.00 a year.
        { 100_000, "fortnightly", "byDate 216667 every 1", true },
        { 100_000, "fortnightly", "byDate 216666 every 1", false },
        { 100_000, "fortnightly", "fortnightly 100000", true },
        { 100_000, "fortnightly", "monthly 216666", false },
    };

    private static object BodyFor(string choice)
    {
        var p = choice.Split(' ');
        return p[0] switch
        {
            "none" => new { kind = "none" },
            "byDate" => ByDate(long.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture), int.Parse(p[3], System.Globalization.CultureInfo.InvariantCulture), p.Length < 5),
            _ => new { kind = p[0], amountCents = long.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture), mode = "topUp" },
        };
    }

    [Theory]
    [MemberData(nameof(Cover))]
    public async Task The_preview_says_whether_the_needs_yearly_total_covers_the_loans_yearly_repayments(long repaymentCents, string frequency, string choice, bool covers)
    {
        using var app = new FixedDateApp(Today);
        var category = await LoanCategory(app, repaymentCents, frequency);

        var preview = await Preview(app, category, BodyFor(choice));

        Assert.Equal(covers, preview.GetProperty("coversLoan").GetBoolean());
    }

    [Fact]
    public async Task A_kept_schedule_of_weeks_is_counted_by_its_own_weeks()
    {
        using var app = new FixedDateApp(Today);
        var category = await LoanCategory(app, 100_000, "fortnightly");
        // Every 2 weeks at 1,000.00 is the loan's own; every 4 weeks at 1,999.99 is not.
        await app.WithDbAsync(async db =>
        {
            var bill = await db.Set<ScheduledItem>().SingleAsync(s => s.CategoryId == category);
            bill.EveryN = 4;
            bill.AmountCents = 199_999;
            await db.SaveChangesAsync();
        });
        var read = await Read(app, category);

        var preview = await app.Api.Ok(app.Api.Send(HttpMethod.Post, Path(category) + "/preview", read.GetRawText()));

        Assert.False(preview.GetProperty("coversLoan").GetBoolean());
    }

    [Fact]
    public async Task A_category_that_is_not_a_loans_repayment_has_no_word_on_cover()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Not a loan"));

        var preview = await Preview(app, category, ByDate(5_000, 1));

        Assert.Equal(JsonValueKind.Null, preview.GetProperty("coversLoan").ValueKind);
    }

    // ---- Stored with a word the app does not know ----

    private static async Task StoreNeedRow(FixedDateApp app, Guid category, string kind, string mode)
    {
        await app.SetNeed(category, "weekly", 2_500);
        await app.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
            "UPDATE \"Needs\" SET \"Kind\" = {0}, \"Mode\" = {1} WHERE \"CategoryId\" = {2}", kind, mode, category));
    }

    [Theory]
    [InlineData("7", "TopUp")]
    // A word a later version may write: read as an unknown kind, never as another kind's figure.
    [InlineData("Yearly", "TopUp")]
    [InlineData("Weekly", "Halfway")]
    // A list of words is a flags OR, never a value stored here.
    [InlineData("Weekly, Monthly", "TopUp")]
    [InlineData("Bill", "TopUp")]
    [InlineData("Weekly", "9")]
    public async Task A_need_row_with_an_unknown_kind_or_mode_leaves_the_budget_readable_and_reads_as_unreadable(string kind, string mode)
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Odd need"));
        var neighbour = await app.Category(BudgetKit.Name("Odd neighbour"));
        await app.SetNeed(neighbour, "monthly", 4_000);
        await StoreNeedRow(app, category, kind, mode);

        var month = await app.Month("2026-12");

        Assert.Equal(JsonValueKind.Null, month.CategoryIn(category).GetProperty("need").ValueKind);
        Assert.Equal(0, month.Figures(category).Cents("monthNeededCents"));
        Assert.Equal(4_000, month.Figures(neighbour).Cents("monthNeededCents"));
        var read = await Read(app, category);
        Assert.True(read.GetProperty("unreadable").GetBoolean());
        Assert.Equal("none", read.Str("kind"));
        // Setting it again stores a need that reads.
        await app.Api.Ok(app.Api.Put(Path(category), Monthly(1_000)));
        Assert.False((await Read(app, category)).GetProperty("unreadable").GetBoolean());
        Assert.Equal(1_000, (await app.Month("2026-12")).Figures(category).Cents("monthNeededCents"));
    }

    [Theory]
    [InlineData("Pattern", "9")]
    [InlineData("Pattern", "Fortnightly")]
    [InlineData("Kind", "Yearly")]
    [InlineData("WeekendRule", "Nearest")]
    [InlineData("Mode", "4")]
    [InlineData("Kind", "5")]
    [InlineData("WeekendRule", "8")]
    public async Task A_scheduled_item_with_an_unknown_word_leaves_the_budget_and_the_list_readable(string column, string value)
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Odd bill"));
        var good = await app.Category(BudgetKit.Name("Good bill"));
        var odd = await CategoryNeedTests.StoreBill(app, category, b => { b.Pattern = SchedulePatternKind.MonthlyOnDay; b.DayOfMonth = 20; b.EveryN = 1; b.StartDate = new DateOnly(2026, 6, 20); });
        await CategoryNeedTests.StoreBill(app, good, b => { b.Pattern = SchedulePatternKind.MonthlyOnDay; b.DayOfMonth = 20; b.EveryN = 1; b.StartDate = new DateOnly(2026, 6, 20); });
        var sql = column switch
        {
            "Pattern" => "UPDATE \"ScheduledItems\" SET \"Pattern\" = {0} WHERE \"Id\" = {1}",
            "Mode" => "UPDATE \"ScheduledItems\" SET \"Mode\" = {0} WHERE \"Id\" = {1}",
            "Kind" => "UPDATE \"ScheduledItems\" SET \"Kind\" = {0} WHERE \"Id\" = {1}",
            _ => "UPDATE \"ScheduledItems\" SET \"WeekendRule\" = {0} WHERE \"Id\" = {1}",
        };
        await app.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(sql, value, odd));

        var month = await app.Month("2026-12");
        var list = await app.Api.Get("/api/scheduled-items");

        Assert.Equal(12_000, month.Figures(good).Cents("monthNeededCents"));
        Assert.Equal(0, month.Figures(category).Cents("monthNeededCents"));
        Assert.DoesNotContain(list.EnumerateArray(), i => i.Id() == odd);
        Assert.True((await Read(app, category)).GetProperty("unreadable").GetBoolean());
    }

    [Fact]
    public async Task A_stored_word_in_another_case_reads_as_that_word_as_the_framework_reads_it()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Lower case"));
        await StoreNeedRow(app, category, "weekly", "setAside");

        var read = await Read(app, category);

        Assert.False(read.GetProperty("unreadable").GetBoolean());
        Assert.Equal("weekly", read.Str("kind"));
        Assert.Equal("setAside", read.Str("mode"));
        var month = await app.Month("2026-12");
        Assert.Equal(2_500 * month.GetProperty("weeksInMonth").GetInt32(), month.Figures(category).Cents("monthNeededCents"));
    }

    [Fact]
    public async Task Setting_again_a_need_whose_nth_week_is_unknown_replaces_it_even_with_the_date_the_old_schedule_would_echo()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Odd nth"));
        var odd = await CategoryNeedTests.StoreBill(app, category, b => { b.Pattern = SchedulePatternKind.MonthlyOnDay; b.DayOfMonth = 5; b.EveryN = 1; b.StartDate = new DateOnly(2026, 6, 5); });
        await app.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE \"ScheduledItems\" SET \"Nth\" = {0} WHERE \"Id\" = {1}", "Fifth", odd));
        Assert.True((await Read(app, category)).GetProperty("unreadable").GetBoolean());

        // The months, day and date the stored schedule would echo: still a rebuild, since what is stored cannot be read.
        var answer = await app.Api.Ok(app.Api.Put(Path(category), new
        {
            kind = "byDate", amountCents = 5_000, mode = "topUp",
            byDate = new { scheduledItemId = odd, repeat = "months", nextDue = "2027-01-05", everyMonths = 1, dayOfMonth = 5, isActive = true },
        }));

        Assert.False(answer.GetProperty("unreadable").GetBoolean());
        Assert.Equal("2027-01-05", answer.GetProperty("byDate").Str("nextDue"));
        var bill = Assert.Single(await CategoryNeedTests.BillsAsync(app, category));
        Assert.Null(bill.Nth);
        Assert.Equal(new DateOnly(2027, 1, 5), bill.StartDate);
    }

    [Fact]
    public async Task Setting_again_an_unreadable_need_with_its_own_start_date_still_rebuilds_it()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Odd nth start"));
        var odd = await CategoryNeedTests.StoreBill(app, category, b => { b.Pattern = SchedulePatternKind.MonthlyOnDay; b.DayOfMonth = 5; b.EveryN = 1; b.StartDate = new DateOnly(2027, 2, 5); });
        await app.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE \"ScheduledItems\" SET \"Nth\" = {0} WHERE \"Id\" = {1}", "Fifth", odd));

        // The stored start date itself: the one case the echo rule judges without reading the schedule, so only the
        // readability guard in IsEcho makes this a rebuild.
        var answer = await app.Api.Ok(app.Api.Put(Path(category), new
        {
            kind = "byDate", amountCents = 5_000, mode = "topUp",
            byDate = new { scheduledItemId = odd, repeat = "months", nextDue = "2027-02-05", everyMonths = 1, dayOfMonth = 5, isActive = true },
        }));

        Assert.False(answer.GetProperty("unreadable").GetBoolean());
        Assert.Null(Assert.Single(await CategoryNeedTests.BillsAsync(app, category)).Nth);
    }

    [Fact]
    public async Task The_preview_says_no_weekend_rule_is_dropped_when_the_stored_rule_is_a_word_the_app_does_not_know()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Odd rule"));
        var odd = await CategoryNeedTests.StoreBill(app, category, b => { b.Pattern = SchedulePatternKind.MonthlyOnDay; b.DayOfMonth = 5; b.EveryN = 1; b.StartDate = new DateOnly(2026, 6, 5); });
        await app.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE \"ScheduledItems\" SET \"WeekendRule\" = {0} WHERE \"Id\" = {1}", "Nearest", odd));

        var preview = await app.Api.Ok(app.Api.Post(Path(category) + "/preview", new
        {
            kind = "byDate", amountCents = 5_000, mode = "topUp",
            byDate = new { scheduledItemId = odd, repeat = "months", nextDue = "2027-01-07", everyMonths = 1, isActive = true },
        }));

        Assert.True(preview.GetProperty("rebuilds").GetBoolean());
        Assert.False(preview.GetProperty("dropsWeekendRule").GetBoolean());
    }

    // ---- Every reader of a stored schedule leaves an unreadable one alone ----

    private static async Task<(Guid Loan, Guid Category)> LoanWithOddRepayment(FixedDateApp app)
    {
        var loan = await app.Api.CreateAccount(BudgetKit.Name("Odd loan"), group: "loan", openingCents: 0, asAt: "2026-11-01",
            loan: new { rateBasisPoints = 500, repaymentCents = 320_000, frequency = "monthly", nextDue = "2026-12-15" });
        var category = (await app.Api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        await app.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE \"ScheduledItems\" SET \"Pattern\" = {0} WHERE \"CategoryId\" = {1}", "Fortnightly", category));
        return (loan, category);
    }

    private static async Task<string> RawPatternAsync(FixedDateApp app, Guid category)
    {
        var raw = "";
        await app.WithDbAsync(async db => raw = await db.Database.SqlQueryRaw<string>("SELECT \"Pattern\" AS \"Value\" FROM \"ScheduledItems\" WHERE \"CategoryId\" = {0}", category).SingleAsync());
        return raw;
    }

    [Fact]
    public async Task The_accounts_list_reads_a_loan_whose_repayment_cannot_be_read_with_no_next_repayment()
    {
        using var app = new FixedDateApp(Today);
        var (loan, _) = await LoanWithOddRepayment(app);

        var accounts = await app.Api.Get("/api/accounts");

        // The repayment need is the only holder of the schedule (SPEC 4.2); one that cannot be read gives no date.
        Assert.Equal(System.Text.Json.JsonValueKind.Null, accounts.EnumerateArray().Single(a => a.Id() == loan).GetProperty("loan").GetProperty("nextDue").ValueKind);
    }

    [Fact]
    public async Task Saving_a_loans_terms_and_closing_and_reopening_it_leave_an_unreadable_repayment_alone()
    {
        using var app = new FixedDateApp(Today);
        var (loan, category) = await LoanWithOddRepayment(app);

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = new { rateBasisPoints = 500, repaymentCents = 330_000, frequency = "fortnightly" } }));
        Assert.Equal("Fortnightly", await RawPatternAsync(app, category));
        // A repayment that cannot be read is not shown, so a date sent lands on the loan's terms and reads back.
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = new { rateBasisPoints = 500, repaymentCents = 330_000, frequency = "fortnightly", nextDue = "2026-12-20" } }));
        Assert.Equal("Fortnightly", await RawPatternAsync(app, category));
        Assert.Equal("2026-12-20", (await app.Api.Account(loan)).GetProperty("loan").Str("nextDue"));

        // Opened at nothing owed, so it may close.
        await app.Api.Ok(app.Api.Post($"/api/accounts/{loan}/close", null));
        await app.Api.Ok(app.Api.Post($"/api/accounts/{loan}/reopen", null));

        Assert.Equal("Fortnightly", await RawPatternAsync(app, category));
        Assert.True((await Read(app, category)).GetProperty("unreadable").GetBoolean());
    }

    // ---- One reading of which need by a date a category shows: an unreadable Need row is as if absent ----

    private static async Task<(Guid Loan, Guid Category)> LoanWithUnreadableNeedRow(FixedDateApp app)
    {
        var loan = await app.Api.CreateAccount(BudgetKit.Name("Twin loan"), group: "loan", openingCents: -1_000_000, asAt: "2026-11-01",
            loan: new { rateBasisPoints = 500, repaymentCents = 320_000, frequency = "monthly", nextDue = "2026-12-15" });
        var category = (await app.Api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        // Stored before one need per category and before choices had to be words: a Needs row of kind 7 beside the repayment.
        await app.WithDbAsync(async db =>
        {
            db.Add(new NeedRow { CategoryId = category, Kind = NeedKind.Weekly, AmountCents = 9_900, Mode = NeedMode.TopUp });
            await db.SaveChangesAsync();
        });
        await app.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE \"Needs\" SET \"Kind\" = {0} WHERE \"CategoryId\" = {1}", "7", category));
        return (loan, category);
    }

    [Fact]
    public async Task A_need_by_a_date_beside_an_unreadable_need_row_is_shown_alike_by_the_budget_the_need_read_and_the_loan()
    {
        using var app = new FixedDateApp(Today);
        var (loan, category) = await LoanWithUnreadableNeedRow(app);

        var month = await app.Month("2026-12");
        var read = await Read(app, category);
        var account = await app.Api.Account(loan);

        Assert.Equal("bill", month.CategoryIn(category).GetProperty("need").Str("kind"));
        Assert.Equal(320_000, month.Figures(category).Cents("monthNeededCents"));
        Assert.False(read.GetProperty("unreadable").GetBoolean());
        Assert.Equal("byDate", read.Str("kind"));
        Assert.Equal(320_000, read.Cents("amountCents"));
        Assert.Equal("2026-12-15", read.GetProperty("byDate").Str("nextDue"));
        Assert.Equal("2026-12-15", account.GetProperty("loan").Str("nextDue"));
    }

    [Fact]
    public async Task A_loans_terms_move_a_need_by_a_date_shown_beside_an_unreadable_need_row()
    {
        using var app = new FixedDateApp(Today);
        var (loan, category) = await LoanWithUnreadableNeedRow(app);

        // The need by a date holds the loan's date (one holder, SPEC 4.8), so a new date moves it, not the terms.
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = new { rateBasisPoints = 500, repaymentCents = 320_000, frequency = "monthly", nextDue = "2026-12-20" } }));

        Assert.Equal("2026-12-20", (await Read(app, category)).GetProperty("byDate").Str("nextDue"));
        Assert.Equal("2026-12-20", (await app.Api.Account(loan)).GetProperty("loan").Str("nextDue"));
        LoanTerms? terms = null;
        await app.WithDbAsync(async db => terms = await db.Set<LoanTerms>().AsNoTracking().SingleAsync(t => t.AccountId == loan));
        Assert.Null(terms!.OwnNextDue);
    }

    [Fact]
    public async Task The_need_window_saves_unedited_what_it_read_beside_an_unreadable_need_row_and_the_row_goes()
    {
        using var app = new FixedDateApp(Today);
        var (loan, category) = await LoanWithUnreadableNeedRow(app);
        var read = await Read(app, category);

        // The read's stamp is the stamp the write judges, so the window's own Save is never stale.
        await app.Api.Ok(Send(app, category, read.GetRawText()));

        var rows = 0;
        await app.WithDbAsync(async db => rows = await db.Set<NeedRow>().CountAsync(n => n.CategoryId == category));
        Assert.Equal(0, rows);
        Assert.Equal("2026-12-15", (await Read(app, category)).GetProperty("byDate").Str("nextDue"));
        Assert.Equal("2026-12-15", (await app.Api.Account(loan)).GetProperty("loan").Str("nextDue"));
    }

    [Fact]
    public async Task A_scheduled_item_that_cannot_be_read_can_be_renamed_and_deleted()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Odd single"));
        var odd = await CategoryNeedTests.StoreBill(app, category, b => { b.Pattern = SchedulePatternKind.MonthlyOnDay; b.DayOfMonth = 20; b.EveryN = 1; b.StartDate = new DateOnly(2026, 6, 20); });
        await app.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE \"ScheduledItems\" SET \"Pattern\" = {0} WHERE \"Id\" = {1}", "Fortnightly", odd));

        var renamed = await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{odd}", new { name = "Renamed" }));

        Assert.Equal(JsonValueKind.Null, renamed.GetProperty("nextDue").ValueKind);
        Assert.Equal("Fortnightly", await RawPatternAsync(app, category));
        Assert.Equal(HttpStatusCode.NoContent, (await app.Api.Delete($"/api/scheduled-items/{odd}")).StatusCode);
    }

    [Fact]
    public async Task A_readable_need_beside_a_stray_unreadable_item_reads_as_itself()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Stray odd"));
        await app.SetNeed(category, "weekly", 2_500);
        await app.WithDbAsync(async db =>
        {
            db.Add(new ScheduledItem { Kind = ScheduledKind.Pay, Name = "Stray", AmountCents = 100, StartDate = new DateOnly(2026, 6, 1), Pattern = SchedulePatternKind.MonthlyOnDay, DayOfMonth = 1, EveryN = 1 });
            await db.SaveChangesAsync();
        });
        await app.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE \"ScheduledItems\" SET \"Kind\" = 'Yearly', \"CategoryId\" = {0} WHERE \"Name\" = 'Stray'", category));

        var read = await Read(app, category);

        Assert.False(read.GetProperty("unreadable").GetBoolean());
        Assert.Equal("weekly", read.Str("kind"));
    }

    [Fact]
    public async Task A_priority_changed_elsewhere_makes_the_window_stale()
    {
        using var app = new FixedDateApp(Today);
        var category = await app.Category(BudgetKit.Name("Stale priority"));
        await app.Api.Ok(app.Api.Put(Path(category), new { kind = "monthly", amountCents = 2_000, mode = "topUp", priority = "important" }));
        var stale = await Read(app, category);
        await app.Api.Ok(app.Api.Patch($"/api/categories/{category}", new { priority = "critical" }));

        await UndoApp.Refused(await Send(app, category, Edited(stale, n => n["amountCents"] = 2_500)), HttpStatusCode.Conflict, OneNeed.ChangedCode);

        Assert.Equal("critical", (await Read(app, category)).Str("priority"));
    }

    [Fact]
    public async Task Twice_a_month_counts_24_dates_a_year_and_a_kept_fortnightly_schedule_of_the_loans_own_covers()
    {
        using var app = new FixedDateApp(Today);
        var monthly = await LoanCategory(app, 320_000, "monthly");
        await app.WithDbAsync(async db =>
        {
            var bill = await db.Set<ScheduledItem>().SingleAsync(s => s.CategoryId == monthly);
            bill.Pattern = SchedulePatternKind.TwiceMonthly;
            bill.DayOfMonth = 1;
            bill.SecondDayOfMonth = 15;
            bill.EveryN = 1;
            bill.AmountCents = 160_000;
            await db.SaveChangesAsync();
        });
        // 1,600.00 twice a month is 38,400.00 a year: it covers; 1,599.99 does not.
        var read = await Read(app, monthly);
        Assert.True((await app.Api.Ok(app.Api.Send(HttpMethod.Post, Path(monthly) + "/preview", read.GetRawText()))).GetProperty("coversLoan").GetBoolean());
        var less = Edited(read, n => n["amountCents"] = 159_999);
        Assert.False((await app.Api.Ok(app.Api.Send(HttpMethod.Post, Path(monthly) + "/preview", less))).GetProperty("coversLoan").GetBoolean());

        // The loan's own fortnightly repayment, kept: every 2 weeks at 1,000.00 covers 26,000.00 a year.
        var fortnightly = await LoanCategory(app, 100_000, "fortnightly");
        var own = await Read(app, fortnightly);
        Assert.True((await app.Api.Ok(app.Api.Send(HttpMethod.Post, Path(fortnightly) + "/preview", own.GetRawText()))).GetProperty("coversLoan").GetBoolean());
    }

    [Fact]
    public void Leaving_out_the_same_unreadable_row_again_logs_it_once()
    {
        var logs = new Budgeting.Api.Tests.Auth.LogCapture();
        using var factory = Microsoft.Extensions.Logging.LoggerFactory.Create(b => b.AddProvider(logs));
        var bad = new NeedRow { CategoryId = Guid.NewGuid(), Kind = (NeedKind)(-1), AmountCents = 1, Mode = NeedMode.TopUp };

        StoredShapes.Readable([bad], factory.CreateLogger("test"));
        StoredShapes.Readable([bad], factory.CreateLogger("test"));

        Assert.Single(logs.Lines);
    }

    [Fact]
    public void Leaving_out_an_unreadable_row_logs_its_type_and_id_and_nothing_else()
    {
        var logs = new Budgeting.Api.Tests.Auth.LogCapture();
        using var factory = Microsoft.Extensions.Logging.LoggerFactory.Create(b => b.AddProvider(logs));
        var good = new NeedRow { CategoryId = Guid.NewGuid(), Kind = NeedKind.Weekly, AmountCents = 1_234, Mode = NeedMode.TopUp };
        var bad = new NeedRow { CategoryId = Guid.NewGuid(), Kind = (NeedKind)7, AmountCents = 98_765, Mode = NeedMode.TopUp };

        var kept = StoredShapes.Readable([good, bad], factory.CreateLogger("test"));

        Assert.Equal([good], kept);
        var line = Assert.Single(logs.Lines);
        Assert.StartsWith("Error ", line, StringComparison.Ordinal);
        Assert.Contains(bad.Id.ToString(), line, StringComparison.Ordinal);
        Assert.Contains("Need", line, StringComparison.Ordinal);
        Assert.DoesNotContain("98765", line, StringComparison.Ordinal);
        Assert.DoesNotContain(bad.CategoryId.ToString(), line, StringComparison.Ordinal);
    }
}
