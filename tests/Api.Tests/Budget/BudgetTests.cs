using System.Net;
using System.Text.Json;

namespace Budgeting.Api.Tests.Budget;

/// <summary>The budget month (SPEC 4.6) through the API, using the owner's scenario. All figures are invented.</summary>
public class BudgetTests
{
    [Fact]
    public async Task Weekly_need_of_400_counts_Fridays_needing_1600_in_December_2026_and_2000_in_January_2027()
    {
        using var app = new FixedDateApp("2026-11-30");
        await app.Api.Ok(app.Api.Put("/api/settings", new { weekCountWeekday = "friday" }));
        var groceries = await app.Category("Groceries");
        await app.SetNeed(groceries, "weekly", 40000);

        var december = await app.Month("2026-12");
        var january = await app.Month("2027-01");

        Assert.Equal(160000, december.Figures(groceries).Cents("neededCents"));
        Assert.Equal(160000, december.Figures(groceries).Cents("monthNeededCents"));
        Assert.Equal(4, december.GetProperty("weeksInMonth").GetInt32());
        Assert.Equal("friday", december.Str("weekCountWeekday"));
        Assert.Equal(200000, january.Figures(groceries).Cents("neededCents"));
        Assert.Equal(5, january.GetProperty("weeksInMonth").GetInt32());
        // Top up is the default mode, and the category tree reports it.
        var tree = await app.Api.Get("/api/categories");
        var need = tree.EnumerateArray().SelectMany(g => g.GetProperty("categories").EnumerateArray()).Single(c => c.Id() == groceries).GetProperty("need");
        Assert.Equal("topUp", need.Str("mode"));
        Assert.Equal(JsonValueKind.Null, need.GetProperty("scheduledItemId").ValueKind);
    }

    [Fact]
    public async Task Plan_figure_of_a_400_weekly_need_at_the_month_scale_is_1733_33()
    {
        using var app = new FixedDateApp("2026-11-30");
        var groceries = await app.Category("Groceries");
        await app.SetNeed(groceries, "weekly", 40000);

        var month = await app.Month("2026-12", "?scale=month&mode=plan");

        Assert.Equal(173333, month.Figures(groceries).Cents("planCents"));
        Assert.Equal("plan", month.Str("mode"));
        Assert.Equal(173333, month.Cents("planCostsCents"));
        Assert.Equal(160000, month.Figures(groceries).Cents("monthNeededCents"));
        // The week is not a read scale (owner, 21 December 2026): funding the week adds a week's worth, counting the Fridays
        // in the week holding 1 December.
        Assert.Equal(40000, (await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-period", new { categoryId = groceries, scale = "week" }))).Cents("allocatedCents"));
    }

    [Theory]
    [InlineData("topUp", 150000)]
    [InlineData("setAside", 160000)]
    public async Task Weekly_need_tops_up_or_sets_aside_depending_on_its_mode(string mode, long expected)
    {
        // 400.00 a week, December 2026 has four Fridays, 100.00 carried in from November.
        using var app = new FixedDateApp("2026-12-02");
        await app.Api.CreateAccount("Everyday", openingCents: 500000, asAt: "2026-11-01");
        var groceries = await app.Category("Groceries");
        await app.Api.Ok(app.Api.Put($"/api/categories/{groceries}/need", new { kind = "weekly", amountCents = 40000, mode }));
        await app.Allocate("2026-11", groceries, 10000);

        var december = await app.Month("2026-12");
        var figures = december.Figures(groceries);
        Assert.Equal(expected, figures.Cents("neededCents"));
        Assert.Equal(expected, figures.Cents("monthNeededCents"));
        Assert.Equal(expected, figures.Cents("underfundedCents"));
        Assert.Equal(mode, december.CategoryIn(groceries).GetProperty("need").Str("mode"));

        var funded = await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-underfunded", new { }));
        Assert.Equal(expected, funded.Cents("allocatedCents"));
        Assert.Equal(0, funded.GetProperty("month").Figures(groceries).Cents("underfundedCents"));
    }

    [Fact]
    public async Task Top_up_need_with_more_carried_in_than_the_month_needs_nothing()
    {
        using var app = new FixedDateApp("2026-12-02");
        await app.Api.CreateAccount("Everyday", openingCents: 500000, asAt: "2026-11-01");
        var groceries = await app.Category("Groceries");
        await app.SetNeed(groceries, "weekly", 40000);
        await app.Allocate("2026-11", groceries, 200000);

        var figures = (await app.Month("2026-12")).Figures(groceries);
        Assert.Equal(0, figures.Cents("neededCents"));
        Assert.Equal(0, figures.Cents("underfundedCents"));
        Assert.Equal("covered", figures.Str("status"));
    }

    // ---- A need by a date's month figure is fixed when the month begins (SPEC 2.2) ----

    private static async Task<long> MonthNeed(FixedDateApp app, string month, Guid category) =>
        (await app.Month(month)).Figures(category).Cents("monthNeededCents");

    [Fact]
    public async Task Six_monthly_need_paid_on_its_due_day_needs_190_that_month_before_and_after_and_190_the_next()
    {
        using var app = new FixedDateApp("2027-02-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 500000, asAt: "2026-09-01");
        var rates = await app.Category("Council rates");
        await app.CreateScheduled(new
        {
            kind = "bill", name = "Council rates", amountCents = 114000, categoryId = rates, startDate = "2026-09-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 15, everyN = 6, anchor = "2027-02-01" },
        });
        foreach (var month in new[] { "2026-09", "2026-10", "2026-11", "2026-12", "2027-01" }) await app.Allocate(month, rates, 19000);

        Assert.Equal(19000, await MonthNeed(app, "2027-02", rates));
        await app.Allocate("2027-02", rates, 19000);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2027-02-15", amountCents = -114000, categoryId = rates });

        Assert.Equal(19000, await MonthNeed(app, "2027-02", rates));
        Assert.Equal(19000, await MonthNeed(app, "2027-03", rates));
    }

    [Fact]
    public async Task Need_paid_a_month_early_is_judged_by_what_was_allocated_so_its_due_month_asks_the_cycles_last_share()
    {
        using var app = new FixedDateApp("2027-05-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 500000, asAt: "2027-04-01");
        var insurance = await app.Category("Insurance");
        await app.CreateScheduled(new
        {
            kind = "bill", name = "Insurance", amountCents = 60000, categoryId = insurance, startDate = "2027-06-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 20, everyN = 6, anchor = "2027-06-01" },
        });
        await app.Allocate("2027-04", insurance, 40000);

        // The cycle runs January to June; 400.00 allocated in April leaves 200.00 over May and June.
        Assert.Equal(10000, await MonthNeed(app, "2027-05", insurance));
        await app.Allocate("2027-05", insurance, 10000);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2027-05-28", amountCents = -60000, categoryId = insurance });

        Assert.Equal(10000, await MonthNeed(app, "2027-05", insurance));
        // June: 600.00 less the 500.00 allocated this cycle. The early payment plays no part.
        Assert.Equal(10000, await MonthNeed(app, "2027-06", insurance));
    }

    [Fact]
    public async Task A_month_asks_only_for_its_own_date_never_for_earlier_ones_left_unpaid()
    {
        using var app = new FixedDateApp("2026-11-20");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-09-01");
        var phone = await app.Category("Phone");
        await app.MonthlyBill("Phone plan", phone, 8000, 14, "2026-09-14");

        Assert.Equal(8000, await MonthNeed(app, "2026-11", phone));
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-18", amountCents = -8000, categoryId = phone });

        Assert.Equal(8000, await MonthNeed(app, "2026-11", phone));
    }

    [Fact]
    public async Task Fortnightly_bill_in_a_three_occurrence_month_needs_three_payments_before_and_after_one_is_paid()
    {
        using var app = new FixedDateApp("2026-10-20");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-10-01");
        var cleaner = await app.Category("Cleaner");
        await app.CreateScheduled(new
        {
            kind = "bill", name = "Cleaner", amountCents = 10000, categoryId = cleaner, startDate = "2026-10-01",
            schedule = new { pattern = "everyNWeeks", anchor = "2026-10-01", everyN = 2 },
        });

        Assert.Equal(30000, await MonthNeed(app, "2026-10", cleaner));
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-10-02", amountCents = -10000, categoryId = cleaner });

        Assert.Equal(30000, await MonthNeed(app, "2026-10", cleaner));
    }

    [Fact]
    public async Task Week_and_fortnight_scales_spread_a_monthly_need_and_a_bill_across_the_months_weeks()
    {
        // December 2026 has four Fridays. 400.00 a month and a 400.00 bill fully due on 14 December.
        using var app = new FixedDateApp("2026-12-02");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var phone = await app.Category("Phone");
        var power = await app.Category("Power");
        await app.SetNeed(phone, "monthly", 40000);
        await app.MonthlyBill("Power", power, 40000, 14, "2026-12-14");

        Assert.Equal(40000, (await app.Month("2026-12")).Figures(power).Cents("monthNeededCents"));
        // Neither the week (owner, 21 December 2026) nor the fortnight (3 December 2026) is a read scale: funding the period
        // says what it adds. A quarter of each in December's first week, then the fortnight's second week.
        // January 2027 has five Fridays: 80.00 a week (pressed first, so nothing carries in from December).
        Assert.Equal(8000, (await app.Api.Ok(app.Api.Post("/api/budget/2027-01/fund-period", new { categoryId = phone, scale = "week" }))).Cents("allocatedCents"));
        Assert.Equal(10000, (await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-period", new { categoryId = phone, scale = "week" }))).Cents("allocatedCents"));
        Assert.Equal(10000, (await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-period", new { categoryId = power, scale = "week" }))).Cents("allocatedCents"));
        Assert.Equal(10000, (await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-period", new { categoryId = phone, scale = "fortnight" }))).Cents("allocatedCents"));
        Assert.Equal(10000, (await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-period", new { categoryId = power, scale = "fortnight" }))).Cents("allocatedCents"));
    }

    [Fact]
    public async Task Budget_with_no_needs_has_no_funded_ahead_figure()
    {
        using var app = new FixedDateApp("2026-11-30");
        await app.Api.CreateAccount("Everyday", openingCents: 500000, asAt: "2026-11-01");
        await app.Category("Groceries");

        Assert.Equal(JsonValueKind.Null, (await app.Month("2026-11")).GetProperty("fundedAhead").ValueKind);
    }

    [Fact]
    public async Task Six_monthly_bill_of_1140_from_empty_needs_190_a_month_and_190_in_the_due_month()
    {
        using var app = new FixedDateApp("2026-11-30");
        await app.Api.CreateAccount("Everyday", openingCents: 200000, asAt: "2026-11-01");
        var rates = await app.Category("Council rates");
        await app.CreateScheduled(new
        {
            kind = "bill", name = "Council rates", amountCents = 114000, categoryId = rates, startDate = "2026-12-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 15, everyN = 6, anchor = "2027-05-15" },
        });

        var december = await app.Month("2026-12");
        Assert.Equal(19000, december.Figures(rates).Cents("neededCents"));
        Assert.Equal("2027-05-15", december.CategoryIn(rates).GetProperty("bill").Str("dueDate"));
        Assert.Equal("bill", december.CategoryIn(rates).GetProperty("need").Str("kind"));

        foreach (var month in new[] { "2026-12", "2027-01", "2027-02", "2027-03", "2027-04" })
            await app.Allocate(month, rates, 19000);

        var may = await app.Month("2027-05");
        Assert.Equal(19000, may.Figures(rates).Cents("neededCents"));
        Assert.Equal(19000, may.Figures(rates).Cents("underfundedCents"));
    }

    [Fact]
    public async Task Card_spending_from_a_funded_category_moves_into_the_cards_payment_category()
    {
        using var app = new FixedDateApp("2026-11-30");
        await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var card = await app.Api.CreateAccount("Rewards card", group: "credit", asAt: "2026-11-01");
        var paymentCategory = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        var eatingOut = await app.Category("Eating out");
        await app.Allocate("2026-11", eatingOut, 10000);

        await app.Api.CreateTransaction(new { accountId = card, date = "2026-11-10", amountCents = -4000, payeeName = "Noodle Bar", categoryId = eatingOut });

        var month = await app.Month("2026-11");
        Assert.Equal(6000, month.Figures(eatingOut).Cents("availableCents"));
        Assert.Equal(-4000, month.Figures(eatingOut).Cents("activityCents"));
        Assert.Equal(4000, month.Figures(paymentCategory).Cents("availableCents"));
        Assert.Equal("cardPayment", month.CategoryIn(paymentCategory).Str("kind"));
    }

    [Fact]
    public async Task Fund_underfunded_goes_in_list_order_and_stops_at_zero_with_the_last_category_partly_funded()
    {
        using var app = new FixedDateApp("2026-11-30");
        await app.Api.CreateAccount("Everyday", openingCents: 50000, asAt: "2026-11-01");
        var first = await app.Category("First");
        var second = await app.Category("Second");
        var third = await app.Category("Third");
        var fourth = await app.Category("Fourth");
        foreach (var c in new[] { first, second, third, fourth }) await app.SetNeed(c, "monthly", 20000);

        var result = await app.Api.Ok(app.Api.Post("/api/budget/2026-11/fund-underfunded", new { }));

        Assert.Equal(50000, result.Cents("allocatedCents"));
        var funded = result.GetProperty("funded").EnumerateArray().Select(f => (f.GetProperty("categoryId").GetGuid(), f.Cents("amountCents"))).ToList();
        Assert.Equal([(first, 20000L), (second, 20000L), (third, 10000L)], funded);
        var month = result.GetProperty("month");
        Assert.Equal(0, month.Cents("unallocatedCents"));
        Assert.Equal(10000, month.Figures(third).Cents("underfundedCents"));
        Assert.Equal("short", month.Figures(third).Str("status"));
        Assert.Equal("covered", month.Figures(first).Str("status"));
        Assert.Equal(0, month.Figures(fourth).Cents("allocatedCents"));

        // With nothing left, a second press funds nothing and Unallocated stays at zero.
        var again = await app.Api.Ok(app.Api.Post("/api/budget/2026-11/fund-underfunded", new { }));
        Assert.Equal(0, again.Cents("allocatedCents"));
        Assert.Equal(0, again.GetProperty("month").Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Fund_underfunded_with_category_ids_funds_only_those()
    {
        using var app = new FixedDateApp("2026-11-30");
        await app.Api.CreateAccount("Everyday", openingCents: 50000, asAt: "2026-11-01");
        var first = await app.Category("First");
        var second = await app.Category("Second");
        await app.SetNeed(first, "monthly", 20000);
        await app.SetNeed(second, "monthly", 20000);

        var result = await app.Api.Ok(app.Api.Post("/api/budget/2026-11/fund-underfunded?scale=month", new { categoryIds = new[] { second } }));

        Assert.Equal(20000, result.Cents("allocatedCents"));
        Assert.Equal(second, Assert.Single(result.GetProperty("funded").EnumerateArray()).GetProperty("categoryId").GetGuid());
        Assert.Equal("month", result.GetProperty("month").Str("scale"));
        Assert.Equal(30000, result.GetProperty("month").Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Allocating_to_January_in_December_reduces_Decembers_Unallocated()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-12-01");
        var groceries = await app.Category("Groceries");

        var put = await app.Api.Ok(app.Api.Put("/api/budget/2027-01/categories/" + groceries, new { allocatedCents = 30000 }));

        Assert.Equal("2027-01", put.Str("month"));
        Assert.Equal(30000, put.Figures(groceries).Cents("allocatedCents"));
        var december = await app.Month("2026-12");
        Assert.Equal(70000, december.Cents("unallocatedCents"));
        Assert.Equal(30000, december.Cents("futureDrawCents"));
        Assert.Equal(100000, december.Cents("incomeCents"));
    }

    [Fact]
    public async Task Known_edge_a_payment_landing_after_its_cycle_leaves_its_money_counted_towards_the_next_month()
    {
        // SPEC 2.2, the known edge (top up): 80.00 monthly on the 14th, October funded but unpaid, paid 5 November.
        using var app = new FixedDateApp("2026-11-20");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-10-01");
        var phone = await app.Category("Phone");
        await app.MonthlyBill("Phone plan", phone, 8000, 14, "2026-10-14");
        await app.Allocate("2026-10", phone, 8000);
        // November began with October's 80.00 carried in, so it asks nothing; asserted as it behaves.
        Assert.Equal(0, await MonthNeed(app, "2026-11", phone));

        var paid = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = -8000, payeeName = "Phone Co", categoryId = phone });

        Assert.False(paid.TryGetProperty("expectedAmountCents", out _));
        var october = await app.Month("2026-10");
        Assert.Equal(8000, october.Figures(phone).Cents("neededCents"));
        Assert.Equal("covered", october.Figures(phone).Str("status"));
        var november = await app.Month("2026-11");
        var figures = november.Figures(phone);
        Assert.Equal(0, figures.Cents("neededCents"));
        Assert.Equal(0, figures.Cents("underfundedCents"));
        Assert.Equal("covered", figures.Str("status"));
        var bill = november.CategoryIn(phone).GetProperty("bill");
        Assert.False(bill.TryGetProperty("paidThrough", out _));
        // Today's month: none of November's dates is still to come, so "Due" is its date, 14 November.
        Assert.Equal("2026-11-14", bill.Str("dueDate"));
        Assert.Equal("2026-12-14", bill.Str("nextDue"));
        Assert.Equal((8000L, 8000L, 8000L, 1, 1), (bill.Cents("amountCents"), bill.Cents("targetCents"), bill.Cents("assignedCents"),
            bill.GetProperty("monthsLeft").GetInt32(), bill.GetProperty("dueCount").GetInt32()));
    }

    [Fact]
    public async Task Imported_uncategorised_cash_outflow_is_overspending_in_the_Uncategorised_bucket_until_categorised()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var result = await app.Api.Ingest(cash, new { importId = "u:1", date = "2026-11-15", amountCents = -2500, payeeName = "Mystery Shop" });
        var id = result.GetProperty("results")[0].GetProperty("transactionId").GetGuid();

        var before = await app.Month("2026-11");
        Assert.Equal(-2500, before.Cents("uncategorisedCents"));
        Assert.Equal(2500, before.Cents("cashOverspentCents"));
        Assert.Equal(97500, (await app.Month("2026-12")).Cents("unallocatedCents"));

        var household = await app.Category("Household");
        await app.Allocate("2026-11", household, 2500);
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{id}", new { categoryId = household }));

        var after = await app.Month("2026-11");
        Assert.Equal(0, after.Cents("uncategorisedCents"));
        Assert.Equal(0, after.Cents("cashOverspentCents"));
        Assert.Equal(0, after.Figures(household).Cents("availableCents"));
        Assert.Equal(97500, after.Cents("unallocatedCents"));
        Assert.Equal(97500, (await app.Month("2026-12")).Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Allocation_goes_to_leaves_and_payment_categories_but_not_a_category_with_line_items()
    {
        using var app = new FixedDateApp("2026-11-30");
        await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var card = await app.Api.CreateAccount("Rewards card", group: "credit", asAt: "2026-11-01");
        var paymentCategory = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        var group = await app.Api.CreateGroup("Bills");
        var utilities = await app.Api.CreateCategory(group, "Utilities");
        var power = await app.Api.CreateCategory(group, "Power", utilities);

        await TestApi.Problem(await app.Api.Put($"/api/budget/2026-11/categories/{utilities}", new { allocatedCents = 100 }), HttpStatusCode.Conflict);
        await TestApi.Problem(await app.Api.Put($"/api/budget/2026-11/categories/{Guid.NewGuid()}", new { allocatedCents = 100 }), HttpStatusCode.NotFound);
        await app.Allocate("2026-11", paymentCategory, 1500);
        await app.Allocate("2026-11", power, 4000);

        var month = await app.Month("2026-11");
        Assert.Equal(1500, month.Figures(paymentCategory).Cents("allocatedCents"));
        // A category that holds line items shows the sum of its items.
        Assert.Equal(4000, month.Figures(utilities).Cents("allocatedCents"));
        var bills = month.GetProperty("groups").EnumerateArray().Single(g => g.Id() == group);
        Assert.Equal(4000, bills.GetProperty("totals").Cents("availableCents"));

        // Setting it again replaces, and zero removes it.
        await app.Allocate("2026-11", power, 0);
        Assert.Equal(0, (await app.Month("2026-11")).Figures(power).Cents("allocatedCents"));
    }

    [Fact]
    public async Task Bad_month_scale_or_mode_is_refused()
    {
        using var app = new FixedDateApp("2026-11-30");
        await TestApi.Problem(await app.Api.GetResponse("/api/budget/2026-13"), HttpStatusCode.BadRequest);
        await TestApi.Problem(await app.Api.GetResponse("/api/budget/2026-11?scale=day"), HttpStatusCode.BadRequest);
        await TestApi.Problem(await app.Api.GetResponse("/api/budget/2026-11?mode=later"), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_budget_read_and_the_writes_that_answer_with_it_take_only_the_month_scale()
    {
        // Owner, 3 December 2026: the table is the month. The week, kept for the Runway's Plan read, went with it (21 December 2026).
        using var app = new FixedDateApp("2026-11-30");
        await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var food = await app.Category("Food");
        const string words = "scale must be month.";
        foreach (var scale in new[] { "week", "Week", "fortnight", "year", "Year" })
        {
            Assert.Equal(words, await TestApi.Problem(await app.Api.GetResponse($"/api/budget/2026-11?scale={scale}"), HttpStatusCode.BadRequest));
            Assert.Equal(words, await TestApi.Problem(await app.Api.Put($"/api/budget/2026-11/categories/{food}?scale={scale}", new { allocatedCents = 100 }), HttpStatusCode.BadRequest));
            Assert.Equal(words, await TestApi.Problem(await app.Api.Post($"/api/budget/2026-11/fund-underfunded?scale={scale}", new { }), HttpStatusCode.BadRequest));
            Assert.Equal(words, await TestApi.Problem(await app.Api.Post($"/api/budget/2026-11/moves?scale={scale}", new { fromCategoryId = food, amountCents = 100 }), HttpStatusCode.BadRequest));
        }
        // Refused before anything was saved.
        Assert.Equal(0, (await app.Month("2026-11")).Figures(food).Cents("allocatedCents"));
        Assert.Equal("month", (await app.Month("2026-11", "?scale=MONTH")).Str("scale"));
    }

    [Fact]
    public async Task Budget_months_outside_1900_to_2999_are_refused_before_anything_is_saved()
    {
        using var app = new FixedDateApp("2026-11-30");
        var groceries = await app.Category("Groceries");

        foreach (var month in new[] { "9999-12", "3000-01", "1899-12", "0001-01" })
        {
            await TestApi.Problem(await app.Api.GetResponse($"/api/budget/{month}"), HttpStatusCode.BadRequest);
            await TestApi.Problem(await app.Api.GetResponse($"/api/budget/{month}/runway"), HttpStatusCode.BadRequest);
            await TestApi.Problem(await app.Api.Put($"/api/budget/{month}/categories/{groceries}", new { allocatedCents = 100 }), HttpStatusCode.BadRequest);
            await TestApi.Problem(await app.Api.Post($"/api/budget/{month}/fund-underfunded", new { }), HttpStatusCode.BadRequest);
        }

        await app.WithDbAsync(async db => Assert.Empty(await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(db.Set<Budgeting.Api.Categories.Allocation>())));
        Assert.Equal("2999-12", (await app.Month("2999-12")).Str("month"));
        Assert.Equal("1900-01", (await app.Month("1900-01")).Str("month"));
    }


    [Fact]
    public async Task Funded_ahead_and_funded_weeks_count_whole_weeks_from_this_Monday()
    {
        // Monday 30 November 2026. 250.00 set aside for a 100.00 weekly need covers two whole weeks.
        using var app = new FixedDateApp("2026-11-30");
        await app.Api.CreateAccount("Everyday", openingCents: 25000, asAt: "2026-11-01");
        var groceries = await app.Category("Groceries");
        await app.SetNeed(groceries, "weekly", 10000);
        await app.Allocate("2026-11", groceries, 25000);

        var month = await app.Month("2026-11");

        Assert.Equal(2, month.Figures(groceries).GetProperty("fundedWeeks").GetInt32());
        Assert.Equal(2, month.GetProperty("fundedAhead").GetProperty("weeks").GetInt32());
        Assert.Equal("2026-12-13", month.GetProperty("fundedAhead").Str("until"));
    }

    [Fact]
    public async Task Pays_and_plan_pay_come_from_active_pay_schedules()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-11-01");
        await app.CreateScheduled(new
        {
            kind = "pay", name = "Main pay", amountCents = 520000, startDate = "2026-12-01",
            schedule = new { pattern = "monthlyNthWeekday", nth = "last", weekday = "friday", offsetDays = 5 },
        });
        await app.CreateScheduled(new
        {
            kind = "pay", name = "Second pay", amountCents = 260000, startDate = "2026-12-04",
            schedule = new { pattern = "everyNWeeks", anchor = "2026-12-04", everyN = 2 },
        });

        var month = await app.Month("2026-12", "?mode=plan");

        // 5,200.00 x 12 / 12 = 5,200.00 and 2,600.00 x 26 / 12 = 5,633.33.
        Assert.Equal(1083333, month.Cents("planPayCents"));
        var pays = month.GetProperty("pays").EnumerateArray().ToList();
        Assert.Equal(["2026-12-02", "2026-12-04"], pays.Select(p => p.Str("nextDate")));
        var toPay = month.GetProperty("weeksToPay");
        Assert.Equal("Main pay", toPay.Str("name"));
        Assert.Equal("2026-12-02", toPay.Str("date"));
        Assert.Equal(0, toPay.GetProperty("weeks").GetInt32());
    }

    [Fact]
    public async Task Latest_spending_in_a_category_is_newest_first_and_limited()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var groceries = await app.Category("Groceries");
        var other = await app.Category("Other");
        foreach (var day in new[] { 3, 9, 6 })
            await app.Api.CreateTransaction(new { accountId = cash, date = $"2026-11-{day:00}", amountCents = -100 * day, payeeName = "Grocer", categoryId = groceries });
        await app.Api.CreateTransaction(new
        {
            accountId = cash, date = "2026-11-12", amountCents = -3000, payeeName = "Big Store",
            splits = new object[] { new { categoryId = groceries, amountCents = -2000 }, new { categoryId = other, amountCents = -1000 } },
        });

        var latest = await app.Api.Get($"/api/categories/{groceries}/transactions?limit=3");

        Assert.Equal(["2026-11-12", "2026-11-09", "2026-11-06"], latest.EnumerateArray().Select(t => t.Str("date")));
        Assert.Equal(-2000, latest[0].Cents("amountCents"));
        Assert.Equal("Big Store", latest[0].Str("payeeName"));
        Assert.Equal(cash, latest[0].GetProperty("accountId").GetGuid());
        Assert.Equal(4, (await app.Api.Get($"/api/categories/{groceries}/transactions")).GetArrayLength());
    }
}
