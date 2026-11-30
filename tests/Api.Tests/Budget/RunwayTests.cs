using System.Text.Json;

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

    private static List<JsonElement> Cells(JsonElement row) => row.GetProperty("cells").EnumerateArray().ToList();

    private static JsonElement RowOf(JsonElement runway, Guid id) =>
        runway.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("categoryId").GetGuid() == id);

    [Fact]
    public async Task A_category_with_line_items_has_a_row_whose_cells_add_up_its_line_items_at_every_scale()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var group = await app.Api.CreateGroup("Home");
        var household = await app.Api.CreateCategory(group, "Household");
        var cleaning = await app.Api.CreateCategory(group, "Cleaning", parentId: household);
        var internet = await app.Api.CreateCategory(group, "Internet", parentId: household);
        var spare = await app.Api.CreateCategory(group, "Spare", parentId: household);
        await app.SetNeed(cleaning, "weekly", 10000);
        await app.MonthlyBill("Internet", internet, 8900, 18, "2026-12-01", cash);
        await app.Allocate("2026-11", cleaning, 80000);

        foreach (var scale in new[] { "week", "fortnight", "month", "year" })
        {
            var runway = await app.Api.Get($"/api/budget/2026-11/runway?scale={scale}");
            var parent = RowOf(runway, household);
            Assert.True(parent.GetProperty("isParent").GetBoolean());
            Assert.Equal("Household", parent.Str("name"));
            Assert.Equal(80000, parent.Cents("availableCents"));
            var items = new[] { Cells(RowOf(runway, cleaning)), Cells(RowOf(runway, internet)) };
            var cells = Cells(parent);
            Assert.Equal(runway.GetProperty("periods").GetArrayLength(), cells.Count);
            for (var i = 0; i < cells.Count; i++)
            {
                Assert.Equal(items.Sum(c => c[i].Cents("neededCents")), cells[i].Cents("neededCents"));
                Assert.Equal(items.Any(c => c[i].GetProperty("hasBill").GetBoolean()), cells[i].GetProperty("hasBill").GetBoolean());
            }
            // A line item with no need has no row, and adds nothing.
            Assert.DoesNotContain(runway.GetProperty("rows").EnumerateArray(), r => r.GetProperty("categoryId").GetGuid() == spare);
            Assert.False(RowOf(runway, cleaning).GetProperty("isParent").GetBoolean());
        }

        var weeks = await app.Api.Get("/api/budget/2026-11/runway?scale=week");
        var ids = weeks.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("categoryId").GetGuid()).ToList();
        Assert.Equal([household, cleaning, internet], ids);
        // Cleaning is covered for all eight weeks. Internet (nothing set aside) is short from its bill in week three,
        // so it is not covered through any later week either, and nor is the parent.
        Assert.All(Cells(RowOf(weeks, cleaning)), c => Assert.True(c.GetProperty("funded").GetBoolean()));
        Assert.Equal([true, true, false, false, false, false, false, false], Cells(RowOf(weeks, internet)).Select(c => c.GetProperty("funded").GetBoolean()));
        Assert.Equal([true, true, false, false, false, false, false, false], Cells(RowOf(weeks, household)).Select(c => c.GetProperty("funded").GetBoolean()));
        Assert.Equal([10000L, 10000, 18900, 10000, 10000, 10000, 10000, 18900], Cells(RowOf(weeks, household)).Select(c => c.Cents("neededCents")));
    }

    [Fact]
    public async Task A_parent_is_not_funded_in_any_period_after_a_line_item_falls_short_even_when_nothing_is_needed_then()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var group = await app.Api.CreateGroup("Home");
        var connections = await app.Api.CreateCategory(group, "Connections");
        var water = await app.Api.CreateCategory(group, "Water", parentId: connections);
        var internet = await app.Api.CreateCategory(group, "Internet", parentId: connections);
        await app.CreateScheduled(new
        {
            kind = "bill", name = "Water", amountCents = 5000, categoryId = water, accountId = cash, startDate = "2026-12-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 2, everyN = 3, anchor = "2026-12-01" },
        });
        await app.MonthlyBill("Internet", internet, 8900, 18, "2026-12-01", cash);
        await app.Allocate("2026-11", water, 5000);

        var weeks = await app.Api.Get("/api/budget/2026-11/runway?scale=week");

        // Water (2 December) is covered; Internet (18 December, week three) is not. Weeks four to seven need nothing
        // from either line item, but Internet is still short through them.
        Assert.Equal([5000L, 0, 8900, 0, 0, 0, 0, 8900], Cells(RowOf(weeks, connections)).Select(c => c.Cents("neededCents")));
        Assert.Equal([true, true, false, false, false, false, false, false], Cells(RowOf(weeks, connections)).Select(c => c.GetProperty("funded").GetBoolean()));
    }

    [Fact]
    public async Task A_pay_received_early_is_not_counted_again_in_the_period_holding_today()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-11-01");
        var jordan = (await app.CreateScheduled(new
        {
            kind = "pay", name = "Jordan", amountCents = 245000, accountId = cash, startDate = "2026-11-01",
            schedule = new { pattern = "everyNWeeks", anchor = "2026-12-03", everyN = 2 },
        })).Id();
        // The 3 December pay arrived on 29 November.
        var early = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-29", amountCents = 245000, isIncome = true, payeeName = "Jordan" });
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{early.Id()}", new { scheduledItemId = jordan, scheduledDate = "2026-12-03" }));

        var weeks = (await app.Api.Get("/api/budget/2026-11/runway?scale=week")).GetProperty("periods").EnumerateArray().ToList();
        Assert.Empty(weeks[0].GetProperty("pays").EnumerateArray());
        Assert.Equal(0, weeks[0].Cents("payCents"));
        Assert.Equal(245000, weeks[2].Cents("payCents"));
        Assert.Equal("Jordan", weeks[2].GetProperty("pays")[0].Str("name"));

        // By month: November's 5th and 19th fall before the pay received; December's 3rd was received early, so only
        // the 17th and 31st are still to come; January is untouched.
        var months = (await app.Api.Get("/api/budget/2026-11/runway?scale=month")).GetProperty("periods").EnumerateArray().ToList();
        Assert.Equal(0, months[0].Cents("payCents"));
        Assert.Equal(2 * 245000L, months[1].Cents("payCents"));
        Assert.Equal(2 * 245000L, months[1].GetProperty("pays")[0].Cents("amountCents"));
        Assert.Equal(2 * 245000L, months[2].Cents("payCents"));

        var strip = (await app.Month("2026-11")).GetProperty("comingUp").EnumerateArray().Select(e => e.Str("date")).ToList();
        Assert.Equal(["2026-12-17"], strip);
    }

    [Fact]
    public async Task Pays_with_the_same_name_and_first_date_are_ordered_by_their_id()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-11-01");
        var ids = new List<Guid>();
        for (var i = 0; i < 6; i++)
            ids.Add((await app.CreateScheduled(new
            {
                kind = "pay", name = "Sam", amountCents = 1000 + i, accountId = cash, startDate = "2026-11-01",
                schedule = new { pattern = "monthlyOnDay", dayOfMonth = 10 },
            })).Id());

        var weeks = (await app.Api.Get("/api/budget/2026-11/runway?scale=week")).GetProperty("periods").EnumerateArray().ToList();

        Assert.Equal(ids.Order(), weeks[1].GetProperty("pays").EnumerateArray().Select(p => p.GetProperty("scheduledItemId").GetGuid()));
    }

    [Fact]
    public async Task A_category_whose_line_items_have_no_need_or_are_hidden_has_no_row()
    {
        using var app = new FixedDateApp("2026-11-30");
        var group = await app.Api.CreateGroup("Fun");
        var hobbies = await app.Api.CreateCategory(group, "Hobbies");
        await app.Api.CreateCategory(group, "Paint", parentId: hobbies);
        var music = await app.Api.CreateCategory(group, "Music", parentId: hobbies);
        await app.SetNeed(music, "weekly", 2000);
        await app.Api.Ok(app.Api.Patch($"/api/categories/{music}", new { isHidden = true }));

        var runway = await app.Api.Get("/api/budget/2026-11/runway?scale=week");

        Assert.Empty(runway.GetProperty("rows").EnumerateArray());
    }

    [Fact]
    public async Task Each_period_names_the_pays_landing_in_it_with_their_amounts_and_payCents_is_their_total()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-11-01");
        var jordan = (await app.CreateScheduled(new
        {
            kind = "pay", name = "Jordan", amountCents = 245000, accountId = cash, startDate = "2026-11-01",
            schedule = new { pattern = "everyNWeeks", anchor = "2026-12-03", everyN = 2 },
        })).Id();
        var alex = (await app.CreateScheduled(new
        {
            kind = "pay", name = "Alex", amountCents = 790000, accountId = cash, startDate = "2026-11-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 18 },
        })).Id();

        var weeks = (await app.Api.Get("/api/budget/2026-11/runway?scale=week")).GetProperty("periods").EnumerateArray().ToList();
        static List<(string, long)> Pays(JsonElement p) =>
            p.GetProperty("pays").EnumerateArray().Select(x => (x.Str("name")!, x.Cents("amountCents"))).ToList();

        Assert.Equal([("Jordan", 245000L)], Pays(weeks[0]));
        Assert.Empty(Pays(weeks[1]));
        // 14 to 20 December: Jordan on the 17th, then Alex on the 18th.
        Assert.Equal([("Jordan", 245000L), ("Alex", 790000L)], Pays(weeks[2]));
        Assert.Equal(jordan, weeks[2].GetProperty("pays")[0].GetProperty("scheduledItemId").GetGuid());
        Assert.Equal(alex, weeks[2].GetProperty("pays")[1].GetProperty("scheduledItemId").GetGuid());
        Assert.All(weeks, p => Assert.Equal(p.GetProperty("pays").EnumerateArray().Sum(x => x.Cents("amountCents")), p.Cents("payCents")));

        var months = (await app.Api.Get("/api/budget/2026-11/runway?scale=month")).GetProperty("periods").EnumerateArray().ToList();
        // December: Jordan on the 3rd, 17th and 31st, Alex on the 18th.
        Assert.Equal([("Jordan", 3 * 245000L), ("Alex", 790000L)], Pays(months[1]));
        Assert.Equal(3 * 245000L + 790000, months[1].Cents("payCents"));
    }
}
