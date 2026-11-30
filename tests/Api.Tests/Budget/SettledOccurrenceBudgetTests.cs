using System.Text.Json;
using Budgeting.Api.Tests.Scheduled;

namespace Budgeting.Api.Tests.Budget;

/// <summary>Budget figures with each occurrence settled on its own (SPEC 4.15): which settled set each figure uses.</summary>
public class SettledOccurrenceBudgetTests
{
    private static JsonElement RunwayRow(JsonElement runway, Guid categoryId) =>
        runway.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("categoryId").GetGuid() == categoryId);

    [Fact]
    public async Task A_missed_occurrence_stays_in_needed_the_strip_the_runways_first_cell_and_funded_ahead_after_a_later_one_is_paid()
    {
        using var app = new FixedDateApp("2026-12-02");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-10-01");
        var phone = await app.Category("Phone");
        var bill = await app.MonthlyBill("Phone", phone, 8000, 14, "2026-10-14", cash);
        // 14 October missed; 14 November paid.
        Assert.Equal("2026-11-14", await app.LinkOf(cash, await app.Payment(cash, phone, "2026-11-14", 8000)));
        await app.Allocate("2026-12", phone, 8000);

        var december = await app.Month("2026-12");
        // Needed: October's gap and December's own occurrence.
        Assert.Equal(16000, december.Figures(phone).Cents("neededCents"));
        // The strip: October overdue, then 14 December.
        var strip = await app.ComingUpFor("2026-12", bill);
        Assert.Equal(["2026-10-14", "2026-12-14"], strip.Select(e => e.Str("date")));
        Assert.Equal(1, strip[0].GetProperty("overdueCount").GetInt32());
        // The runway's first week (30 November to 6 December) is charged October's gap.
        var runway = await app.Api.Get("/api/budget/2026-12/runway?scale=week");
        Assert.Equal(8000, RunwayRow(runway, phone).GetProperty("cells")[0].Cents("neededCents"));
        // Funded ahead: 80.00 covers the gap in week 0 and the empty week 1, not 14 December in week 2.
        Assert.Equal(2, december.Figures(phone).GetProperty("fundedWeeks").GetInt32());
    }

    [Fact]
    public async Task Paying_during_the_month_never_moves_that_months_needed()
    {
        using var app = new FixedDateApp("2026-12-02");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-10-01");
        var phone = await app.Category("Phone");
        await app.MonthlyBill("Phone", phone, 8000, 14, "2026-10-14", cash);
        await app.Payment(cash, phone, "2026-11-14", 8000);
        var before = (await app.Month("2026-12")).Figures(phone).Cents("neededCents");

        // Today, 2 December: nothing unsettled in its window, so it settles the October gap.
        Assert.Equal("2026-10-14", await app.LinkOf(cash, await app.Payment(cash, phone, "2026-12-02", 8000)));

        Assert.Equal(16000, before);
        Assert.Equal(before, (await app.Month("2026-12")).Figures(phone).Cents("neededCents"));
    }

    [Fact]
    public async Task A_payment_dated_later_this_month_is_not_charged_again_by_funded_ahead()
    {
        using var app = new FixedDateApp("2026-12-02");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-10-01");
        var phone = await app.Category("Phone");
        await app.MonthlyBill("Phone", phone, 8000, 14, "2026-12-14", cash);
        await app.Allocate("2026-12", phone, 8000);
        Assert.Equal("2026-12-14", await app.LinkOf(cash, await app.Payment(cash, phone, "2026-12-20", 8000)));

        var figures = (await app.Month("2026-12")).Figures(phone);

        // The month's activity already holds the 20 December payment, so nothing is left available.
        Assert.Equal(0, figures.Cents("availableCents"));
        // 14 December is settled as at the month's end, so it is not charged again: weeks 0 to 5 owe nothing, and
        // week 6 (11 to 17 January) holds 14 January.
        Assert.Equal(6, figures.GetProperty("fundedWeeks").GetInt32());
    }

    [Fact]
    public async Task A_payment_dated_next_month_leaves_its_occurrence_charged_in_the_runway_and_absent_from_the_strip()
    {
        using var app = new FixedDateApp("2026-12-02");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-10-01");
        var phone = await app.Category("Phone");
        var bill = await app.MonthlyBill("Phone", phone, 8000, 14, "2026-12-14", cash);
        Assert.Equal("2026-12-14", await app.LinkOf(cash, await app.Payment(cash, phone, "2027-01-02", 8000)));

        var runway = await app.Api.Get("/api/budget/2026-12/runway?scale=month");

        Assert.Equal(8000, RunwayRow(runway, phone).GetProperty("cells")[0].Cents("neededCents"));
        Assert.DoesNotContain("2026-12-14", (await app.ComingUpFor("2026-12", bill)).Select(e => e.Str("date")));
    }

    [Fact]
    public async Task Bill_paid_through_stops_before_the_first_unpaid_occurrence()
    {
        using var app = new FixedDateApp("2026-12-02");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-09-01");
        var phone = await app.Category("Phone");
        await app.MonthlyBill("Phone", phone, 8000, 14, "2026-09-14", cash);
        await app.Payment(cash, phone, "2026-09-14", 8000);
        await app.Payment(cash, phone, "2026-11-14", 8000);

        var bill = (await app.Month("2026-12")).CategoryIn(phone).GetProperty("bill");

        Assert.Equal("2026-09-14", bill.Str("paidThrough"));
        Assert.Equal("2026-10-14", bill.Str("nextDue"));
    }

    [Fact]
    public async Task A_pay_not_received_earlier_this_week_is_not_in_the_runways_first_period_or_the_strip()
    {
        using var app = new FixedDateApp("2026-12-02");
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-10-01");
        // Every Monday: 30 November, earlier this week, was not received.
        var pay = await app.Pay("Acme Payroll", 100000, "2026-11-02", OccurrenceKit.EveryWeeks("2026-11-02", 1), cash);

        var runway = await app.Api.Get("/api/budget/2026-12/runway?scale=week");

        var periods = runway.GetProperty("periods").EnumerateArray().ToList();
        Assert.Equal(0, periods[0].Cents("payCents"));
        Assert.Empty(periods[0].GetProperty("pays").EnumerateArray());
        Assert.Equal(100000, periods[1].Cents("payCents"));
        Assert.Equal("2026-12-07", (await app.ComingUpFor("2026-12", pay)).First().Str("date"));
    }

    [Fact]
    public async Task A_viewed_month_wholly_before_today_lists_no_runway_pays()
    {
        using var app = new FixedDateApp("2026-12-02");
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-01-01");
        await app.Pay("Acme Payroll", 100000, "2026-01-15", OccurrenceKit.MonthlyOn(15), cash);

        // Eight weeks from the week holding 1 October: all of them before today.
        var runway = await app.Api.Get("/api/budget/2026-10/runway?scale=week");

        Assert.All(runway.GetProperty("periods").EnumerateArray(), p =>
        {
            Assert.Equal(0, p.Cents("payCents"));
            Assert.Empty(p.GetProperty("pays").EnumerateArray());
        });
    }

    [Fact]
    public async Task A_six_monthly_bill_with_a_january_gap_needs_190_in_december_and_both_occurrences_in_january()
    {
        using var app = new FixedDateApp("2026-12-02");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-01-01");
        var rates = await app.Category("Rates");
        await app.CreateScheduled(new
        {
            kind = "bill", name = "Rates", amountCents = 114000, categoryId = rates, accountId = cash, startDate = "2026-01-15",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 15, everyN = 6, anchor = "2026-01-01" },
        });
        // January 2026 never linked; July 2026 paid. 950.00 is carried into December.
        await app.Allocate("2026-07", rates, 114000);
        Assert.Equal("2026-07-15", await app.LinkOf(cash, await app.Payment(cash, rates, "2026-07-15", 114000)));
        await app.Allocate("2026-11", rates, 95000);

        // Before 1 December 2026 this was ceiling((1,140.00 - 950.00) / 2) = 95.00 (SPEC 4.15, Upgrade).
        Assert.Equal(19000, (await app.Month("2026-12")).Figures(rates).Cents("neededCents"));
        // January asks for the 2026 gap and the 2027 occurrence, less the 950.00 carried in.
        Assert.Equal(228000 - 95000, (await app.Month("2027-01")).Figures(rates).Cents("neededCents"));
    }
}
