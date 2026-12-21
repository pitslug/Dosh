using System.Net;
using System.Text.Json;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Undo;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// "Fund this week / fortnight / month" (docs/SPEC.md 2.3 "Funding a period", 4.6 "Fund a period"): the read's
/// <c>periodAddCents</c> and <c>periodParts</c> on each leaf, and the one write that adds them, to two months when the
/// period runs over a month end. Friday weeks; December 2026 has four Fridays, January 2027 five. Invented figures.
/// </summary>
public class FundPeriodTests
{
    private static Task<HttpResponseMessage> FundPeriod(TestApi api, string month, Guid? categoryId, string? scale, string query = "") =>
        api.Post($"/api/budget/{month}/fund-period{query}", new { categoryId, scale });

    private static Task<HttpResponseMessage> FundPlan(TestApi api, string month, Guid categoryId, string scale) =>
        api.Post($"/api/budget/{month}/fund-period", new { categoryId, scale, to = "plan" });

    private static JsonElement Funding(JsonElement month, Guid id) => month.CategoryIn(id).GetProperty("funding");

    private static (string Month, long Add)[] Parts(JsonElement parts) =>
        parts.EnumerateArray().Select(p => (p.Str("month")!, p.Cents("addCents"))).ToArray();

    /// <summary>A budget begun in November with money in the bank, and a category needing 25.00 a week.</summary>
    private static async Task<(FixedDateApp App, Guid Food)> WeeklyAsync(string today, string mode = "topUp", long openingCents = 500_000)
    {
        var app = new FixedDateApp(today);
        await app.Api.CreateAccount("Everyday", openingCents: openingCents, asAt: "2026-11-01");
        var food = await app.Category("Groceries");
        await app.Api.Ok(app.Api.Put($"/api/categories/{food}/need", new { kind = "weekly", amountCents = 2_500, mode }));
        return (app, food);
    }

    private static async Task<int> StepCountAsync(FixedDateApp app)
    {
        var n = 0;
        await app.WithDbAsync(async db => n = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(db.Set<Budgeting.Api.Undo.UndoStep>()));
        return n;
    }

    // ---- The read ----

    [Theory]
    [InlineData("week", 2_500)]
    [InlineData("fortnight", 5_000)]
    [InlineData("month", 10_000)]
    public async Task Each_leaf_carries_what_funding_the_period_at_the_scale_would_add_and_the_write_adds_it(string scale, long expected)
    {
        var (app, food) = await WeeklyAsync("2026-12-02");
        using var _ = app;

        // The read is at the month only (owner, 3 and 21 December 2026); the week and the fortnight are only fund a period's.
        if (scale == "month")
        {
            var funding = Funding(await app.Month("2026-12", $"?scale={scale}"), food);
            Assert.Equal(expected, funding.Cents("periodAddCents"));
            Assert.Equal(new[] { ("2026-12", expected) }, Parts(funding.GetProperty("periodParts")));
        }
        var answer = await app.Api.Ok(FundPeriod(app.Api, "2026-12", food, scale));
        Assert.Equal(new[] { ("2026-12", expected) }, Parts(answer.GetProperty("parts")));
    }

    [Fact]
    public async Task At_Month_the_figure_is_what_Fund_to_Needed_adds_and_the_year_is_not_read()
    {
        var (app, food) = await WeeklyAsync("2026-12-02");
        using var _ = app;
        await app.Allocate("2026-12", food, 1_700);

        var month = await app.Month("2026-12", "?scale=month");
        var funding = Funding(month, food);
        Assert.Equal(funding.Cents("toNeededCents") - month.Figures(food).Cents("allocatedCents"), funding.Cents("periodAddCents"));
        Assert.Equal(8_300, funding.Cents("periodAddCents"));
        // The year scale is gone from the read and from fund a period (owner, 3 December 2026).
        await TestApi.Problem(await app.Api.GetResponse("/api/budget/2026-12?scale=year"), HttpStatusCode.BadRequest);
        await TestApi.Problem(await FundPeriod(app.Api, "2026-12", food, "year"), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_need_by_a_date_is_funded_in_full_in_the_week_that_holds_it()
    {
        using var app = new FixedDateApp("2026-12-14");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var netflix = await app.Category("Streaming");
        await app.MonthlyBill("Netflix", netflix, 2_800, 15, "2026-11-15");
        await app.Allocate("2026-12", netflix, 1_400);

        // The week is not a read scale (owner, 21 December 2026): the writes say what they add. Fund to Plan is Fund to Needed
        // for a need by a date: from the same starting state each adds 14.00 in the same parts. Undone between the two, so the
        // second starts where the first did.
        var plan = await app.Api.Ok(FundPlan(app.Api, "2026-12", netflix, "week"));
        await app.Api.Ok(app.Api.Post($"/api/undo-steps/{plan.Str("undoStepId")}/undo", null));
        var needed = await app.Api.Ok(FundPeriod(app.Api, "2026-12", netflix, "week"));
        Assert.Equal((1_400L, 1_400L), (needed.Cents("allocatedCents"), plan.Cents("allocatedCents")));
        Assert.Equal(new[] { ("2026-12", 1_400L) }, Parts(needed.GetProperty("parts")));
        Assert.Equal(needed.GetProperty("parts").GetRawText(), plan.GetProperty("parts").GetRawText());
    }

    [Fact]
    public async Task A_parent_has_no_funding_and_a_category_with_no_need_or_a_cards_payment_category_adds_nothing()
    {
        using var app = new FixedDateApp("2026-12-02");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var card = await app.Api.CreateAccount("Rewards card", group: "credit", asAt: "2026-11-01");
        var cardPayment = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        var group = await app.Api.CreateGroup("Bills group");
        var utilities = await app.Api.CreateCategory(group, "Utilities");
        await app.Api.CreateCategory(group, "Power", utilities);
        var plain = await app.Category("Gifts");

        var month = await app.Month("2026-12");

        Assert.Equal(JsonValueKind.Null, Funding(month, utilities).ValueKind);
        foreach (var id in new[] { plain, cardPayment })
        {
            Assert.Equal(0, Funding(month, id).Cents("periodAddCents"));
            Assert.Equal(0, Funding(month, id).GetProperty("periodParts").GetArrayLength());
        }
    }

    // ---- The write ----

    [Fact]
    public async Task Funding_the_fortnight_adds_its_figure_to_the_month_and_the_week_it_holds_then_reads_zero()
    {
        var (app, food) = await WeeklyAsync("2026-12-02");
        using var _ = app;

        var answer = await app.Api.Ok(FundPeriod(app.Api, "2026-12", food, "fortnight"));

        Assert.Equal(5_000, answer.Cents("allocatedCents"));
        Assert.Equal(new[] { ("2026-12", 5_000L) }, Parts(answer.GetProperty("parts")));
        Assert.Equal(JsonValueKind.String, answer.GetProperty("undoStepId").ValueKind);
        // The answer is the month as the table reads it (owner, 3 December 2026): the rest of the month is still to add,
        // and the week the fortnight holds reads zero.
        var month = answer.GetProperty("month");
        Assert.Equal("month", month.Str("scale"));
        Assert.Equal(5_000, month.Figures(food).Cents("allocatedCents"));
        Assert.Equal(5_000, Funding(month, food).Cents("periodAddCents"));
        var week = await app.Api.Ok(FundPeriod(app.Api, "2026-12", food, "week"));
        Assert.Equal(0, week.Cents("allocatedCents"));
        Assert.Equal(0, week.GetProperty("parts").GetArrayLength());
    }

    [Fact]
    public async Task A_fortnight_over_the_month_end_funds_both_months_in_one_step()
    {
        var (app, food) = await WeeklyAsync("2026-12-28", mode: "setAside");
        using var _ = app;
        await app.Allocate("2026-12", food, 5_000);

        // The fortnight is not a read scale (owner, 3 December 2026), so only the write says what it adds.
        await TestApi.Problem(await app.Api.GetResponse("/api/budget/2026-12?scale=fortnight"), HttpStatusCode.BadRequest);
        var steps = await StepCountAsync(app);

        var answer = await app.Api.Ok(FundPeriod(app.Api, "2026-12", food, "fortnight"));

        Assert.Equal(10_000, answer.Cents("allocatedCents"));
        Assert.Equal(new[] { ("2026-12", 5_000L), ("2027-01", 5_000L) }, Parts(answer.GetProperty("parts")));
        Assert.Equal(steps + 1, await StepCountAsync(app));
        Assert.Equal(10_000, (await app.Month("2026-12")).Figures(food).Cents("allocatedCents"));
        Assert.Equal(5_000, (await app.Month("2027-01")).Figures(food).Cents("allocatedCents"));
        Assert.Equal(0, (await app.Api.Ok(FundPeriod(app.Api, "2026-12", food, "fortnight"))).Cents("allocatedCents"));
        Assert.Equal(0, (await app.Api.Ok(FundPeriod(app.Api, "2026-12", food, "week"))).Cents("allocatedCents"));
    }

    [Fact]
    public async Task The_month_in_the_path_is_the_month_viewed_and_a_later_month_is_funded_from_its_own_first_week()
    {
        // Viewing January from 2 December: the reference is 1 January, whose week began on Monday 28 December. Only
        // January is funded, its first Friday's share.
        var (app, food) = await WeeklyAsync("2026-12-02", mode: "setAside");
        using var _ = app;

        var answer = await app.Api.Ok(FundPeriod(app.Api, "2027-01", food, "week"));

        Assert.Equal(new[] { ("2027-01", 2_500L) }, Parts(answer.GetProperty("parts")));
        Assert.Equal(0, (await app.Month("2026-12")).Figures(food).Cents("allocatedCents"));
        Assert.Equal(2_500, (await app.Month("2027-01")).Figures(food).Cents("allocatedCents"));
    }

    [Fact]
    public async Task Nothing_to_add_answers_with_nothing_saved_and_no_undo_step()
    {
        var (app, food) = await WeeklyAsync("2026-12-02");
        using var _ = app;
        await app.Api.Ok(FundPeriod(app.Api, "2026-12", food, "week"));
        var plain = await app.Category("Gifts");
        var steps = await StepCountAsync(app);

        foreach (var id in new[] { food, plain })
        {
            var answer = await app.Api.Ok(FundPeriod(app.Api, "2026-12", id, "week"));
            Assert.Equal(0, answer.Cents("allocatedCents"));
            Assert.Equal(0, answer.GetProperty("parts").GetArrayLength());
            Assert.Equal(JsonValueKind.Null, answer.GetProperty("undoStepId").ValueKind);
        }

        Assert.Equal(steps, await StepCountAsync(app));
        Assert.Equal(2_500, (await app.Month("2026-12")).Figures(food).Cents("allocatedCents"));
    }

    [Fact]
    public async Task It_is_never_refused_for_want_of_money_and_Unallocated_may_go_below_zero()
    {
        var (app, food) = await WeeklyAsync("2026-12-02", openingCents: 1_000);
        using var _ = app;

        var answer = await app.Api.Ok(FundPeriod(app.Api, "2026-12", food, "month"));

        Assert.Equal(10_000, answer.Cents("allocatedCents"));
        Assert.Equal(-9_000, answer.GetProperty("month").Cents("unallocatedCents"));
    }

    [Fact]
    public async Task The_month_answered_is_at_the_month_scale_and_the_querys_mode()
    {
        var (app, food) = await WeeklyAsync("2026-12-02");
        using var _ = app;

        var month = (await app.Api.Ok(FundPeriod(app.Api, "2026-12", food, "week", "?mode=plan"))).GetProperty("month");

        // The table is the month (owner, 3 December 2026), whatever period was funded.
        Assert.Equal(("month", "plan"), (month.Str("scale"), month.Str("mode")));
    }

    [Fact]
    public async Task An_allocation_raised_beyond_the_largest_amount_is_refused_and_nothing_is_saved()
    {
        using var app = new FixedDateApp("2026-12-02");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var big = await app.Category("Everything");
        await app.SetNeed(big, "weekly", 1_000_000_000_000);

        var detail = await TestApi.Problem(await FundPeriod(app.Api, "2026-12", big, "month"), HttpStatusCode.BadRequest);

        Assert.Equal("This would take an allocation beyond the largest amount the app can hold.", detail);
        Assert.Equal(0, (await app.Month("2026-12")).Figures(big).Cents("allocatedCents"));
    }

    [Fact]
    public async Task A_category_holding_line_items_is_refused()
    {
        using var app = new FixedDateApp("2026-12-02");
        var group = await app.Api.CreateGroup("Bills group");
        var utilities = await app.Api.CreateCategory(group, "Utilities");
        await app.Api.CreateCategory(group, "Power", utilities);

        Assert.Equal("Utilities holds line items. Allocate to its line items instead.",
            await TestApi.Problem(await FundPeriod(app.Api, "2026-12", utilities, "week"), HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Bad_requests_are_refused_with_their_words()
    {
        var (app, food) = await WeeklyAsync("2026-12-02");
        using var _ = app;
        var unknown = Guid.NewGuid();

        Assert.Equal("categoryId is required.", await TestApi.Problem(await FundPeriod(app.Api, "2026-12", null, "week"), HttpStatusCode.BadRequest));
        Assert.Equal("scale is required: week, fortnight or month.", await TestApi.Problem(await FundPeriod(app.Api, "2026-12", food, null), HttpStatusCode.BadRequest));
        Assert.Equal("scale must be week, fortnight or month.", await TestApi.Problem(await FundPeriod(app.Api, "2026-12", food, "daily"), HttpStatusCode.BadRequest));
        Assert.Equal("scale must be week, fortnight or month.", await TestApi.Problem(await FundPeriod(app.Api, "2026-12", food, "year"), HttpStatusCode.BadRequest));
        Assert.Equal("'December' is not a month written yyyy-MM.", await TestApi.Problem(await FundPeriod(app.Api, "December", food, "week"), HttpStatusCode.BadRequest));
        Assert.Equal($"There is no category with id {unknown}.", await TestApi.Problem(await FundPeriod(app.Api, "2026-12", unknown, "week"), HttpStatusCode.NotFound));
        // A scale sent as a number is not a word, so the body does not bind.
        var numeric = await app.Api.Send(HttpMethod.Post, "/api/budget/2026-12/fund-period", $"{{\"categoryId\":\"{food}\",\"scale\":1}}");
        Assert.Equal(HttpStatusCode.BadRequest, numeric.StatusCode);
        Assert.Equal(0, (await app.Month("2026-12")).Figures(food).Cents("allocatedCents"));
    }

    // ---- The Week and Fortnight column shows what the period button adds (owner, 2 December 2026) ----

    [Theory]
    [InlineData("2026-12-02", "week", 2_500)]
    [InlineData("2026-12-02", "fortnight", 5_000)]
    [InlineData("2026-12-28", "week", 7_500)]
    [InlineData("2026-12-28", "fortnight", 10_000)]
    public async Task The_Week_Needed_figure_is_what_funding_the_period_adds_and_reads_zero_after_it(string today, string scale, long expected)
    {
        var (app, food) = await WeeklyAsync(today, mode: "setAside");
        using var _ = app;
        if (today == "2026-12-28") await app.Allocate("2026-12", food, 5_000);

        // Neither the week (owner, 21 December 2026) nor the fortnight (3 December 2026) is a read scale: the figure is what
        // the write adds, and the week adds nothing after it.
        Assert.Equal(expected, (await app.Api.Ok(FundPeriod(app.Api, "2026-12", food, scale))).Cents("allocatedCents"));
        Assert.Equal(0, (await app.Api.Ok(FundPeriod(app.Api, "2026-12", food, "week"))).Cents("allocatedCents"));
    }

    // ---- Fund to Plan ----

    [Theory]
    [InlineData("week", 2_709)]
    [InlineData("fortnight", 5_418)]
    [InlineData("month", 10_834)] // the Plan rounded up for funding (owner, 3 December 2026); 108.33 is shown
    public async Task Each_leaf_carries_what_funding_to_Plan_through_the_period_would_add_and_the_write_adds_it(string scale, long expected)
    {
        var (app, food) = await WeeklyAsync("2026-12-02");
        using var _ = app;

        // The read is at the month only (owner, 3 and 21 December 2026); the week and the fortnight are only fund a period's.
        if (scale == "month")
        {
            var funding = Funding(await app.Month("2026-12", $"?scale={scale}"), food);
            Assert.Equal(expected, funding.Cents("planAddCents"));
            Assert.Equal(new[] { ("2026-12", expected) }, Parts(funding.GetProperty("planParts")));
        }
        var answer = await app.Api.Ok(FundPlan(app.Api, "2026-12", food, scale));
        Assert.Equal(new[] { ("2026-12", expected) }, Parts(answer.GetProperty("parts")));
    }

    [Fact]
    public async Task The_read_says_the_month_figure_Fund_to_Plan_funds_to_beside_the_Plan_shown()
    {
        // Owner, 3 December 2026: the Plan box shows what pressing it gives. 25.00 a week: Plan 108.33 shown, 108.34 funded.
        var (app, food) = await WeeklyAsync("2026-12-02");
        using var _ = app;
        var rent = await app.Category("Rent");
        await app.SetNeed(rent, "monthly", 80_000);

        var month = await app.Month("2026-12");
        Assert.Equal((10_833L, 10_834L), (month.Figures(food).Cents("planCents"), Funding(month, food).Cents("planFundCents")));
        Assert.Equal((80_000L, 80_000L), (month.Figures(rent).Cents("planCents"), Funding(month, rent).Cents("planFundCents")));

        // Pressing it leaves the allocation on that figure.
        var after = (await app.Api.Ok(FundPlan(app.Api, "2026-12", food, "month"))).GetProperty("month");
        Assert.Equal(10_834, after.Figures(food).Cents("allocatedCents"));
        Assert.Equal(10_834, Funding(after, food).Cents("planFundCents"));
    }

    [Fact]
    public async Task Funding_to_Plan_adds_above_Needed_in_one_step_and_then_reads_zero()
    {
        var (app, food) = await WeeklyAsync("2026-12-02");
        using var _ = app;
        await app.Allocate("2026-12", food, 10_000);
        var steps = await StepCountAsync(app);

        var answer = await app.Api.Ok(FundPlan(app.Api, "2026-12", food, "month"));

        Assert.Equal(834, answer.Cents("allocatedCents"));
        Assert.Equal(new[] { ("2026-12", 834L) }, Parts(answer.GetProperty("parts")));
        Assert.Equal(JsonValueKind.String, answer.GetProperty("undoStepId").ValueKind);
        Assert.Equal(steps + 1, await StepCountAsync(app));
        var month = answer.GetProperty("month");
        Assert.Equal(10_834, month.Figures(food).Cents("allocatedCents"));
        Assert.Equal(0, Funding(month, food).Cents("planAddCents"));

        var again = await app.Api.Ok(FundPlan(app.Api, "2026-12", food, "month"));
        Assert.Equal((0L, JsonValueKind.Null), (again.Cents("allocatedCents"), again.GetProperty("undoStepId").ValueKind));
        Assert.Equal(steps + 1, await StepCountAsync(app));
    }

    [Fact]
    public async Task To_takes_needed_or_plan_as_a_word_and_refuses_anything_else()
    {
        var (app, food) = await WeeklyAsync("2026-12-02");
        using var _ = app;

        foreach (var body in new[] { $"{{\"categoryId\":\"{food}\",\"scale\":\"week\",\"to\":\"average\"}}", $"{{\"categoryId\":\"{food}\",\"scale\":\"week\",\"to\":1}}" })
            Assert.Equal(HttpStatusCode.BadRequest, (await app.Api.Send(HttpMethod.Post, "/api/budget/2026-12/fund-period", body)).StatusCode);
        Assert.Equal(0, (await app.Month("2026-12")).Figures(food).Cents("allocatedCents"));

        var needed = await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-period", new { categoryId = food, scale = "week", to = "needed" }));
        Assert.Equal(2_500, needed.Cents("allocatedCents"));
    }

    [Fact]
    public async Task Weekly_25_top_up_with_12_carried_into_a_five_Friday_month_Needed_takes_off_the_carry_and_Plan_does_not()
    {
        // January 2027 has five Fridays. December's 12.00 is unspent and carries in, so January needs 125.00 - 12.00 =
        // 113.00; Plan asks its 108.33 rounded up, 108.34 (owner, 3 December 2026), the carry being within the month figure.
        // Nothing allocated in January; today Friday 1 January.
        var (app, food) = await WeeklyAsync("2027-01-01");
        using var _ = app;
        await app.Allocate("2026-12", food, 1_200);

        var month = await app.Month("2027-01", "?scale=month");
        Assert.Equal((11_300L, 11_300L, 10_834L), (month.Figures(food).Cents("neededCents"), Funding(month, food).Cents("periodAddCents"), Funding(month, food).Cents("planAddCents")));
        // The Plan shown is unchanged.
        Assert.Equal(10_833, (await app.Month("2027-01", "?mode=plan")).Figures(food).Cents("planCents"));
        // The week is not a read scale (owner, 21 December 2026): Fund to Plan's week adds a fifth of the Plan (rounded up),
        // and the week to Needed then adds the rest of a fifth of Needed.
        Assert.Equal(2_167, (await app.Api.Ok(FundPlan(app.Api, "2027-01", food, "week"))).Cents("allocatedCents"));
        Assert.Equal(2_260 - 2_167, (await app.Api.Ok(FundPeriod(app.Api, "2027-01", food, "week"))).Cents("allocatedCents"));
    }

    // ---- Undo and redo ----

    private static async Task<Guid> UndoWeeklyAsync(UndoApp app)
    {
        var (_, food) = await app.HouseholdAsync();
        await app.Api.Ok(app.Api.Put($"/api/categories/{food}/need", new { kind = "weekly", amountCents = 2_500, mode = "setAside" }));
        return food;
    }

    [Fact]
    public async Task Undo_restores_both_months_and_redo_adds_to_both_again()
    {
        using var app = new UndoApp();
        var food = await UndoWeeklyAsync(app);
        // Tuesday 24 November: the fortnight runs to Sunday 6 December, holding November's last Friday and 4 December.
        app.Clock.Advance(TimeSpan.FromDays(4));

        var step = await app.RoundTripAsync(() => app.Api.Ok(FundPeriod(app.Api, "2026-11", food, "fortnight")));

        await app.Redo(step);
        Assert.Equal(10_000, (await app.Api.Get("/api/budget/2026-11")).Figures(food).Cents("allocatedCents"));
        Assert.Equal(2_500, (await app.Api.Get("/api/budget/2026-12")).Figures(food).Cents("allocatedCents"));
    }

    [PostgresFact]
    public async Task Two_presses_at_once_fund_the_period_once()
    {
        // Each press reads the allocation and adds to it; only the serialisable transaction stops the second press, which
        // read before the first saved, from adding the same amount again.
        using var app = new UndoApp();
        var food = await UndoWeeklyAsync(app);
        HttpStatusCode? raced = null;
        app.Race.When = db => db.ChangeTracker.Entries<Budgeting.Api.Categories.Allocation>().Any(e => e.Entity.CategoryId == food);
        app.Race.Race = async () => raced = (await FundPeriod(app.Api, "2026-11", food, "fortnight")).StatusCode;

        var first = await FundPeriod(app.Api, "2026-11", food, "fortnight");

        Assert.True(app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, raced);
        Assert.Equal(HttpStatusCode.Conflict, first.StatusCode);
        // Friday 20 November, fortnight to Sunday 29 November: all four of November's Fridays, 100.00, once.
        Assert.Equal(10_000, (await app.Api.Get("/api/budget/2026-11")).Figures(food).Cents("allocatedCents"));
    }
}
