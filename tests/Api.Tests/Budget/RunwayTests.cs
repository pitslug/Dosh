namespace Budgeting.Api.Tests.Budget;

public class RunwayTests
{
    [Fact]
    public async Task Pay_on_last_Friday_plus_5_days_lands_on_2_and_30_December_2026()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-11-01");
        await app.CreateScheduled(new
        {
            kind = "pay", name = "Main pay", amountCents = 520000, accountId = cash, startDate = "2026-12-01",
            schedule = new { pattern = "monthlyNthWeekday", nth = "last", weekday = "friday", offsetDays = 5 },
        });

        var expected = await app.Expected(cash);
        Assert.Equal(["2026-12-02", "2026-12-30"], expected.EnumerateArray().Select(e => e.Str("date")));
        Assert.All(expected.EnumerateArray(), e => Assert.Equal(520000, e.Cents("amountCents")));
        Assert.All(expected.EnumerateArray(), e => Assert.Equal("pay", e.Str("kind")));

        var weeks = await app.Api.Get("/api/budget/2026-11/runway?scale=week");
        var periods = weeks.GetProperty("periods").EnumerateArray().ToList();
        Assert.Equal(8, periods.Count);
        Assert.Equal("2026-11-30", periods[0].Str("start"));
        Assert.Equal("30 Nov", periods[0].Str("label"));
        Assert.Equal([520000L, 0, 0, 0, 520000, 0, 0, 0], periods.Select(p => p.Cents("payCents")));

        var months = await app.Api.Get("/api/budget/2026-11/runway?scale=month");
        Assert.Equal(1040000, months.GetProperty("periods")[1].Cents("payCents"));
        Assert.Equal("Dec 2026", months.GetProperty("periods")[1].Str("label"));
        Assert.Equal(6, months.GetProperty("periods").GetArrayLength());
        Assert.Equal(12, (await app.Api.Get("/api/budget/2026-11/runway?scale=year")).GetProperty("periods").GetArrayLength());
    }

    [Fact]
    public async Task Runway_marks_each_period_funded_while_the_balance_covers_the_need_so_far_and_shows_bills()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var groceries = await app.Category("Groceries");
        var internet = await app.Category("Internet");
        await app.SetNeed(groceries, "weekly", 10000);
        await app.MonthlyBill("Internet", internet, 8900, 18, "2026-12-01", cash);
        await app.Allocate("2026-11", groceries, 25000);

        var runway = await app.Api.Get("/api/budget/2026-11/runway?scale=week");

        var rows = runway.GetProperty("rows").EnumerateArray().ToList();
        var groceryRow = rows.Single(r => r.GetProperty("categoryId").GetGuid() == groceries);
        Assert.Equal(25000, groceryRow.Cents("availableCents"));
        var cells = groceryRow.GetProperty("cells").EnumerateArray().ToList();
        Assert.All(cells, c => Assert.Equal(10000, c.Cents("neededCents")));
        Assert.Equal([true, true, false, false, false, false, false, false], cells.Select(c => c.GetProperty("funded").GetBoolean()));

        var internetCells = rows.Single(r => r.GetProperty("categoryId").GetGuid() == internet).GetProperty("cells").EnumerateArray().ToList();
        // 18 December falls in the third week (14 to 20 December) and 18 January in the eighth.
        Assert.Equal([false, false, true, false, false, false, false, true], internetCells.Select(c => c.GetProperty("hasBill").GetBoolean()));
        Assert.Equal(8900, internetCells[2].Cents("neededCents"));
        Assert.False(internetCells[2].GetProperty("funded").GetBoolean());
        // Pool 1,000.00 (250.00 set aside + 750.00 unallocated) covers 8 whole weeks of groceries and two internet bills.
        Assert.Equal("2027-01-24", runway.Str("fundedUntil"));
    }
}
