using System.Text.Json;
using System.Text.Json.Nodes;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// docs/SPEC.md 4.15 end to end: a need by a date is judged by what was assigned towards it in its cycle, never by
/// spending, and a pay is an estimate for the cash projection only. Each test has its own database and fixed today.
/// All names and amounts are invented.
/// </summary>
public class NeedsByDateTests
{
    private static object Monthly(int day) => new { pattern = "monthlyOnDay", dayOfMonth = day };
    private static object Quarterly19th() => new { pattern = "monthlyOnDay", dayOfMonth = 19, everyN = 3, anchor = "2027-01-01" };

    private static async Task<Guid> Need(FixedDateApp app, Guid category, long cents, string startDate, object schedule, string mode = "topUp") =>
        (await app.CreateScheduled(new { kind = "bill", name = "Need", amountCents = cents, categoryId = category, startDate, schedule, mode })).Id();

    private static async Task<JsonElement> Bill(FixedDateApp app, string month, Guid category) =>
        (await app.Month(month)).CategoryIn(category).GetProperty("bill");

    // ---- Worked example 1: Netflix ----

    [Theory]
    [InlineData("2026-12-02", 0)]
    [InlineData("2026-12-14", 13)]
    [InlineData("2026-12-16", 17)]
    [InlineData("2026-12-31", 13)]
    [InlineData("2026-12-31", 17)]
    [InlineData("2026-12-31", 0)]
    public async Task Netflix_28_by_the_15th_with_28_allocated_needs_28_is_not_underfunded_and_is_covered_whenever_it_is_paid(string today, int payDay)
    {
        using var app = new FixedDateApp(today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var netflix = await app.Category("Streaming");
        await Need(app, netflix, 2800, "2026-11-15", Monthly(15));
        await app.Allocate("2026-12", netflix, 2800);
        if (payDay > 0)
            await app.Api.CreateTransaction(new { accountId = cash, date = $"2026-12-{payDay:00}", amountCents = -2800, categoryId = netflix });

        var figures = (await app.Month("2026-12")).Figures(netflix);
        Assert.Equal((2800L, 0L, "covered"), (figures.Cents("monthNeededCents"), figures.Cents("underfundedCents"), figures.Str("status")));
    }

    [Fact]
    public async Task Netflix_shows_7_a_week_and_funding_its_fortnight_adds_14_until_it_is_allocated_and_0_after()
    {
        // The read is at the month only (owner, 3 and 21 December 2026); the week and the fortnight are what fund a period adds.
        using var app = new FixedDateApp("2026-12-02");
        await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var netflix = await app.Category("Streaming");
        await Need(app, netflix, 2800, "2026-11-15", Monthly(15));
        var fortnight = await app.Category("Streaming fortnight");
        await Need(app, fortnight, 2800, "2026-11-15", Monthly(15));

        Assert.Equal(1400, (await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-period", new { categoryId = fortnight, scale = "fortnight" }))).Cents("allocatedCents"));
        Assert.Equal(700, (await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-period", new { categoryId = netflix, scale = "week" }))).Cents("allocatedCents"));
        await app.Allocate("2026-12", netflix, 2800);
        Assert.Equal(0, (await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-period", new { categoryId = netflix, scale = "week" }))).Cents("allocatedCents"));
        Assert.Equal(0, (await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-period", new { categoryId = netflix, scale = "fortnight" }))).Cents("allocatedCents"));
        Assert.Equal(2800, (await app.Month("2026-12")).Figures(netflix).Cents("monthNeededCents"));
    }

    [Fact]
    public async Task Netflix_paid_early_on_the_13th_keeps_the_runway_week_of_the_15th_funded_by_what_was_assigned()
    {
        using var app = new FixedDateApp("2026-12-14");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var netflix = await app.Category("Streaming");
        await Need(app, netflix, 2800, "2026-11-15", Monthly(15));
        await app.Allocate("2026-12", netflix, 2800);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-13", amountCents = -2800, categoryId = netflix });

        var row = (await app.Api.Get("/api/budget/2026-12/runway?scale=week")).GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("categoryId").GetGuid() == netflix);
        Assert.Equal(0, row.Cents("availableCents"));
        var week = row.GetProperty("cells")[0];
        Assert.Equal((2800L, true, true), (week.Cents("neededCents"), week.GetProperty("funded").GetBoolean(), week.GetProperty("hasBill").GetBoolean()));
    }

    // ---- Worked example 2: quarterly ----

    [Theory]
    [InlineData("2026-12-29", "2026-12-28")]
    [InlineData("2027-01-20", "2027-01-19")]
    public async Task Quarterly_420_with_140_in_November_and_December_asks_140_in_January_before_and_after_it_is_paid(string today, string paidOn)
    {
        using var app = new FixedDateApp(today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 200000, asAt: "2026-11-01");
        var power = await app.Category("Power");
        await Need(app, power, 42000, "2026-10-19", Quarterly19th());
        await app.Allocate("2026-11", power, 14000);
        await app.Allocate("2026-12", power, 14000);

        Assert.Equal(14000, (await app.Month("2027-01")).Figures(power).Cents("monthNeededCents"));
        await app.Api.CreateTransaction(new { accountId = cash, date = paidOn, amountCents = -42000, categoryId = power });

        Assert.Equal(14000, (await app.Month("2027-01")).Figures(power).Cents("monthNeededCents"));
        if (paidOn == "2026-12-28")
            Assert.Equal(14000, (await app.Month("2026-12")).Figures(power).Cents("cashOverspentCents"));
    }

    [Fact]
    public async Task A_quarterly_payment_made_late_before_the_half_way_date_is_asked_for_again_in_the_months_left()
    {
        // docs/SPEC.md 2.2, "The half-way date" (owner, 21 December 2026): 420.00 due 19 October and 19 January (half-way date
        // 4 December), top up. October's 420.00 allocated and carried into November, then paid late on 3 November.
        using var app = new FixedDateApp("2026-11-03");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 200000, asAt: "2026-10-01");
        var power = await app.Category("Power");
        await Need(app, power, 42000, "2026-10-19", Quarterly19th());
        await app.Allocate("2026-10", power, 42000);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-03", amountCents = -42000, categoryId = power });

        // November's figure was fixed when it began (420.00 on the line); December asks for it again over two months.
        Assert.Equal(0, (await app.Month("2026-11")).Figures(power).Cents("monthNeededCents"));
        Assert.Equal(42000, (await Bill(app, "2026-11", power)).Cents("assignedCents"));
        Assert.Equal(21000, (await app.Month("2026-12")).Figures(power).Cents("monthNeededCents"));
        Assert.Equal(0, (await Bill(app, "2026-12", power)).Cents("assignedCents"));
    }

    [Fact]
    public async Task Quarterly_with_280_allocated_in_December_instead_asks_nothing_in_January()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 200000, asAt: "2026-11-01");
        var power = await app.Category("Power");
        await Need(app, power, 42000, "2026-10-19", Quarterly19th());
        await app.Allocate("2026-11", power, 14000);
        await app.Allocate("2026-12", power, 28000);

        Assert.Equal(0, (await app.Month("2027-01")).Figures(power).Cents("monthNeededCents"));
    }

    // ---- Worked example 3: untouched money ----

    [Theory]
    [InlineData("topUp", 0)]
    [InlineData("setAside", 2800)]
    public async Task Last_months_28_left_untouched_means_top_up_asks_nothing_and_set_aside_asks_28(string mode, long expected)
    {
        using var app = new FixedDateApp("2026-12-02");
        await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var netflix = await app.Category("Streaming");
        await Need(app, netflix, 2800, "2026-11-15", Monthly(15), mode);
        await app.Allocate("2026-11", netflix, 2800);

        Assert.Equal(expected, (await app.Month("2026-12")).Figures(netflix).Cents("monthNeededCents"));
    }

    // ---- Worked example 5: the rates ----

    [Fact]
    public async Task Rates_added_part_way_through_a_cycle_ask_380_in_December_January_and_February()
    {
        using var app = new FixedDateApp("2026-12-01");
        await app.Api.CreateAccount("Everyday", openingCents: 500000, asAt: "2026-09-01");
        var rates = await app.Category("Council rates");
        await Need(app, rates, 114000, "2027-02-15", new { pattern = "monthlyOnDay", dayOfMonth = 15, everyN = 6, anchor = "2027-02-01" });

        Assert.Equal(38000, (await app.Month("2026-12")).Figures(rates).Cents("monthNeededCents"));
        await app.Allocate("2026-12", rates, 38000);
        Assert.Equal(38000, (await app.Month("2027-01")).Figures(rates).Cents("monthNeededCents"));
        await app.Allocate("2027-01", rates, 38000);
        Assert.Equal(38000, (await app.Month("2027-02")).Figures(rates).Cents("monthNeededCents"));
        // The explain panel: 760.00 of 1,140.00 assigned towards 15 February once February's share is in, 1 month left.
        await app.Allocate("2027-02", rates, 38000);
        var bill = await Bill(app, "2027-02", rates);
        Assert.Equal(("2027-02-15", 114000L, 114000L, 1), (bill.Str("dueDate"), bill.Cents("targetCents"), bill.Cents("assignedCents"), bill.GetProperty("monthsLeft").GetInt32()));
    }

    [Fact]
    public async Task A_yearly_need_viewed_in_the_twelfth_month_of_its_cycle_reads_every_allocation_since_the_cycle_began()
    {
        using var app = new FixedDateApp("2027-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 2000000, asAt: "2026-12-01");
        var rego = await app.Category("Car registration");
        await Need(app, rego, 120000, "2026-12-19", new { pattern = "monthlyOnDay", dayOfMonth = 19, everyN = 12, anchor = "2026-12-01" });
        for (var m = 1; m <= 11; m++) await app.Allocate($"2027-{m:00}", rego, 10000);

        // The cycle is January to December 2027, so the engine run reaches back eleven months before the month viewed.
        var december = await app.Month("2027-12");
        Assert.Equal(10000, december.Figures(rego).Cents("monthNeededCents"));
        Assert.Equal(110000, december.CategoryIn(rego).GetProperty("bill").Cents("assignedCents"));
    }

    // ---- The explain panel's fields ----

    [Fact]
    public async Task A_January_row_viewed_in_December_describes_Januarys_cycle_and_counts_Januarys_own_allocation()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 200000, asAt: "2026-11-01");
        var power = await app.Category("Power");
        await Need(app, power, 42000, "2026-10-19", Quarterly19th());
        await app.Allocate("2026-11", power, 14000);
        await app.Allocate("2026-12", power, 14000);

        var december = await Bill(app, "2026-12", power);
        Assert.Equal(("2027-01-19", 1, 42000L, 28000L, 2), (december.Str("dueDate"), december.GetProperty("dueCount").GetInt32(),
            december.Cents("targetCents"), december.Cents("assignedCents"), december.GetProperty("monthsLeft").GetInt32()));
        Assert.Equal("2027-01-19", december.Str("nextDue"));

        await app.Allocate("2027-01", power, 14000);
        var january = await Bill(app, "2027-01", power);
        Assert.Equal(("2027-01-19", 1, 42000L, 42000L, 1), (january.Str("dueDate"), january.GetProperty("dueCount").GetInt32(),
            january.Cents("targetCents"), january.Cents("assignedCents"), january.GetProperty("monthsLeft").GetInt32()));
        Assert.False(january.TryGetProperty("paidThrough", out _));
        Assert.False((await app.Month("2027-01")).CategoryIn(power).TryGetProperty("dueDate", out _));
    }

    [Fact]
    public async Task A_fortnightly_need_in_todays_month_has_two_dates_and_shows_the_first_still_to_come()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 500000, asAt: "2026-11-01");
        var rent = await app.Category("Rent");
        await Need(app, rent, 150000, "2026-12-04", new { pattern = "everyNWeeks", anchor = "2026-12-04", everyN = 2 });

        var bill = await Bill(app, "2026-12", rent);
        Assert.Equal(("2026-12-18", 2, 300000L), (bill.Str("dueDate"), bill.GetProperty("dueCount").GetInt32(), bill.Cents("targetCents")));
    }

    [Fact]
    public async Task A_month_before_the_first_cycle_has_no_cycle_fields()
    {
        using var app = new FixedDateApp("2026-07-01");
        await app.Api.CreateAccount("Everyday", openingCents: 500000, asAt: "2026-07-01");
        var rates = await app.Category("Council rates");
        await Need(app, rates, 114000, "2027-02-15", new { pattern = "monthlyOnDay", dayOfMonth = 15, everyN = 6, anchor = "2027-02-01" });

        var bill = await Bill(app, "2026-07", rates);
        foreach (var field in new[] { "dueDate", "dueCount", "targetCents", "assignedCents", "monthsLeft" })
            Assert.Equal(JsonValueKind.Null, bill.GetProperty(field).ValueKind);
        Assert.Equal("2027-02-15", bill.Str("nextDue"));
    }

    [Fact]
    public async Task Allocating_to_a_month_leaves_its_Needed_unchanged_and_raises_what_the_panel_says_was_assigned()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 200000, asAt: "2026-11-01");
        var power = await app.Category("Power");
        await Need(app, power, 42000, "2026-10-19", Quarterly19th());
        await app.Allocate("2026-11", power, 14000);
        var before = await app.Month("2026-12");

        await app.Allocate("2026-12", power, 10000);

        var after = await app.Month("2026-12");
        Assert.Equal(before.Figures(power).Cents("monthNeededCents"), after.Figures(power).Cents("monthNeededCents"));
        Assert.Equal(before.CategoryIn(power).GetProperty("bill").Cents("assignedCents") + 10000, after.CategoryIn(power).GetProperty("bill").Cents("assignedCents"));
    }

    // ---- The coming-up strip's covered mark ----

    [Fact]
    public async Task The_strip_marks_a_need_covered_by_what_was_assigned_and_leaves_one_with_nothing_assigned_uncovered()
    {
        using var app = new FixedDateApp("2026-12-02");
        await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var netflix = await app.Category("Streaming");
        var gym = await app.Category("Gym");
        await Need(app, netflix, 2800, "2026-11-15", Monthly(15));
        await Need(app, gym, 3000, "2026-11-20", Monthly(20));
        await app.Allocate("2026-12", netflix, 2800);

        var strip = (await app.Month("2026-12")).GetProperty("comingUp").EnumerateArray().ToList();
        Assert.Equal([("Streaming", "2026-12-15", true), ("Gym", "2026-12-20", false)],
            strip.Select(e => (e.Str("name")!, e.Str("date")!, e.GetProperty("covered").GetBoolean())));
    }

    [Fact]
    public async Task A_need_due_on_1_January_shows_covered_on_30_December_once_January_is_allocated_while_funded_ahead_and_the_runway_do_not_count_it()
    {
        using var app = new FixedDateApp("2026-12-30");
        await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var phone = await app.Category("Phone");
        await Need(app, phone, 2800, "2026-12-01", Monthly(1));
        await app.Allocate("2027-01", phone, 2800);

        var december = await app.Month("2026-12");
        var entry = december.GetProperty("comingUp").EnumerateArray().Single(e => e.Str("date") == "2027-01-01");
        Assert.True(entry.GetProperty("covered").GetBoolean());
        // Money held now is nil, so funded ahead and the Runway's week holding 1 January are not covered.
        Assert.Equal(0, december.Figures(phone).GetProperty("fundedWeeks").GetInt32());
        var cell = (await app.Api.Get("/api/budget/2026-12/runway?scale=week")).GetProperty("rows").EnumerateArray()
            .Single(r => r.GetProperty("categoryId").GetGuid() == phone).GetProperty("cells")[0];
        Assert.Equal((2800L, false), (cell.Cents("neededCents"), cell.GetProperty("funded").GetBoolean()));
    }

    [Fact]
    public async Task Each_strip_date_of_a_need_due_twice_a_month_is_judged_on_its_own_so_next_months_date_counts_next_months_allocation()
    {
        using var app = new FixedDateApp("2026-12-12");
        await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-11-01");
        var rent = await app.Category("Rent");
        await Need(app, rent, 150000, "2026-12-04", new { pattern = "everyNWeeks", anchor = "2026-12-04", everyN = 2 });
        await app.Allocate("2026-12", rent, 300000);
        await app.Allocate("2027-01", rent, 300000);

        var strip = (await app.Month("2026-12")).GetProperty("comingUp").EnumerateArray().Where(e => e.Str("name") == "Rent").ToList();
        Assert.Equal([("2026-12-18", true), ("2027-01-01", true)], strip.Select(e => (e.Str("date")!, e.GetProperty("covered").GetBoolean())));
    }

    // ---- Pay is an estimate ----

    [Fact]
    public async Task Adding_a_pay_changes_no_budget_figure_and_a_deposit_on_its_date_changes_them_as_it_would_with_no_pay()
    {
        using var app = new FixedDateApp("2026-12-02");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var groceries = await app.Category("Groceries");
        await app.SetNeed(groceries, "weekly", 15000);
        await app.Allocate("2026-12", groceries, 30000);
        var noPay = await FiguresAsync(app);

        var pay = (await app.CreateScheduled(new { kind = "pay", name = "Pay, Alex", amountCents = 250000, startDate = "2026-12-03", schedule = Monthly(3) })).Id();
        Assert.Equal(noPay, await FiguresAsync(app));
        Assert.Single((await app.Month("2026-12")).GetProperty("pays").EnumerateArray());

        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-03", amountCents = 250000, isIncome = true, payeeName = "Pay, Alex" });
        var withPay = await FiguresAsync(app);
        await app.Api.Ok(app.Api.Delete($"/api/scheduled-items/{pay}"));
        Assert.Equal(withPay, await FiguresAsync(app));
        Assert.NotEqual(noPay, withPay);
    }

    /// <summary>Every figure of two months that is not a pay figure: Unallocated, income, overspending, and every category's F.</summary>
    private static async Task<string> FiguresAsync(FixedDateApp app)
    {
        var text = new List<string>();
        foreach (var month in new[] { "2026-12", "2027-01" })
        {
            var node = JsonNode.Parse((await app.Month(month)).GetRawText())!.AsObject();
            foreach (var pay in new[] { "pays", "comingUp", "weeksToPay", "planPayCents" }) node.Remove(pay);
            // A pay's date may end the period Fund until next pay funds (owner, 6 December 2026); that offer is a pay figure,
            // and every other figure, the run it widens included, must stay exactly as it was.
            node["fund"]!.AsObject().Remove("untilPay");
            // Getting started ticks its pay step from the pay itself (docs/SPEC.md 4.38): a fact, not a figure.
            node["gettingStarted"]!.AsObject().Remove("pay");
            // The whole budget's plan (docs/SPEC.md 4.46): what you make and what is left are worked out from the pay itself.
            foreach (var line in new[] { "make", "leftOver" }) node["wholeBudget"]![line]!.AsObject().Remove("planCents");
            text.Add(node.ToJsonString());
        }
        return string.Join("\n", text);
    }

    // ---- Ingest touches no need ----

    [Fact]
    public async Task An_ingested_row_leaves_needs_and_every_figure_exactly_as_the_same_row_entered_by_hand()
    {
        using var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var byHand = await app.Category("Streaming by hand");
        var fed = await app.Category("Streaming fed");
        await Need(app, byHand, 2800, "2026-11-15", Monthly(15));
        await Need(app, fed, 2800, "2026-11-15", Monthly(15));
        var itemsBefore = (await app.Api.Get("/api/scheduled-items")).GetRawText();

        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-09", amountCents = -2800, categoryId = byHand });
        var result = await app.Api.Ingest(cash, new { importId = "feed:1", date = "2026-12-09", amountCents = -2800, payeeName = "Reelhouse" });
        var id = result.GetProperty("results")[0].GetProperty("transactionId").GetGuid();
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{id}", new { categoryId = fed }));

        Assert.Equal(itemsBefore, (await app.Api.Get("/api/scheduled-items")).GetRawText());
        foreach (var query in new[] { "", "?mode=plan" })
        {
            var month = await app.Month("2026-12", query);
            Assert.Equal(month.Figures(byHand).GetRawText(), month.Figures(fed).GetRawText());
            var a = month.CategoryIn(byHand).GetProperty("bill");
            var b = month.CategoryIn(fed).GetProperty("bill");
            foreach (var field in new[] { "nextDue", "dueDate", "dueCount", "targetCents", "assignedCents", "monthsLeft" })
                Assert.Equal(a.GetProperty(field).GetRawText(), b.GetProperty(field).GetRawText());
        }
        var strip = (await app.Month("2026-12")).GetProperty("comingUp").EnumerateArray().ToList();
        Assert.Equal(strip.Single(e => e.Str("name") == "Streaming by hand").GetProperty("covered").GetRawText(),
            strip.Single(e => e.Str("name") == "Streaming fed").GetProperty("covered").GetRawText());
    }
}
