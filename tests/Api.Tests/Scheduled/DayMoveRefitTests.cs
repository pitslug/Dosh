using Budgeting.Api.Tests.Budget;

namespace Budgeting.Api.Tests.Scheduled;

/// <summary>
/// A re-fit maps an old link to a new occurrence by comparing the old schedule with the new one (SPEC 4.15 R5 step 4),
/// never by the payment's own date. A pure day move keeps as many settled occurrences as before.
/// </summary>
public class DayMoveRefitTests
{
    /// <summary>
    /// 80.00 monthly on <paramref name="fromDay"/> from September 2026, paid September to November
    /// <paramref name="paidDaysEarly"/> days before each due date; today 1 December 2026; the day moved to <paramref name="toDay"/>.
    /// </summary>
    [Theory]
    [InlineData(1, 15, 0)]
    [InlineData(14, 25, 0)]
    [InlineData(14, 24, 4)]
    [InlineData(14, 15, 10)]
    [InlineData(28, 14, 0)]
    public async Task A_pure_day_move_moves_every_payment_to_its_own_months_new_date(int fromDay, int toDay, int paidDaysEarly)
    {
        using var app = new FixedDateApp("2026-12-01");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-08-01");
        var phone = await app.Category("Phone");
        var bill = await app.MonthlyBill("Phone", phone, 8000, fromDay, "2026-09-01", cash);
        var rows = new List<Guid>();
        foreach (var month in new[] { 9, 10, 11 })
        {
            var due = new DateOnly(2026, month, fromDay);
            var row = await app.Payment(cash, phone, due.AddDays(-paidDaysEarly).ToString("yyyy-MM-dd"), 8000);
            Assert.Equal(due.ToString("yyyy-MM-dd"), await app.LinkOf(cash, row));
            rows.Add(row);
        }
        var settledBefore = await app.SettledCount(bill);

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { schedule = OccurrenceKit.MonthlyOn(toDay) }));

        var links = new List<string?>();
        foreach (var row in rows) links.Add(await app.LinkOf(cash, row));
        Assert.Equal([$"2026-09-{toDay:00}", $"2026-10-{toDay:00}", $"2026-11-{toDay:00}"], links);
        Assert.Equal(settledBefore, await app.SettledCount(bill));
        Assert.Equal($"2026-12-{toDay:00}", (await app.Item(bill)).Str("nextDue"));
        Assert.Equal(8000, (await app.Month("2026-12")).Figures(phone).Cents("neededCents"));
    }

    /// <summary>A monthly day, 0 meaning the last day of the month, as a schedule body.</summary>
    internal static object Monthly(int day) => day == 0 ? new { pattern = "monthlyLastDay" } : OccurrenceKit.MonthlyOn(day);

    /// <summary>The date a monthly day falls on in a month, clamped to the month's end; 0 is the last day.</summary>
    internal static DateOnly On(int year, int month, int day)
    {
        var last = DateTime.DaysInMonth(year, month);
        return new DateOnly(year, month, day == 0 || day > last ? last : day);
    }

    /// <summary>
    /// 80.00 monthly on <paramref name="fromDay"/> (0 is the last day, counted as 31) from 1 January 2026, paid January to
    /// November, across February and the 30-day months, <paramref name="paidDaysEarly"/> days before each due date; today
    /// 1 December 2026; the day moved to <paramref name="toDay"/> with the start date left alone. The shift comes from the
    /// two schedules alone (SPEC 4.15 R5): with dd the new day less the old, each occurrence pairs with the same month's
    /// new date when dd is -15 to 15, the next month's when dd is -16 or less, the previous month's when dd is 16 or
    /// more. The start date keeps its distance before the first old occurrence (13 days before 14 January: 13 days before
    /// its counterpart), never reaching the counterpart of the occurrence before. Worked out by hand from that rule: the
    /// start, the next due, December's Needed (80.00; 40.00 when the next due falls in January; 160.00 when an
    /// occurrence is pulled back into November), how many overdue entries the strip shows, and where the March payment lands.
    /// </summary>
    [Theory]
    [InlineData(1, 15, 0, "2026-01-15", "2026-12-15", 8000, 0, "2026-03-15")]
    [InlineData(1, 16, 0, "2026-01-16", "2026-12-16", 8000, 0, "2026-03-16")]
    [InlineData(14, 29, 0, "2026-01-16", "2026-12-29", 8000, 0, "2026-03-29")]
    // dd = 16: the previous month's 31st. The unpaid 15 December pairs with 30 November, overdue on 1 December.
    [InlineData(15, 31, 0, "2025-12-17", "2026-11-30", 16000, 1, "2026-02-28")]
    [InlineData(14, 25, 0, "2026-01-12", "2026-12-25", 8000, 0, "2026-03-25")]
    [InlineData(14, 24, 4, "2026-01-11", "2026-12-24", 8000, 0, "2026-03-24")]
    [InlineData(14, 15, 10, "2026-01-02", "2026-12-15", 8000, 0, "2026-03-15")]
    [InlineData(28, 14, 0, "2025-12-18", "2026-12-14", 8000, 0, "2026-03-14")]
    [InlineData(30, 0, 0, "2026-01-02", "2026-12-31", 8000, 0, "2026-03-31")]
    [InlineData(16, 1, 0, "2025-12-17", "2026-12-01", 8000, 0, "2026-03-01")]
    // dd = -16: the next month's 15th. The unpaid 31 December pairs with 15 January 2027.
    [InlineData(31, 15, 0, "2026-01-16", "2027-01-15", 4000, 0, "2026-04-15")]
    // dd = -30: the next month's 1st. 30 November pairs with 1 December, so 31 December pairs with 1 January 2027.
    [InlineData(0, 1, 0, "2026-01-02", "2027-01-01", 4000, 0, "2026-04-01")]
    public async Task A_pure_day_move_across_february_and_30_day_months_keeps_every_payment(int fromDay, int toDay, int paidDaysEarly,
        string startDate, string nextDue, long decemberNeeded, int overdue, string marchLink)
    {
        using var app = new FixedDateApp("2026-12-01");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 10000000, asAt: "2025-12-01");
        var phone = await app.Category("Phone");
        var bill = (await app.CreateScheduled(new
        {
            kind = "bill", name = "Phone", amountCents = 8000, categoryId = phone, accountId = cash, startDate = "2026-01-01", schedule = Monthly(fromDay),
        })).Id();
        var rows = new List<Guid>();
        for (var month = 1; month <= 11; month++)
        {
            var due = On(2026, month, fromDay);
            var row = await app.Payment(cash, phone, due.AddDays(-paidDaysEarly).ToString("yyyy-MM-dd"), 8000);
            Assert.Equal(due.ToString("yyyy-MM-dd"), await app.LinkOf(cash, row));
            rows.Add(row);
        }
        Assert.Equal(11, await app.SettledCount(bill));

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { schedule = Monthly(toDay) }));

        var links = new List<string?>();
        foreach (var row in rows) links.Add(await app.LinkOf(cash, row));
        Assert.DoesNotContain(null, links);
        Assert.Equal(11, await app.SettledCount(bill));
        var item = await app.Item(bill);
        Assert.Equal(startDate, item.Str("startDate"));
        Assert.Equal(nextDue, item.Str("nextDue"));
        Assert.Equal(decemberNeeded, (await app.Month("2026-12")).Figures(phone).Cents("neededCents"));
        Assert.Equal(overdue, (await app.ComingUpFor("2026-12", bill)).Sum(e => e.GetProperty("overdueCount").GetInt32()));
        Assert.Equal(marchLink, links[2]);
    }

    [Fact]
    public async Task Edited_between_the_old_and_new_day_14_december_paid_maps_to_28_december()
    {
        using var app = new FixedDateApp("2026-12-20");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 10000000, asAt: "2025-12-01");
        var phone = await app.Category("Phone");
        var bill = await app.MonthlyBill("Phone", phone, 8000, 14, "2026-01-01", cash);
        var rows = new List<Guid>();
        for (var month = 1; month <= 12; month++) rows.Add(await app.Payment(cash, phone, $"2026-{month:00}-14", 8000));

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { schedule = OccurrenceKit.MonthlyOn(28) }));

        Assert.Equal("2026-01-28", await app.LinkOf(cash, rows[0]));
        Assert.Equal("2026-12-28", await app.LinkOf(cash, rows[11]));
        Assert.Equal("2027-01-28", (await app.Item(bill)).Str("nextDue"));
        Assert.Equal(12, await app.SettledCount(bill));
    }

    [Fact]
    public async Task Edited_between_the_old_and_new_day_28_november_maps_to_14_november_and_14_december_is_due()
    {
        using var app = new FixedDateApp("2026-12-20");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 10000000, asAt: "2025-12-01");
        var phone = await app.Category("Phone");
        var bill = await app.MonthlyBill("Phone", phone, 8000, 28, "2026-01-01", cash);
        var rows = new List<Guid>();
        for (var month = 1; month <= 11; month++) rows.Add(await app.Payment(cash, phone, $"2026-{month:00}-28", 8000));

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { schedule = OccurrenceKit.MonthlyOn(14) }));

        Assert.Equal("2026-01-14", await app.LinkOf(cash, rows[0]));
        Assert.Equal("2026-11-14", await app.LinkOf(cash, rows[10]));
        Assert.Equal("2026-12-14", (await app.Item(bill)).Str("nextDue"));
        Assert.Equal(11, await app.SettledCount(bill));
    }

    [Fact]
    public async Task A_fortnightly_move_a_week_later_and_back_returns_every_link_the_start_and_next_due()
    {
        using var app = new FixedDateApp("2026-11-20");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-09-01");
        var cleaning = await app.Category("Cleaning");
        var bill = (await app.CreateScheduled(new
        {
            kind = "bill", name = "Cleaning", amountCents = 8000, categoryId = cleaning, accountId = cash, startDate = "2026-10-05",
            schedule = OccurrenceKit.EveryWeeks("2026-10-05", 2),
        })).Id();
        var rows = new List<Guid>();
        foreach (var date in new[] { "2026-10-05", "2026-10-19", "2026-11-02", "2026-11-16" }) rows.Add(await app.Payment(cash, cleaning, date, 8000));

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { schedule = OccurrenceKit.EveryWeeks("2026-10-12", 2) }));
        Assert.Equal("2026-10-12", (await app.Item(bill)).Str("startDate"));
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { schedule = OccurrenceKit.EveryWeeks("2026-10-05", 2) }));

        var links = new List<string?>();
        foreach (var row in rows) links.Add(await app.LinkOf(cash, row));
        Assert.Equal(["2026-10-05", "2026-10-19", "2026-11-02", "2026-11-16"], links);
        Assert.Equal("2026-10-05", (await app.Item(bill)).Str("startDate"));
        Assert.Equal("2026-11-30", (await app.Item(bill)).Str("nextDue"));
    }

    [Fact]
    public async Task A_monthly_move_from_the_31st_to_the_15th_and_back_returns_every_link_the_start_and_next_due()
    {
        using var app = new FixedDateApp("2026-11-15");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-07-01");
        var phone = await app.Category("Phone");
        var bill = await app.MonthlyBill("Phone", phone, 8000, 31, "2026-07-31", cash);
        var rows = new List<Guid>();
        foreach (var date in new[] { "2026-07-31", "2026-08-31", "2026-09-30", "2026-10-31" }) rows.Add(await app.Payment(cash, phone, date, 8000));

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { schedule = OccurrenceKit.MonthlyOn(15) }));
        Assert.Equal("2026-08-15", (await app.Item(bill)).Str("startDate"));
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { schedule = OccurrenceKit.MonthlyOn(31) }));

        var links = new List<string?>();
        foreach (var row in rows) links.Add(await app.LinkOf(cash, row));
        Assert.Equal(["2026-07-31", "2026-08-31", "2026-09-30", "2026-10-31"], links);
        Assert.Equal("2026-07-31", (await app.Item(bill)).Str("startDate"));
        Assert.Equal("2026-11-30", (await app.Item(bill)).Str("nextDue"));
    }

    [Fact]
    public async Task A_weekday_change_through_the_form_keeps_payments_before_the_new_start_as_history()
    {
        using var app = new FixedDateApp("2026-12-01");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-09-01");
        var cleaning = await app.Category("Cleaning");
        var bill = (await app.CreateScheduled(new
        {
            kind = "bill", name = "Cleaning", amountCents = 8000, categoryId = cleaning, accountId = cash, startDate = "2026-10-05",
            schedule = OccurrenceKit.EveryWeeks("2026-10-05", 1),
        })).Id();
        var late = await app.Payment(cash, cleaning, "2026-11-23", 8000);
        var last = await app.Payment(cash, cleaning, "2026-11-30", 8000);
        // Each on its own Monday (the window alone would put the first on the oldest gap).
        await app.StoreLink(late, bill, "2026-11-23");
        await app.StoreLink(last, bill, "2026-11-30");

        // The web form sends a weekly item's start as its anchor: Wednesdays from 2 December.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { startDate = "2026-12-02", schedule = OccurrenceKit.EveryWeeks("2026-12-02", 1) }));

        Assert.Equal("2026-11-23", await app.LinkOf(cash, late));
        Assert.Equal("2026-11-30", await app.LinkOf(cash, last));
        Assert.Equal("2026-12-02", (await app.Item(bill)).Str("nextDue"));
    }

    [Fact]
    public async Task A_weekly_bill_re_anchored_to_another_weekday_keeps_every_payment()
    {
        using var app = new FixedDateApp("2026-12-01");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-10-01");
        var cleaning = await app.Category("Cleaning");
        var bill = (await app.CreateScheduled(new
        {
            kind = "bill", name = "Cleaning", amountCents = 8000, categoryId = cleaning, accountId = cash, startDate = "2026-11-02",
            schedule = OccurrenceKit.EveryWeeks("2026-11-02", 1),
        })).Id();
        var mondays = new[] { "2026-11-02", "2026-11-09", "2026-11-16", "2026-11-23", "2026-11-30" };
        var rows = new List<Guid>();
        foreach (var monday in mondays) rows.Add(await app.Payment(cash, cleaning, monday, 8000));
        var settledBefore = await app.SettledCount(bill);

        // Wednesdays from 4 November.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { schedule = OccurrenceKit.EveryWeeks("2026-11-04", 1) }));

        var links = new List<string?>();
        foreach (var row in rows) links.Add(await app.LinkOf(cash, row));
        Assert.Equal(["2026-11-04", "2026-11-11", "2026-11-18", "2026-11-25", "2026-12-02"], links);
        Assert.Equal(settledBefore, await app.SettledCount(bill));
        Assert.Equal("2026-12-09", (await app.Item(bill)).Str("nextDue"));
        // December's Wednesdays are the 2nd (settled), 9th, 16th, 23rd and 30th.
        Assert.Equal(32000, (await app.Month("2026-12")).Figures(cleaning).Cents("neededCents"));
    }

    [Fact]
    public async Task A_fortnightly_bill_moved_by_a_week_keeps_every_payment()
    {
        using var app = new FixedDateApp("2026-12-01");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-09-01");
        var cleaning = await app.Category("Cleaning");
        var bill = (await app.CreateScheduled(new
        {
            kind = "bill", name = "Cleaning", amountCents = 8000, categoryId = cleaning, accountId = cash, startDate = "2026-10-05",
            schedule = OccurrenceKit.EveryWeeks("2026-10-05", 2),
        })).Id();
        var rows = new List<Guid>();
        foreach (var date in new[] { "2026-10-05", "2026-10-19", "2026-11-02", "2026-11-16", "2026-11-30" })
            rows.Add(await app.Payment(cash, cleaning, date, 8000));
        var settledBefore = await app.SettledCount(bill);

        // Exactly half a period: the new anchor is after the old one, so every payment moves a week later, and the start
        // date with them.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { schedule = OccurrenceKit.EveryWeeks("2026-10-12", 2) }));

        var links = new List<string?>();
        foreach (var row in rows) links.Add(await app.LinkOf(cash, row));
        Assert.Equal(["2026-10-12", "2026-10-26", "2026-11-09", "2026-11-23", "2026-12-07"], links);
        Assert.Equal(settledBefore, await app.SettledCount(bill));
        Assert.Equal("2026-10-12", (await app.Item(bill)).Str("startDate"));
        Assert.Equal("2026-12-21", (await app.Item(bill)).Str("nextDue"));
        Assert.Equal(8000, (await app.Month("2026-12")).Figures(cleaning).Cents("neededCents"));
    }
}
