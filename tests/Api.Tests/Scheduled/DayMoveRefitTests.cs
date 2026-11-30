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

        // Halfway between, every occurrence is a tie: the window takes each payment to the next new date.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { schedule = OccurrenceKit.EveryWeeks("2026-10-12", 2) }));

        var links = new List<string?>();
        foreach (var row in rows) links.Add(await app.LinkOf(cash, row));
        Assert.Equal(["2026-10-12", "2026-10-26", "2026-11-09", "2026-11-23", "2026-12-07"], links);
        Assert.Equal(settledBefore, await app.SettledCount(bill));
        Assert.Equal("2026-12-21", (await app.Item(bill)).Str("nextDue"));
        Assert.Equal(8000, (await app.Month("2026-12")).Figures(cleaning).Cents("neededCents"));
    }
}
