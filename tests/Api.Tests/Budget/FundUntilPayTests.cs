using System.Net;
using System.Text.Json;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// Fund until next pay (owner, 6 December 2026; docs/SPEC.md 2.3 "Funding until the next pay", 4.6, 4.9): from today through
/// the day before the soonest pay strictly after today, every visible leaf is funded as "Fund this week" funds it, through
/// that date instead, in fund underfunded's order and from its kinds of purse. The read's <c>fund.untilPay</c> and the write
/// <c>POST /budget/{month}/fund-until-pay</c> share one plan. Friday weeks: December 2026 has four Fridays (4 to 25),
/// January 2027 five (1 to 29), February 2027 four (5 to 26). Every name and figure is invented.
/// </summary>
public class FundUntilPayTests
{
    private static Task<HttpResponseMessage> FundUntilPay(TestApi api, string month, object? body = null) =>
        api.Post($"/api/budget/{month}/fund-until-pay", body ?? new { });

    private static JsonElement UntilPay(JsonElement month) => month.GetProperty("fund").GetProperty("untilPay");

    private static List<(Guid, long)> Pairs(JsonElement list) =>
        list.EnumerateArray().Select(f => (f.GetProperty("categoryId").GetGuid(), f.Cents("amountCents"))).ToList();

    private static List<(Guid, string, long)> Parts(JsonElement list) =>
        list.EnumerateArray().Select(p => (p.GetProperty("categoryId").GetGuid(), p.Str("month")!, p.Cents("addCents"))).ToList();

    private static object Pay(string name, object schedule, string startDate = "2026-11-01", long amountCents = 300_000, bool isActive = true) =>
        new { kind = "pay", name, amountCents, startDate, schedule, isActive };

    private static object Weekly(string anchor, int everyN = 1) => new { pattern = "everyNWeeks", anchor, everyN };

    private static object MonthlyOn(int day, int everyN = 1, string? anchor = null) => new { pattern = "monthlyOnDay", dayOfMonth = day, everyN, anchor };

    private static async Task SetNeed(FixedDateApp app, Guid id, string kind, long amountCents, string mode = "topUp") =>
        await app.Api.Ok(app.Api.Put($"/api/categories/{id}/need", new { kind, amountCents, mode }));

    private static async Task<int> StepsAsync(FixedDateApp app)
    {
        var n = 0;
        await app.WithDbAsync(async db => n = await db.Set<Budgeting.Api.Undo.UndoStep>().CountAsync());
        return n;
    }

    // ---- The period ----

    [Fact]
    public async Task The_read_names_the_soonest_pay_and_funds_each_leaf_through_the_day_before_it_and_the_write_adds_exactly_that()
    {
        using var app = new FixedDateApp("2026-12-02");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var rent = await app.Category("Rent");
        var groceries = await app.Category("Groceries");
        await SetNeed(app, rent, "monthly", 80_000);
        await SetNeed(app, groceries, "weekly", 2_500);
        await app.CreateScheduled(Pay("Jordan", Weekly("2026-12-10", 2)));
        // A larger pay later on is not the one: the soonest pay is (weeksToPay keeps the largest).
        await app.CreateScheduled(Pay("Alex", MonthlyOn(28), amountCents: 900_000));

        var before = await app.Month("2026-12");
        var until = UntilPay(before);
        Assert.Equal(("Jordan", "2026-12-10", "2026-12-09"), (until.Str("payName"), until.Str("payDate"), until.Str("throughDate")));
        // Through Wednesday 9 December: one Friday's share of each month figure (800.00 / 4 and 25.00).
        Assert.Equal(22_500, until.Cents("totalCents"));
        Assert.Equal(22_500, until.Cents("fromUnallocatedCents"));
        Assert.Equal("Alex", before.GetProperty("weeksToPay").Str("name"));
        var steps = await StepsAsync(app);

        var answer = await app.Api.Ok(FundUntilPay(app.Api, "2026-12"));

        Assert.Equal(22_500, answer.Cents("allocatedCents"));
        Assert.Equal("2026-12-09", answer.Str("through"));
        Assert.Equal([(rent, 20_000L), (groceries, 2_500L)], Pairs(answer.GetProperty("funded")));
        Assert.Empty(answer.GetProperty("leftShort").EnumerateArray());
        Assert.Equal([(rent, "2026-12", 20_000L), (groceries, "2026-12", 2_500L)], Parts(answer.GetProperty("parts")));
        Assert.Equal(JsonValueKind.String, answer.GetProperty("undoStepId").ValueKind);
        Assert.Equal(steps + 1, await StepsAsync(app));
        var month = answer.GetProperty("month");
        Assert.Equal("month", month.Str("scale"));
        Assert.Equal(20_000, month.Figures(rent).Cents("allocatedCents"));
        Assert.Equal(0, UntilPay(month).Cents("totalCents"));

        // A second press adds nothing, saves nothing and records no step.
        var again = await app.Api.Ok(FundUntilPay(app.Api, "2026-12"));
        Assert.Equal(0, again.Cents("allocatedCents"));
        Assert.Equal(JsonValueKind.Null, again.GetProperty("undoStepId").ValueKind);
        Assert.Empty(again.GetProperty("parts").EnumerateArray());
        Assert.Equal(steps + 1, await StepsAsync(app));
    }

    [Fact]
    public async Task A_pay_dated_today_is_the_pay_being_shared_out_so_the_period_runs_to_the_one_after()
    {
        using var app = new FixedDateApp("2026-12-02");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var rent = await app.Category("Rent");
        await SetNeed(app, rent, "monthly", 80_000);
        await app.CreateScheduled(Pay("Jordan", Weekly("2026-12-02")));

        var until = UntilPay(await app.Month("2026-12"));

        // Wednesday 2 December is today; the next pay is Wednesday 9 December, so the period ends on the 8th.
        Assert.Equal(("2026-12-09", "2026-12-08"), (until.Str("payDate"), until.Str("throughDate")));
        Assert.Equal(20_000, until.Cents("totalCents"));
    }

    [Fact]
    public async Task Two_pays_on_the_soonest_day_are_named_by_name_case_ignored_and_a_pay_switched_off_or_not_yet_started_is_not_counted()
    {
        using var app = new FixedDateApp("2026-12-02");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        await app.CreateScheduled(Pay("Bravo", MonthlyOn(10)));
        await app.CreateScheduled(Pay("alpha", MonthlyOn(10)));
        await app.CreateScheduled(Pay("Old job", MonthlyOn(3), isActive: false));
        // Its schedule falls on the 4th, but nothing before its start date is expected.
        await app.CreateScheduled(Pay("New job", MonthlyOn(4), startDate: "2027-03-01"));

        var until = UntilPay(await app.Month("2026-12"));

        Assert.Equal(("alpha", "2026-12-10", "2026-12-09"), (until.Str("payName"), until.Str("payDate"), until.Str("throughDate")));
        // No category has a need: nothing to fund.
        Assert.Equal(0, until.Cents("totalCents"));
    }

    [Fact]
    public async Task A_monthly_pay_30_days_out_funds_into_next_month_with_no_data_there_and_a_second_press_adds_nothing()
    {
        // Sunday 6 December, paid on the 5th: through Monday 4 January, and nothing at all in January yet.
        using var app = new FixedDateApp("2026-12-06");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var groceries = await app.Category("Groceries");
        await SetNeed(app, groceries, "weekly", 2_500, "setAside");
        await app.CreateScheduled(Pay("Jordan", MonthlyOn(5)));

        var until = UntilPay(await app.Month("2026-12"));

        Assert.Equal(("2027-01-05", "2027-01-04"), (until.Str("payDate"), until.Str("throughDate")));
        // December in full (four Fridays) and January's first Friday.
        Assert.Equal(12_500, until.Cents("totalCents"));
        var answer = await app.Api.Ok(FundUntilPay(app.Api, "2026-12"));
        Assert.Equal([(groceries, "2026-12", 10_000L), (groceries, "2027-01", 2_500L)], Parts(answer.GetProperty("parts")));
        Assert.Equal([(groceries, 12_500L)], Pairs(answer.GetProperty("funded")));
        Assert.Equal(2_500, (await app.Month("2027-01")).Figures(groceries).Cents("allocatedCents"));
        Assert.Equal(0, (await app.Api.Ok(FundUntilPay(app.Api, "2026-12"))).Cents("allocatedCents"));
    }

    [Fact]
    public async Task A_quarterly_pay_funds_every_month_up_to_it()
    {
        using var app = new FixedDateApp("2026-12-06");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var power = await app.Category("Power");
        await SetNeed(app, power, "monthly", 8_000, "setAside");
        await app.CreateScheduled(Pay("Bonus", MonthlyOn(15, 3, "2027-02-15")));

        var until = UntilPay(await app.Month("2026-12"));

        Assert.Equal(("2027-02-15", "2027-02-14"), (until.Str("payDate"), until.Str("throughDate")));
        var answer = await app.Api.Ok(FundUntilPay(app.Api, "2026-12"));
        // December and January in full, then February's two Fridays to the 14th (80.00 in four shares of 20.00).
        Assert.Equal([(power, "2026-12", 8_000L), (power, "2027-01", 8_000L), (power, "2027-02", 4_000L)], Parts(answer.GetProperty("parts")));
        Assert.Equal(20_000, until.Cents("totalCents"));
    }

    [Fact]
    public async Task A_pay_that_starts_in_the_future_ends_the_period_on_the_day_before_its_first_date()
    {
        using var app = new FixedDateApp("2026-12-06");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var power = await app.Category("Power");
        await SetNeed(app, power, "monthly", 8_000, "setAside");
        await app.CreateScheduled(Pay("New job", Weekly("2027-01-20"), startDate: "2027-01-20"));

        var until = UntilPay(await app.Month("2026-12"));

        Assert.Equal(("2027-01-20", "2027-01-19"), (until.Str("payDate"), until.Str("throughDate")));
        // December's 80.00, and January's Fridays 1, 8 and 15 of five shares of 16.00.
        Assert.Equal(12_800, until.Cents("totalCents"));
    }

    private const string NoPay = "There is no pay in the next 12 months to fund until. Set one up in Income first.";

    [Fact]
    public async Task With_no_pay_set_up_there_is_nothing_to_offer_and_the_write_is_refused_with_its_code()
    {
        using var app = new FixedDateApp("2026-12-02");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var rent = await app.Category("Rent");
        await SetNeed(app, rent, "monthly", 80_000);
        var steps = await StepsAsync(app);

        Assert.Equal(JsonValueKind.Null, UntilPay(await app.Month("2026-12")).ValueKind);
        Assert.Equal(NoPay, await UndoApp.Refused(await FundUntilPay(app.Api, "2026-12"), HttpStatusCode.Conflict, "fund_until_pay_no_pay"));
        Assert.Equal(steps, await StepsAsync(app));
        Assert.Equal(0, (await app.Month("2026-12")).Figures(rent).Cents("allocatedCents"));
    }

    [Fact]
    public async Task A_pay_whose_period_ends_twelve_months_out_is_offered_and_one_ending_thirteen_months_out_is_no_next_pay()
    {
        // Today Sunday 6 December 2026. A pay first on 10 December 2027 ends the period on the 9th: December 2027 is 12
        // months on, so it is offered. One first on 10 January 2028 would end it in January 2028, 13 months on: no next pay.
        using var app = new FixedDateApp("2026-12-06");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var power = await app.Category("Power");
        await SetNeed(app, power, "monthly", 8_000, "setAside");
        await app.CreateScheduled(Pay("Later job", Weekly("2028-01-10"), startDate: "2028-01-10"));

        Assert.Equal(JsonValueKind.Null, UntilPay(await app.Month("2026-12")).ValueKind);
        Assert.Equal(NoPay, await UndoApp.Refused(await FundUntilPay(app.Api, "2026-12"), HttpStatusCode.Conflict, "fund_until_pay_no_pay"));

        await app.CreateScheduled(Pay("New job", Weekly("2027-12-10"), startDate: "2027-12-10"));
        var until = UntilPay(await app.Month("2026-12"));
        Assert.Equal(("New job", "2027-12-09"), (until.Str("payName"), until.Str("throughDate")));
        var answer = await app.Api.Ok(FundUntilPay(app.Api, "2026-12"));
        Assert.Equal("2027-12-09", answer.Str("through"));
        Assert.Equal(("2026-12", "2027-12"), (Parts(answer.GetProperty("parts"))[0].Item2, Parts(answer.GetProperty("parts"))[^1].Item2));
    }

    [Fact]
    public async Task A_pay_that_starts_in_the_last_year_the_app_holds_is_no_next_pay_and_the_read_and_write_answer_at_once()
    {
        using var app = new FixedDateApp("2026-12-06");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var power = await app.Category("Power");
        await SetNeed(app, power, "monthly", 8_000, "setAside");
        await app.CreateScheduled(Pay("Typo", Weekly("2999-06-10"), startDate: "2999-06-10"));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Assert.Equal(JsonValueKind.Null, UntilPay(await app.Month("2026-12")).ValueKind);
        Assert.Equal(NoPay, await UndoApp.Refused(await FundUntilPay(app.Api, "2026-12"), HttpStatusCode.Conflict, "fund_until_pay_no_pay"));
        // Generous for a slow runner; the unbounded period took seconds and then overflowed the stack.
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}");
    }

    [Fact]
    public async Task A_hidden_payment_category_adds_nothing_even_with_its_repayment_switched_on()
    {
        using var app = new FixedDateApp("2026-12-02");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var rent = await app.Category("Rent");
        await SetNeed(app, rent, "monthly", 80_000);
        // A loan with nothing owing, closed (which hides its payment category and switches its repayment off), then the
        // repayment switched back on by hand: it still asks for money, but the category is hidden.
        var loan = await app.Api.CreateAccount("Car loan", group: "loan", openingCents: 0, asAt: "2026-11-01",
            loan: new { rateBasisPoints = 550, repaymentCents = 40_000, frequency = "monthly", nextDue = "2026-12-08" });
        var repayment = (await app.Api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        await app.Api.Ok(app.Api.Post($"/api/accounts/{loan}/close", null));
        var bill = (await app.Api.Get("/api/scheduled-items")).EnumerateArray()
            .Single(i => i.Str("kind") == "bill" && i.GetProperty("categoryId").GetGuid() == repayment);
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill.Id()}", new { isActive = true }));
        await app.CreateScheduled(Pay("Jordan", Weekly("2026-12-10", 2)));
        var month = await app.Month("2026-12");
        Assert.True(month.CategoryIn(repayment).GetProperty("isHidden").GetBoolean());
        Assert.True(month.Figures(repayment).Cents("neededCents") > 0);

        Assert.Equal(20_000, UntilPay(month).Cents("totalCents"));
        var answer = await app.Api.Ok(FundUntilPay(app.Api, "2026-12", new { belowZero = true }));
        Assert.Equal([(rent, 20_000L)], Pairs(answer.GetProperty("funded")));
        Assert.Equal(0, (await app.Month("2026-12")).Figures(repayment).Cents("allocatedCents"));
    }

    [Fact]
    public async Task Only_in_todays_month_another_month_reads_null_and_the_write_is_refused_with_its_code()
    {
        using var app = new FixedDateApp("2026-12-02");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var rent = await app.Category("Rent");
        await SetNeed(app, rent, "monthly", 80_000);
        await app.CreateScheduled(Pay("Jordan", Weekly("2026-12-10", 2)));
        var steps = await StepsAsync(app);

        foreach (var month in new[] { "2026-11", "2027-01" })
        {
            Assert.Equal(JsonValueKind.Null, UntilPay(await app.Month(month)).ValueKind);
            Assert.Equal("Fund until next pay works only in this month. Go to this month to use it.",
                await UndoApp.Refused(await FundUntilPay(app.Api, month), HttpStatusCode.Conflict, "fund_until_pay_not_this_month"));
        }
        Assert.Equal(steps, await StepsAsync(app));
        Assert.Equal(0, (await app.Month("2027-01")).Figures(rent).Cents("allocatedCents"));
    }

    // ---- The money ----

    /// <summary>
    /// 1,000.00 in from 1 December; Holiday (no need) overspent by 300.00 in December, which comes off January's Unallocated.
    /// Rent (important, first in display order) needs 800.00 a month and Power (critical) 100.00, both set aside. Today Sunday
    /// 6 December, paid on the 5th: through 4 January.
    /// </summary>
    private static async Task<(FixedDateApp App, Guid Rent, Guid Power)> ShortPurseAsync()
    {
        var app = new FixedDateApp("2026-12-06");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-12-01");
        var rent = await app.Category("Rent");
        var power = await app.Category("Power");
        var holiday = await app.Category("Holiday");
        await SetNeed(app, rent, "monthly", 80_000, "setAside");
        await SetNeed(app, power, "monthly", 10_000, "setAside");
        await app.Api.Ok(app.Api.Patch($"/api/categories/{power}", new { priority = "critical" }));
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-03", amountCents = -30_000, categoryId = holiday });
        await app.CreateScheduled(Pay("Jordan", MonthlyOn(5)));
        return (app, rent, power);
    }

    [Fact]
    public async Task The_purse_is_the_lowest_Unallocated_through_the_last_month_reached_critical_first_and_each_category_earliest_month_first()
    {
        var (app, rent, power) = await ShortPurseAsync();
        using var _ = app;

        var before = await app.Month("2026-12");
        var until = UntilPay(before);
        // Power 100.00 + 20.00 (January's first Friday of five) and Rent 800.00 + 160.00.
        Assert.Equal(108_000, until.Cents("totalCents"));
        // January's Unallocated nets December's cash overspending, so the purse is 700.00, lower than fund underfunded's.
        Assert.Equal(70_000, until.Cents("fromUnallocatedCents"));
        Assert.Equal(90_000, before.GetProperty("fund").Cents("fromUnallocatedCents"));

        var answer = await app.Api.Ok(FundUntilPay(app.Api, "2026-12"));

        Assert.Equal(70_000, answer.Cents("allocatedCents"));
        Assert.Equal([(power, 12_000L), (rent, 58_000L)], Pairs(answer.GetProperty("funded")));
        Assert.Equal([(rent, 38_000L)], Pairs(answer.GetProperty("leftShort")));
        // Within Rent December is funded before January when the purse runs out partway.
        Assert.Equal([(power, "2026-12", 10_000L), (power, "2027-01", 2_000L), (rent, "2026-12", 58_000L)], Parts(answer.GetProperty("parts")));
        Assert.Equal(0, (await app.Month("2027-01")).Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Below_zero_funds_everything_and_a_category_choice_and_below_zero_together_are_refused()
    {
        var (app, rent, power) = await ShortPurseAsync();
        using var _ = app;

        Assert.Equal("Choose a category to fund from or below zero, not both.",
            await TestApi.Problem(await FundUntilPay(app.Api, "2026-12", new { belowZero = true, fromCategoryId = rent }), HttpStatusCode.BadRequest));
        var answer = await app.Api.Ok(FundUntilPay(app.Api, "2026-12", new { belowZero = true }));

        Assert.Equal(108_000, answer.Cents("allocatedCents"));
        Assert.Equal([(power, 12_000L), (rent, 96_000L)], Pairs(answer.GetProperty("funded")));
        Assert.Empty(answer.GetProperty("leftShort").EnumerateArray());
        Assert.Equal(-38_000, (await app.Month("2027-01")).Cents("unallocatedCents"));
    }

    [Fact]
    public async Task From_a_category_takes_its_spare_lowers_it_in_the_viewed_month_only_and_the_moves_list_names_it()
    {
        using var app = new FixedDateApp("2026-12-06");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var savings = await app.Category("Savings");
        var power = await app.Category("Power");
        await SetNeed(app, power, "monthly", 10_000, "setAside");
        await app.Allocate("2026-12", savings, 15_000);
        await app.CreateScheduled(Pay("Jordan", MonthlyOn(5)));
        var unallocated = (await app.Month("2026-12")).Cents("unallocatedCents");

        var answer = await app.Api.Ok(FundUntilPay(app.Api, "2026-12", new { fromCategoryId = savings }));

        Assert.Equal(12_000, answer.Cents("allocatedCents"));
        Assert.Equal([(power, "2026-12", 10_000L), (power, "2027-01", 2_000L)], Parts(answer.GetProperty("parts")));
        var month = answer.GetProperty("month");
        Assert.Equal(3_000, month.Figures(savings).Cents("allocatedCents"));
        Assert.Equal(unallocated, month.Cents("unallocatedCents"));
        Assert.Equal(0, (await app.Month("2027-01")).Figures(savings).Cents("allocatedCents"));

        var lines = (await app.Api.Get($"/api/budget/2026-12/categories/{power}/moves")).GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(("fundedUntilPay", savings), (lines[0].Str("kind")!, lines[0].GetProperty("otherCategoryId").GetGuid()));
        var january = (await app.Api.Get($"/api/budget/2027-01/categories/{power}/moves")).GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal("fundedUntilPay", january[0].Str("kind"));
        var source = (await app.Api.Get($"/api/budget/2026-12/categories/{savings}/moves")).GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(("fundedOthers", JsonValueKind.Null), (source[0].Str("kind")!, source[0].GetProperty("otherCategoryId").ValueKind));
    }

    [Fact]
    public async Task From_Unallocated_each_change_is_listed_as_funded_until_pay_naming_no_other_category()
    {
        using var app = new FixedDateApp("2026-12-06");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var power = await app.Category("Power");
        await SetNeed(app, power, "monthly", 10_000, "setAside");
        await app.CreateScheduled(Pay("Jordan", MonthlyOn(5)));

        await app.Api.Ok(FundUntilPay(app.Api, "2026-12"));

        foreach (var m in new[] { "2026-12", "2027-01" })
        {
            var line = (await app.Api.Get($"/api/budget/{m}/categories/{power}/moves")).GetProperty("lines")[0];
            Assert.Equal(("fundedUntilPay", JsonValueKind.Null), (line.Str("kind")!, line.GetProperty("otherCategoryId").ValueKind));
        }
    }

    [Fact]
    public async Task A_hidden_category_and_one_with_no_need_add_nothing()
    {
        using var app = new FixedDateApp("2026-12-02");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var rent = await app.Category("Rent");
        var gifts = await app.Category("Gifts");
        await app.Category("Spare cash");
        await SetNeed(app, rent, "monthly", 80_000);
        await SetNeed(app, gifts, "monthly", 40_000);
        await app.Api.Ok(app.Api.Post("/api/budget/2026-12/hide", new { categoryId = gifts }));
        await app.CreateScheduled(Pay("Jordan", Weekly("2026-12-10", 2)));

        Assert.Equal(20_000, UntilPay(await app.Month("2026-12")).Cents("totalCents"));
        var answer = await app.Api.Ok(FundUntilPay(app.Api, "2026-12"));
        Assert.Equal([(rent, 20_000L)], Pairs(answer.GetProperty("funded")));
    }

    [Fact]
    public async Task An_unknown_source_is_404_and_a_source_holding_line_items_is_409()
    {
        using var app = new FixedDateApp("2026-12-02");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var group = await app.Api.CreateGroup("Bills group");
        var utilities = await app.Api.CreateCategory(group, "Utilities");
        await app.Api.CreateCategory(group, "Water", utilities);
        await app.CreateScheduled(Pay("Jordan", Weekly("2026-12-10", 2)));
        var unknown = Guid.NewGuid();

        Assert.Equal($"There is no category with id {unknown}.",
            await TestApi.Problem(await FundUntilPay(app.Api, "2026-12", new { fromCategoryId = unknown }), HttpStatusCode.NotFound));
        Assert.Equal("Utilities holds line items. Allocate to its line items instead.",
            await TestApi.Problem(await FundUntilPay(app.Api, "2026-12", new { fromCategoryId = utilities }), HttpStatusCode.Conflict));
    }
}
