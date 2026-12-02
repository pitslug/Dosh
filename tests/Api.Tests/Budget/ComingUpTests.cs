using System.Text.Json;
using Budgeting.Api.Tests.Budgets;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// The budget month's <c>comingUp</c> list (SPEC 4.9): every occurrence of a pay or a need by a date from today to 21 days
/// ahead, judged by date only (nothing before today, nothing overdue), money in positive and money out negative. All
/// names are invented.
/// </summary>
public class ComingUpTests
{
    // A Monday; the window runs to 2026-12-21 inclusive.
    private const string Today = "2026-11-30";

    private static async Task<List<JsonElement>> ComingUp(TestApi api, string month = "2026-11") =>
        (await api.Get($"/api/budget/{month}")).GetProperty("comingUp").EnumerateArray().ToList();

    private static object Weekly(string anchor, int everyN = 1) => new { pattern = "everyNWeeks", anchor, everyN };

    [Fact]
    public async Task A_fortnightly_pay_landing_twice_in_the_window_is_listed_twice_and_a_weekly_bill_three_times()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-11-01");
        var bins = await app.Category("Bins");
        var pay = (await app.CreateScheduled(new
        {
            kind = "pay", name = "Jordan", amountCents = 245000, startDate = "2026-11-01", schedule = Weekly("2026-12-03", 2),
        })).Id();
        var bill = (await app.CreateScheduled(new
        {
            kind = "bill", name = "Bin hire", amountCents = 1500, categoryId = bins, startDate = "2026-12-01", schedule = Weekly("2026-12-02"),
        })).Id();

        var list = await ComingUp(app.Api);

        Assert.Equal(
            [("bill", "2026-12-02", -1500L), ("pay", "2026-12-03", 245000L), ("bill", "2026-12-09", -1500L), ("bill", "2026-12-16", -1500L), ("pay", "2026-12-17", 245000L)],
            list.Select(e => (e.Str("kind")!, e.Str("date")!, e.Cents("amountCents"))));
        var payEntry = list.First(e => e.Str("kind") == "pay");
        Assert.Equal(pay, payEntry.GetProperty("scheduledItemId").GetGuid());
        Assert.Equal("Jordan", payEntry.Str("name"));
        Assert.Equal(JsonValueKind.Null, payEntry.GetProperty("categoryId").ValueKind);
        var billEntry = list.First(e => e.Str("kind") == "bill");
        Assert.Equal(bill, billEntry.GetProperty("scheduledItemId").GetGuid());
        Assert.Equal(bins, billEntry.GetProperty("categoryId").GetGuid());
        // A bill is its category's need, so it is named after the category, not the bill.
        Assert.Equal("Bins", billEntry.Str("name"));
        // Nothing has been assigned to Bins, so none of its dates is covered; a pay is never covered or not.
        Assert.All(list, e => Assert.False(e.TryGetProperty("overdueCount", out _)));
        Assert.All(list.Where(e => e.Str("kind") == "pay"), e => Assert.Equal(JsonValueKind.Null, e.GetProperty("covered").ValueKind));
        Assert.All(list.Where(e => e.Str("kind") == "bill"), e => Assert.False(e.GetProperty("covered").GetBoolean()));
    }

    [Fact]
    public async Task A_need_stays_on_the_strip_until_its_date_has_passed_paid_early_or_not_and_nothing_before_today_is_listed()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 500000, asAt: "2026-09-01");
        var power = await app.Category("Power");
        var water = await app.Category("Water");
        await app.MonthlyBill("Power", power, 12000, 20, "2026-10-01");
        await app.MonthlyBill("Water", water, 9000, 5, "2026-12-01");
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-10-20", amountCents = -12000, categoryId = power });
        // Water's 5 December is paid early and December's 90.00 is assigned: it is still listed, and covered.
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-28", amountCents = -9000, categoryId = water });
        await app.Allocate("2026-12", water, 9000);

        var list = await ComingUp(app.Api);

        // Power's 20 November has passed, paid or not; it is never listed as overdue.
        Assert.Equal([("Water", "2026-12-05", true), ("Power", "2026-12-20", false)],
            list.Select(e => (e.Str("name")!, e.Str("date")!, e.GetProperty("covered").GetBoolean())));
    }

    [Fact]
    public async Task Dates_before_today_are_never_listed_however_long_nothing_has_been_spent()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 500000, asAt: "2026-08-01");
        var gas = await app.Category("Gas");
        await app.MonthlyBill("Evergas", gas, 16000, 20, "2026-09-01");

        var list = await ComingUp(app.Api);

        Assert.Equal([("Gas", "2026-12-20", -16000L)], list.Select(e => (e.Str("name")!, e.Str("date")!, e.Cents("amountCents"))));
    }

    [Fact]
    public async Task A_weekly_need_two_years_old_lists_only_its_dates_from_today_and_pays_land_one_entry_each()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 500000, asAt: "2024-11-01");
        var cleaning = await app.Category("Cleaning");
        // Weekly on Mondays from 2 December 2024: 104 Mondays before today (30 November 2026, itself a Monday).
        await app.CreateScheduled(new
        {
            kind = "bill", name = "Cleaner", amountCents = 5000, categoryId = cleaning, startDate = "2024-12-01", schedule = Weekly("2024-12-02"),
        });
        await app.CreateScheduled(new
        {
            kind = "pay", name = "Jordan", amountCents = 100000, startDate = "2024-12-01", schedule = Weekly("2024-12-03"),
        });

        var list = await ComingUp(app.Api);

        // Weekly on Mondays from 2 December 2024: today (30 November 2026) is a Monday and the first date listed.
        Assert.Equal(["2026-11-30", "2026-12-07", "2026-12-14", "2026-12-21"], list.Where(e => e.Str("kind") == "bill").Select(e => e.Str("date")));
        Assert.All(list.Where(e => e.Str("kind") == "bill"), e => Assert.Equal(-5000L, e.Cents("amountCents")));
        Assert.Equal(["2026-12-01", "2026-12-08", "2026-12-15"], list.Where(e => e.Str("kind") == "pay").Select(e => e.Str("date")));
    }

    [Fact]
    public async Task An_inactive_item_an_occurrence_before_the_start_date_and_a_bill_in_a_hidden_category_are_left_out()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-11-01");
        var cleaning = await app.Category("Cleaning");
        var magazines = await app.Category("Magazines");
        await app.CreateScheduled(new
        {
            kind = "pay", name = "Old job", amountCents = 100000, startDate = "2026-11-01", schedule = Weekly("2026-12-01"), isActive = false,
        });
        // Weekly from 1 December, but it starts on the 8th: the 1st is never owed, so it is not overdue either.
        await app.CreateScheduled(new
        {
            kind = "bill", name = "Cleaner", amountCents = 8000, categoryId = cleaning, startDate = "2026-12-08", schedule = Weekly("2026-12-01"),
        });
        await app.MonthlyBill("Magazine", magazines, 1200, 10, "2026-11-01");
        await app.Api.Ok(app.Api.Patch($"/api/categories/{magazines}", new { isHidden = true }));

        var list = await ComingUp(app.Api);

        Assert.Equal([("Cleaning", "2026-12-08"), ("Cleaning", "2026-12-15")], list.Select(e => (e.Str("name")!, e.Str("date")!)));
    }

    [Fact]
    public async Task The_window_includes_its_last_day_twenty_one_days_ahead_but_not_the_day_after()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-11-01");
        await app.MonthlyBill("Rates", await app.Category("Rates"), 50000, 21, "2026-12-01");
        await app.MonthlyBill("Gym", await app.Category("Gym"), 6000, 22, "2026-12-01");

        var list = await ComingUp(app.Api);

        Assert.Equal([("Rates", "2026-12-21")], list.Select(e => (e.Str("name")!, e.Str("date")!)));
    }

    [Fact]
    public async Task Entries_on_the_same_day_are_ordered_by_name_and_the_list_is_about_today_whatever_month_is_viewed()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-11-01");
        await app.MonthlyBill("Zoo pass", await app.Category("Zoo"), 3000, 10, "2026-12-01");
        await app.CreateScheduled(new
        {
            kind = "pay", name = "Alex", amountCents = 790000, startDate = "2026-11-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 10 },
        });
        await app.MonthlyBill("Aquarium", await app.Category("Aquarium"), 2000, 10, "2026-12-01");

        var expected = new[] { ("Alex", 790000L), ("Aquarium", -2000L), ("Zoo", -3000L) };
        Assert.Equal(expected, (await ComingUp(app.Api)).Select(e => (e.Str("name")!, e.Cents("amountCents"))));
        Assert.Equal(expected, (await ComingUp(app.Api, "2027-03")).Select(e => (e.Str("name")!, e.Cents("amountCents"))));
    }

    [Fact]
    public async Task A_pay_comes_before_a_bill_of_the_same_name_on_the_same_day()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-11-01");
        // Eight bills on categories named Rent, created first: without the rule the pay would sit wherever its id fell. A person
        // cannot give two categories one name (SPEC 4.9), so the twins are stored directly, as a budget from before the rule
        // or an import may hold them.
        var group = await app.Api.CreateGroup("Rents");
        var rents = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToList();
        await app.WithDbAsync(async db =>
        {
            foreach (var id in rents) db.Add(new Budgeting.Api.Categories.Category { Id = id, GroupId = group, Name = "Rent" });
            await db.SaveChangesAsync();
        });
        for (var i = 0; i < 8; i++)
            await app.MonthlyBill($"Rent bill {i}", rents[i], 180000, 10, "2026-12-01");
        await app.CreateScheduled(new
        {
            kind = "pay", name = "Rent", amountCents = 50000, startDate = "2026-11-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 10 },
        });

        var list = await ComingUp(app.Api);
        Assert.Equal(9, list.Count);
        Assert.All(list, e => Assert.Equal("Rent", e.Str("name")));
        Assert.Equal(["pay", .. Enumerable.Repeat("bill", 8)], list.Select(e => e.Str("kind")));
    }

    [Fact]
    public async Task Entries_alike_in_date_name_and_kind_are_ordered_by_their_item_id()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-11-01");
        var ids = new List<Guid>();
        for (var i = 0; i < 6; i++)
            ids.Add((await app.CreateScheduled(new
            {
                kind = "pay", name = "Sam", amountCents = 1000 + i, startDate = "2026-11-01",
                schedule = new { pattern = "monthlyOnDay", dayOfMonth = 10 },
            })).Id());

        Assert.Equal(ids.Order(), (await ComingUp(app.Api)).Select(e => e.GetProperty("scheduledItemId").GetGuid()));
    }

    [Fact]
    public async Task Nothing_from_another_budget_is_listed()
    {
        using var app = new FixedDateApp(Today);
        var second = app.Api.ForBudget(await BudgetKit.CreateBudgetAsync(app.Api.Client, "Second"));
        var otherCash = await second.CreateAccount("Other everyday", asAt: "2026-11-01");
        await second.Ok(second.Post("/api/scheduled-items", new
        {
            kind = "pay", name = "Other pay", amountCents = 100000, startDate = "2026-11-01", schedule = Weekly("2026-12-01"),
        }));
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-11-01");
        await app.MonthlyBill("Phone", await app.Category("Phone"), 4500, 12, "2026-12-01");

        Assert.Equal(["Phone"], (await ComingUp(app.Api)).Select(e => e.Str("name")));
        Assert.Equal(3, (await ComingUp(second)).Count);
    }
}
