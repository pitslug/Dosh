using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Undo;
using Budgeting.Engine.Scheduling;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// A need by a date that does not repeat (docs/SPEC.md 2.2, 4.9 and 4.15; owner, 6 December 2026): one date, saved for from
/// a "Save from" month, made only in the need window. Today is Thursday 10 December 2026 unless a test says otherwise. All
/// names and figures are invented.
/// </summary>
public class OneOffNeedTests
{
    private const string Today = "2026-12-10";

    private static string Path(Guid categoryId) => $"/api/categories/{categoryId}/need";

    private static object Once(string nextDue, string? saveFrom, long amountCents = 120_000, string mode = "topUp") =>
        new { kind = "byDate", amountCents, mode, byDate = new { repeat = "once", nextDue, saveFrom, isActive = true } };

    private static Task<HttpResponseMessage> Put(FixedDateApp app, Guid categoryId, object body) => app.Api.Put(Path(categoryId), body);

    private static Task<HttpResponseMessage> Send(FixedDateApp app, Guid categoryId, string json) => app.Api.Send(HttpMethod.Put, Path(categoryId), json);

    private static Task<JsonElement> Read(FixedDateApp app, Guid categoryId) => app.Api.Get(Path(categoryId));

    private static string Edited(JsonElement read, Action<JsonObject> edit)
    {
        var node = JsonNode.Parse(read.GetRawText())!.AsObject();
        edit(node);
        return node.ToJsonString();
    }

    /// <summary>A one-off stored straight in, as one set up before today's month would be (the write now refuses an earlier month).</summary>
    private static Task<Guid> StoreOnce(FixedDateApp app, Guid categoryId, DateOnly date, DateOnly saveFrom, long amountCents = 120_000) =>
        CategoryNeedTests.StoreBill(app, categoryId, b =>
        {
            b.AmountCents = amountCents;
            b.Pattern = SchedulePatternKind.Once;
            b.Anchor = date;
            b.StartDate = date;
            b.SaveFrom = saveFrom;
        });

    private static async Task<(FixedDateApp App, Guid Category)> HolidayAsync(string today = Today)
    {
        var app = new FixedDateApp(today);
        await app.Api.CreateAccount(BudgetKit.Name("Everyday"), openingCents: 1_000_000, asAt: "2026-11-01");
        var category = await app.Category(BudgetKit.Name("Holiday"));
        return (app, category);
    }

    // ---- The write and the read ----

    [Fact]
    public async Task A_one_off_is_stored_with_its_date_held_as_given_and_its_save_from_month_and_reads_back_as_once()
    {
        var (app, holiday) = await HolidayAsync();
        using var _ = app;
        var answer = await app.Api.Ok(Put(app, holiday, Once("2027-06-15", "2027-01")));

        var bill = Assert.Single(await CategoryNeedTests.BillsAsync(app, holiday));
        Assert.Equal((SchedulePatternKind.Once, new DateOnly(2027, 6, 15), new DateOnly(2027, 6, 15), new DateOnly(2027, 1, 1), (int?)null, (int?)null, 0, WeekendRule.None),
            (bill.Pattern, bill.Anchor!.Value, bill.StartDate, bill.SaveFrom!.Value, bill.EveryN, bill.DayOfMonth, bill.OffsetDays, bill.WeekendRule));
        var byDate = answer.GetProperty("byDate");
        Assert.Equal(("once", "2027-06-15", "2027-01", "2027-06-15", false),
            (byDate.Str("repeat"), byDate.Str("nextDue"), byDate.Str("saveFrom"), byDate.Str("baseDue"), byDate.GetProperty("ended").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, byDate.GetProperty("everyMonths").ValueKind);
    }

    [Fact]
    public async Task The_budget_asks_200_a_month_from_January_to_June_with_a_plan_of_200_and_nothing_either_side()
    {
        var (app, holiday) = await HolidayAsync();
        using var _ = app;
        await app.Api.Ok(Put(app, holiday, Once("2027-06-15", "2027-01")));

        foreach (var month in new[] { "2026-12", "2027-07" })
        {
            var f = (await app.Month(month)).Figures(holiday);
            Assert.Equal((0L, 0L), (f.Cents("monthNeededCents"), f.Cents("planCents")));
        }
        var january = await app.Month("2027-01");
        Assert.Equal((20_000L, 20_000L, 20_000L), (january.Figures(holiday).Cents("monthNeededCents"), january.Figures(holiday).Cents("planCents"),
            january.CategoryIn(holiday).GetProperty("funding").Cents("planFundCents")));
        var bill = january.CategoryIn(holiday).GetProperty("bill");
        Assert.Equal((6, 120_000L, "2027-06-15", "2027-06-15"), (bill.GetProperty("monthsLeft").GetInt32(), bill.Cents("targetCents"), bill.Str("dueDate"), bill.Str("nextDue")));
    }

    [Fact]
    public async Task Set_up_in_March_saving_from_January_with_nothing_allocated_March_asks_300()
    {
        // Stored straight in: since 6 December 2026 the write refuses a save-from month before today's (A_new_or_changed_...).
        var (app, holiday) = await HolidayAsync("2027-03-04");
        using var _ = app;
        await CategoryNeedTests.StoreBill(app, holiday, b =>
        {
            b.AmountCents = 120_000;
            b.Pattern = SchedulePatternKind.Once;
            b.Anchor = new DateOnly(2027, 6, 15);
            b.StartDate = new DateOnly(2027, 6, 15);
            b.SaveFrom = new DateOnly(2027, 1, 1);
        });
        var march = await app.Month("2027-03");
        Assert.Equal((30_000L, 20_000L), (march.Figures(holiday).Cents("monthNeededCents"), march.Figures(holiday).Cents("planCents")));
        Assert.Equal(4, march.CategoryIn(holiday).GetProperty("bill").GetProperty("monthsLeft").GetInt32());
    }

    [Fact]
    public async Task Keep_keeps_a_one_off_exactly_and_so_does_sending_the_read_back()
    {
        var (app, holiday) = await HolidayAsync();
        using var _ = app;
        await app.Api.Ok(Put(app, holiday, Once("2027-06-15", "2027-01")));
        var stored = await CategoryNeedTests.StoredAsync(app, holiday);
        var read = await Read(app, holiday);

        await app.Api.Ok(Send(app, holiday, read.GetRawText()));
        Assert.Equal(stored, await CategoryNeedTests.StoredAsync(app, holiday));

        var kept = await app.Api.Ok(Send(app, holiday, Edited(read, n =>
        {
            n["amountCents"] = 90_000;
            n["byDate"]!["repeat"] = "keep";
            n["byDate"]!.AsObject().Remove("saveFrom");
        })));
        var bill = Assert.Single(await CategoryNeedTests.BillsAsync(app, holiday));
        Assert.Equal((SchedulePatternKind.Once, new DateOnly(2027, 1, 1), 90_000L), (bill.Pattern, bill.SaveFrom!.Value, bill.AmountCents));
        Assert.Equal("2027-01", kept.GetProperty("byDate").Str("saveFrom"));
    }

    [Fact]
    public async Task A_changed_save_from_month_is_stored_and_changes_the_stamp()
    {
        var (app, holiday) = await HolidayAsync();
        using var _ = app;
        var first = await app.Api.Ok(Put(app, holiday, Once("2027-06-15", "2027-01")));
        var second = await app.Api.Ok(Send(app, holiday, Edited(first, n => n["byDate"]!["saveFrom"] = "2027-03")));
        Assert.Equal(new DateOnly(2027, 3, 1), Assert.Single(await CategoryNeedTests.BillsAsync(app, holiday)).SaveFrom);
        Assert.NotEqual(first.Str("revision"), second.Str("revision"));

        // A window that read the January need is told it changed.
        await UndoApp.Refused(await Send(app, holiday, Edited(first, n => n["amountCents"] = 1)), HttpStatusCode.Conflict, "need_changed");
    }

    [Fact]
    public async Task Moving_between_a_one_off_and_a_repeat_sets_and_clears_the_save_from_month()
    {
        var (app, holiday) = await HolidayAsync();
        using var _ = app;
        await app.Api.Ok(Put(app, holiday, Once("2027-06-15", "2027-01")));
        var months = await app.Api.Ok(Put(app, holiday,
            new { kind = "byDate", amountCents = 5_000, mode = "topUp", byDate = new { repeat = "months", nextDue = "2027-01-07", everyMonths = 1 } }));
        var bill = Assert.Single(await CategoryNeedTests.BillsAsync(app, holiday));
        Assert.Equal((SchedulePatternKind.MonthlyOnDay, (DateOnly?)null), (bill.Pattern, bill.SaveFrom));
        Assert.Equal(JsonValueKind.Null, months.GetProperty("byDate").GetProperty("saveFrom").ValueKind);

        await app.Api.Ok(Put(app, holiday, Once("2027-02-20", "2026-12")));
        bill = Assert.Single(await CategoryNeedTests.BillsAsync(app, holiday));
        Assert.Equal((SchedulePatternKind.Once, new DateOnly(2026, 12, 1), new DateOnly(2027, 2, 20)), (bill.Pattern, bill.SaveFrom!.Value, bill.Anchor!.Value));
    }

    [Fact]
    public async Task A_stored_one_off_whose_date_has_passed_still_reads_and_still_echoes()
    {
        // Stored straight in, as the app finds a one-off after its date.
        var (later, passed) = await HolidayAsync("2027-04-02");
        using var _ = later;
        await CategoryNeedTests.StoreBill(later, passed, b =>
        {
            b.Pattern = SchedulePatternKind.Once;
            b.Anchor = new DateOnly(2027, 3, 20);
            b.StartDate = new DateOnly(2027, 3, 20);
            b.SaveFrom = new DateOnly(2027, 1, 1);
        });
        var stored = await CategoryNeedTests.StoredAsync(later, passed);
        var read = await Read(later, passed);
        Assert.Equal(("once", "2027-03-20", "2027-01", true), (read.GetProperty("byDate").Str("repeat"), read.GetProperty("byDate").Str("nextDue"),
            read.GetProperty("byDate").Str("saveFrom"), read.GetProperty("byDate").GetProperty("ended").GetBoolean()));
        await later.Api.Ok(Send(later, passed, read.GetRawText()));
        Assert.Equal(stored, await CategoryNeedTests.StoredAsync(later, passed));
        // Changing only its amount keeps it too.
        await later.Api.Ok(Send(later, passed, Edited(read, n => n["amountCents"] = 1_000)));
        Assert.Equal(new DateOnly(2027, 3, 20), Assert.Single(await CategoryNeedTests.BillsAsync(later, passed)).Anchor);
    }

    // ---- Refusals ----

    [Fact]
    public async Task The_one_off_refusals_say_it_in_plain_words_and_store_nothing()
    {
        var (app, holiday) = await HolidayAsync();
        using var _ = app;
        var cases = new (object Body, string Words)[]
        {
            (Once("2027-06-15", "2027-07"), "The month to save from must be no later than the month of the date."),
            (Once("2026-12-09", "2026-11"), "The date must be today or later: a need that does not repeat cannot be set up for a day that has passed."),
            (Once("2027-06-15", null), "Choose the month to save from."),
            (Once("2027-06-15", "June"), "Choose the month to save from."),
            (Once("2027-06-15", "1899-12"), "The month to save from must be between January 1900 and December 2999."),
            (new { kind = "byDate", amountCents = 100, byDate = new { repeat = "once", saveFrom = "2027-01" } }, "Choose the date it is next due."),
            (Once("3000-01-01", "2027-01"), "The date must be between 1 January 1900 and 31 December 2999."),
        };
        foreach (var (body, words) in cases)
        {
            var detail = await UndoApp.Refused(await Put(app, holiday, body), HttpStatusCode.BadRequest, "need_invalid");
            Assert.Equal(words, detail);
            Assert.DoesNotMatch("[a-z][A-Z]|byDate|saveFrom|nextDue", detail);
        }
        Assert.Empty(await CategoryNeedTests.BillsAsync(app, holiday));
    }

    [Fact]
    public async Task A_new_or_changed_one_off_may_not_save_from_a_month_before_todays_but_a_stored_one_keeps_its_month()
    {
        const string words = "The month to save from must be this month or later.";
        var (app, holiday) = await HolidayAsync("2027-04-02");
        using var _ = app;
        Assert.Equal(words, await UndoApp.Refused(await Put(app, holiday, Once("2027-06-15", "2027-03")), HttpStatusCode.BadRequest, "need_invalid"));
        Assert.Empty(await CategoryNeedTests.BillsAsync(app, holiday));
        await app.Api.Ok(Put(app, holiday, Once("2027-06-15", "2027-04")));

        // Stored before the rule, saving from January: it reads and echoes as it is, and a changed amount keeps its month.
        var old = await app.Category(BudgetKit.Name("Old one-off"));
        await CategoryNeedTests.StoreBill(app, old, b =>
        {
            b.Pattern = SchedulePatternKind.Once;
            b.Anchor = new DateOnly(2027, 6, 15);
            b.StartDate = new DateOnly(2027, 6, 15);
            b.SaveFrom = new DateOnly(2027, 1, 1);
        });
        var read = await Read(app, old);
        await app.Api.Ok(Send(app, old, Edited(read, n => n["amountCents"] = 5_000)));
        Assert.Equal(new DateOnly(2027, 1, 1), Assert.Single(await CategoryNeedTests.BillsAsync(app, old)).SaveFrom);
        // A new date, or a different month before today's, is a change and meets the rule.
        read = await Read(app, old);
        Assert.Equal(words, await UndoApp.Refused(await Send(app, old, Edited(read, n => n["byDate"]!["nextDue"] = "2027-07-15")),
            HttpStatusCode.BadRequest, "need_invalid"));
        Assert.Equal(words, await UndoApp.Refused(await Send(app, old, Edited(read, n => n["byDate"]!["saveFrom"] = "2027-02")),
            HttpStatusCode.BadRequest, "need_invalid"));
        Assert.Equal(new DateOnly(2027, 1, 1), Assert.Single(await CategoryNeedTests.BillsAsync(app, old)).SaveFrom);

        // A stored month not on its first day (hand data) is still its month: an unedited echo is not a change.
        var odd = await app.Category(BudgetKit.Name("Mid-month one-off"));
        await StoreOnce(app, odd, new DateOnly(2027, 6, 15), new DateOnly(2027, 1, 20));
        var oddRead = await Read(app, odd);
        Assert.Equal("2027-01", oddRead.GetProperty("byDate").Str("saveFrom"));
        await app.Api.Ok(Send(app, odd, oddRead.GetRawText()));
    }

    [Fact]
    public async Task The_read_gives_todays_month_as_the_save_from_default_whatever_the_need()
    {
        var (app, holiday) = await HolidayAsync("2027-04-02");
        using var _ = app;
        Assert.Equal("2027-04", (await Read(app, holiday)).Str("saveFromDefault"));
        await app.Api.Ok(Put(app, holiday, Once("2027-06-15", "2027-05")));
        var read = await Read(app, holiday);
        Assert.Equal(("2027-04", "2027-05"), (read.Str("saveFromDefault"), read.GetProperty("byDate").Str("saveFrom")));
    }

    [Fact]
    public async Task A_loans_repayment_never_becomes_a_one_off()
    {
        using var app = new FixedDateApp(Today);
        var loan = await app.Api.CreateAccount(BudgetKit.Name("Car loan"), group: "loan", openingCents: -2_000_000, asAt: "2026-11-01",
            loan: new { rateBasisPoints = 700, repaymentCents = 50_000, frequency = "monthly", nextDue = "2026-12-15" });
        var repayment = (await app.Api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        var stored = await CategoryNeedTests.StoredAsync(app, repayment);

        var detail = await UndoApp.Refused(await Put(app, repayment, Once("2027-06-15", "2027-01")), HttpStatusCode.BadRequest, "need_invalid");
        Assert.Equal("A loan's repayment repeats, so it cannot be set up as a need that does not repeat.", detail);
        await UndoApp.Refused(await app.Api.Post(Path(repayment) + "/preview", Once("2027-06-15", "2027-01")), HttpStatusCode.BadRequest, "need_invalid");
        Assert.Equal(stored, await CategoryNeedTests.StoredAsync(app, repayment));
    }

    // ---- The preview ----

    [Fact]
    public async Task The_preview_of_a_one_off_says_back_its_one_date_and_its_save_from_month_and_saves_nothing()
    {
        var (app, holiday) = await HolidayAsync();
        using var _ = app;
        var preview = await app.Api.Ok(app.Api.Post(Path(holiday) + "/preview", Once("2027-06-15", "2027-01", 99_000)));
        Assert.Equal(["2027-06-15"], preview.GetProperty("nextDates").EnumerateArray().Select(d => d.GetString()));
        Assert.Equal(JsonValueKind.Null, preview.GetProperty("schedule").ValueKind);
        Assert.True(preview.GetProperty("rebuilds").GetBoolean());
        Assert.Equal(99_000, preview.GetProperty("amountCents").GetInt64());
        var repeats = preview.GetProperty("repeats");
        Assert.Equal(("2027-01", JsonValueKind.Null, JsonValueKind.Null, JsonValueKind.Null), (repeats.Str("saveFrom"), repeats.GetProperty("everyMonths").ValueKind,
            repeats.GetProperty("words").ValueKind, repeats.GetProperty("weekendRule").ValueKind));
        Assert.Empty(await CategoryNeedTests.BillsAsync(app, holiday));
    }

    [Fact]
    public async Task The_schedule_preview_answers_a_one_off_with_its_date_when_it_counts()
    {
        using var app = new FixedDateApp(Today);
        var dates = await app.Api.Ok(app.Api.Post("/api/scheduled-items/preview", new { startDate = "2027-06-15", schedule = new { pattern = "once", anchor = "2027-06-15" } }));
        Assert.Equal(["2027-06-15"], dates.GetProperty("dates").EnumerateArray().Select(d => d.GetString()));
        var none = await app.Api.Ok(app.Api.Post("/api/scheduled-items/preview", new { startDate = "2027-06-16", schedule = new { pattern = "once", anchor = "2027-06-15" } }));
        Assert.Empty(none.GetProperty("dates").EnumerateArray());
        // A one-off takes no offset or weekend rule, here as in the shape rule.
        var bent = await app.Api.Post("/api/scheduled-items/preview", new { startDate = "2027-06-15", schedule = new { pattern = "once", anchor = "2027-06-15", offsetDays = 2 } });
        Assert.Equal(HttpStatusCode.BadRequest, bent.StatusCode);
        Assert.Contains("no days before or after and no weekend rule", await bent.Content.ReadAsStringAsync());
    }

    // ---- The scheduled-items door ----

    private const string DoorWords = "A need by a date that does not repeat is set up in its category's need window.";

    [Fact]
    public async Task The_scheduled_items_door_refuses_to_make_a_one_off()
    {
        var (app, holiday) = await HolidayAsync();
        using var _ = app;
        var detail = await TestApi.Problem(await app.Api.Post("/api/scheduled-items", new
        {
            kind = "bill", name = "Holiday", amountCents = 100, categoryId = holiday, startDate = "2027-06-15", schedule = new { pattern = "once", anchor = "2027-06-15" },
        }), HttpStatusCode.BadRequest);
        Assert.Equal(DoorWords, detail);

        var monthly = await app.MonthlyBill("Water", holiday, 5_000, 20, "2026-12-20");
        Assert.Equal(DoorWords, await TestApi.Problem(await app.Api.Patch($"/api/scheduled-items/{monthly}", new { schedule = new { pattern = "once", anchor = "2027-06-15" } }),
            HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task The_door_may_change_a_one_offs_amount_and_name_and_a_new_repeat_clears_its_save_from_month()
    {
        var (app, holiday) = await HolidayAsync();
        using var _ = app;
        await app.Api.Ok(Put(app, holiday, Once("2027-06-15", "2027-01")));
        var id = Assert.Single(await CategoryNeedTests.BillsAsync(app, holiday)).Id;

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{id}", new { amountCents = 80_000, name = "Trip" }));
        var bill = Assert.Single(await CategoryNeedTests.BillsAsync(app, holiday));
        Assert.Equal((80_000L, SchedulePatternKind.Once, new DateOnly(2027, 1, 1)), (bill.AmountCents, bill.Pattern, bill.SaveFrom!.Value));

        // Its start date is its date, so the door cannot move it on its own.
        Assert.Equal("A need by a date that does not repeat counts from its date: its start date is the date.",
            await TestApi.Problem(await app.Api.Patch($"/api/scheduled-items/{id}", new { startDate = "2027-01-01" }), HttpStatusCode.BadRequest));

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{id}", new { schedule = new { pattern = "monthlyOnDay", dayOfMonth = 15 }, startDate = "2027-01-15" }));
        bill = Assert.Single(await CategoryNeedTests.BillsAsync(app, holiday));
        Assert.Equal((SchedulePatternKind.MonthlyOnDay, (DateOnly?)null), (bill.Pattern, bill.SaveFrom));
    }

    // ---- Stored data that breaks the shape never breaks a read ----

    [Fact]
    public async Task A_stored_one_off_with_no_save_from_month_or_a_save_from_month_on_a_repeat_is_unreadable_and_skipped()
    {
        var (app, broken) = await HolidayAsync();
        using var _ = app;
        await CategoryNeedTests.StoreBill(app, broken, b =>
        {
            b.Pattern = SchedulePatternKind.Once;
            b.Anchor = new DateOnly(2027, 6, 15);
            b.StartDate = new DateOnly(2027, 6, 15);
        });
        var odd = await app.Category(BudgetKit.Name("Odd"));
        await CategoryNeedTests.StoreBill(app, odd, b =>
        {
            b.Pattern = SchedulePatternKind.MonthlyOnDay;
            b.DayOfMonth = 15;
            b.EveryN = 1;
            b.StartDate = new DateOnly(2026, 12, 15);
            b.SaveFrom = new DateOnly(2026, 11, 1);
        });

        var shapes = new (string Name, Action<ScheduledItem> Break)[]
        {
            ("Offset", b => b.OffsetDays = 2),
            ("Weekend", b => b.WeekendRule = WeekendRule.NextWeekday),
            ("Started", b => b.StartDate = new DateOnly(2027, 6, 1)),
        };
        foreach (var (name, breakIt) in shapes)
        {
            var bent = await app.Category(BudgetKit.Name(name));
            await CategoryNeedTests.StoreBill(app, bent, b =>
            {
                b.Pattern = SchedulePatternKind.Once;
                b.Anchor = new DateOnly(2027, 6, 15);
                b.StartDate = new DateOnly(2027, 6, 15);
                b.SaveFrom = new DateOnly(2027, 1, 1);
                breakIt(b);
            });
            Assert.True((await Read(app, bent)).GetProperty("unreadable").GetBoolean(), name);
        }

        Assert.True((await Read(app, broken)).GetProperty("unreadable").GetBoolean());
        Assert.True((await Read(app, odd)).GetProperty("unreadable").GetBoolean());
        var month = await app.Month("2027-01");
        Assert.Equal(0, month.Figures(broken).Cents("monthNeededCents"));
        Assert.Equal(0, month.Figures(odd).Cents("monthNeededCents"));
        // Setting the need again replaces it.
        await app.Api.Ok(Put(app, broken, Once("2027-06-15", "2027-01")));
        Assert.False((await Read(app, broken)).GetProperty("unreadable").GetBoolean());
    }

    // ---- What is still to come: the strip, the Runway, funded ahead ----

    [Fact]
    public async Task The_strip_lists_a_one_offs_date_covered_by_what_was_assigned_since_its_save_from_month()
    {
        var (app, holiday) = await HolidayAsync("2027-06-10");
        using var _ = app;
        await StoreOnce(app, holiday, new DateOnly(2027, 6, 15), new DateOnly(2027, 1, 1));
        foreach (var month in new[] { "2027-01", "2027-02", "2027-03", "2027-04", "2027-05", "2027-06" }) await app.Allocate(month, holiday, 20_000);

        var june = await app.Month("2027-06");
        var entry = Assert.Single(june.GetProperty("comingUp").EnumerateArray(), e => e.Str("categoryId") == holiday.ToString());
        Assert.Equal(("2027-06-15", -120_000L, true), (entry.Str("date"), entry.Cents("amountCents"), entry.GetProperty("covered").GetBoolean()));
        Assert.Equal("2027-06-15", june.CategoryIn(holiday).GetProperty("bill").Str("nextDue"));

        var runway = await app.Api.Get("/api/budget/2027-06/runway?scale=week");
        var cells = runway.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("categoryId").GetGuid() == holiday).GetProperty("cells").EnumerateArray().ToList();
        var due = Assert.Single(cells, c => c.Cents("neededCents") != 0);
        Assert.Equal(120_000, due.Cents("neededCents"));
        Assert.True(due.GetProperty("funded").GetBoolean());
    }

    [Fact]
    public async Task Funded_ahead_runs_until_the_week_of_a_one_offs_date_when_only_part_is_held()
    {
        // Wednesday 10 March 2027: 600.00 held towards 1,200.00 due Tuesday 15 June covers every week up to the one holding it.
        var (app, holiday) = await HolidayAsync("2027-03-10");
        using var _ = app;
        await StoreOnce(app, holiday, new DateOnly(2027, 6, 15), new DateOnly(2027, 1, 1));
        foreach (var month in new[] { "2027-01", "2027-02", "2027-03" }) await app.Allocate(month, holiday, 20_000);
        Assert.Equal(14, (await app.Month("2027-03")).Figures(holiday).GetProperty("fundedWeeks").GetInt32());
    }

    // ---- Merging ----

    [Fact]
    public async Task Merging_a_category_with_a_one_off_into_a_loans_repayment_leaves_the_one_off_behind()
    {
        var (app, holiday) = await HolidayAsync();
        using var _ = app;
        await app.Api.Ok(Put(app, holiday, Once("2027-06-15", "2027-01")));
        var loan = await app.Api.CreateAccount(BudgetKit.Name("Car loan"), group: "loan", openingCents: -2_000_000, asAt: "2026-11-01",
            loan: new { rateBasisPoints = 700, repaymentCents = 50_000, frequency = "monthly", nextDue = "2026-12-15" });
        var repayment = (await app.Api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        await app.Api.Ok(Put(app, repayment, new { kind = "none" }));

        var preview = await app.Api.Ok(app.Api.Post($"/api/categories/{holiday}/merge/preview", new { intoId = repayment }));
        Assert.Equal("targetTakesNoOneOff", preview.Str("need"));
        await app.Api.Ok(app.Api.Post($"/api/categories/{holiday}/merge", new { intoId = repayment }));
        Assert.Empty(await CategoryNeedTests.BillsAsync(app, repayment));
    }
}
